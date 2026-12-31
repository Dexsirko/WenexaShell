using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using WenexaShell.Core;

namespace WenexaShell.Services;

public sealed record WeWallpaper(string Title, string Preview, string Project);

/// <summary>
/// Compatibilite avec Wallpaper Engine (Steam) : fond actuel (pour les couleurs du theme),
/// liste des fonds installes et application d'un fond depuis le lanceur.
/// </summary>
public static class WallpaperEngine
{
    private static string? _dir;
    private static bool _searched;
    private static DateTime _configTime;

    /// <summary>Dossier d'installation (steamapps\common\wallpaper_engine), ou null.</summary>
    public static string? InstallDir
    {
        get
        {
            if (_searched) return _dir;
            _searched = true;
            foreach (var lib in SteamLibraries())
            {
                var d = Path.Combine(lib, "steamapps", "common", "wallpaper_engine");
                if (File.Exists(Path.Combine(d, "wallpaper64.exe")) || File.Exists(Path.Combine(d, "wallpaper32.exe"))) { _dir = d; break; }
            }
            return _dir;
        }
    }

    public static bool Installed => InstallDir != null;

    public static bool Running
    {
        get
        {
            try { return Process.GetProcessesByName("wallpaper64").Length > 0 || Process.GetProcessesByName("wallpaper32").Length > 0; }
            catch { return false; }
        }
    }

    /// <summary>Wallpaper Engine utilise : installe, lance, et integration activee.</summary>
    public static bool Active => App.Config.Integrations.WallpaperEngine && Installed && Running;

    private static IEnumerable<string> SteamLibraries()
    {
        var found = new List<string>();
        try
        {
            var steam = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("SteamPath") as string;
            if (steam != null)
            {
                steam = steam.Replace('/', '\\');
                found.Add(steam);
                var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
                if (File.Exists(vdf))
                    foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                        found.Add(m.Groups[1].Value.Replace("\\\\", "\\"));
            }
        }
        catch { }
        found.Add(@"C:\Program Files (x86)\Steam");
        return found.Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists);
    }

    private static string? ConfigFile => InstallDir is { } d ? Path.Combine(d, "config.json") : null;

    /// <summary>Vrai si le fond a change depuis le dernier appel (config.json modifie).</summary>
    public static bool ConfigChanged()
    {
        try
        {
            if (ConfigFile is not { } f || !File.Exists(f)) return false;
            var t = File.GetLastWriteTimeUtc(f);
            if (t == _configTime) return false;
            bool first = _configTime == default;
            _configTime = t;
            return !first;
        }
        catch { return false; }
    }

    /// <summary>Image d'apercu du fond actuel (premier ecran), pour en tirer les couleurs.</summary>
    public static string? CurrentPreview()
    {
        try
        {
            if (ConfigFile is not { } f || !File.Exists(f)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(f), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            // config.json : { "<utilisateur>": { "general": { "wallpaperconfig": { "selectedwallpapers": { "Monitor0": { "file": ... } } } } } }
            foreach (var user in doc.RootElement.EnumerateObject())
            {
                if (user.Value.ValueKind != JsonValueKind.Object) continue;
                if (!user.Value.TryGetProperty("general", out var g) || !g.TryGetProperty("wallpaperconfig", out var wc)) continue;
                if (!wc.TryGetProperty("selectedwallpapers", out var sel) || sel.ValueKind != JsonValueKind.Object) continue;
                foreach (var mon in sel.EnumerateObject())
                    if (mon.Value.TryGetProperty("file", out var file) && file.GetString() is { Length: > 0 } path)
                        return PreviewOf(Path.GetDirectoryName(path.Replace('/', '\\'))!);
            }
        }
        catch (Exception ex) { Log.Error("Wallpaper Engine : fond actuel", ex); }
        return null;
    }

    private static string? PreviewOf(string projectDir)
    {
        try
        {
            var pj = Path.Combine(projectDir, "project.json");
            if (File.Exists(pj))
            {
                using var d = JsonDocument.Parse(File.ReadAllText(pj));
                if (d.RootElement.TryGetProperty("preview", out var pv) && pv.GetString() is { Length: > 0 } name)
                {
                    var p = Path.Combine(projectDir, name);
                    if (File.Exists(p)) return p;
                }
            }
            return Directory.EnumerateFiles(projectDir, "preview.*").FirstOrDefault();
        }
        catch { return null; }
    }

    /// <summary>Fonds installes (Workshop et projets locaux).</summary>
    public static List<WeWallpaper> List()
    {
        var list = new List<WeWallpaper>();
        if (InstallDir is not { } dir) return list;
        var roots = new List<string> { Path.Combine(dir, "projects", "myprojects"), Path.Combine(dir, "projects", "defaultprojects") };
        var steamapps = Path.GetFullPath(Path.Combine(dir, "..", ".."));
        roots.Add(Path.Combine(steamapps, "workshop", "content", "431960"));
        foreach (var lib in SteamLibraries()) roots.Add(Path.Combine(lib, "steamapps", "workshop", "content", "431960"));
        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists))
        {
            foreach (var proj in Directory.EnumerateDirectories(root))
            {
                try
                {
                    var pj = Path.Combine(proj, "project.json");
                    if (!File.Exists(pj)) continue;
                    using var d = JsonDocument.Parse(File.ReadAllText(pj));
                    string title = d.RootElement.TryGetProperty("title", out var t) ? t.GetString() ?? Path.GetFileName(proj) : Path.GetFileName(proj);
                    var preview = PreviewOf(proj);
                    if (preview != null) list.Add(new WeWallpaper(title, preview, pj));
                }
                catch { }
            }
        }
        return list.DistinctBy(w => w.Project).OrderBy(w => w.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Applique un fond Wallpaper Engine (le programme doit etre installe).</summary>
    public static bool Apply(string projectFile)
    {
        if (InstallDir is not { } dir) return false;
        var exe = Path.Combine(dir, Environment.Is64BitOperatingSystem ? "wallpaper64.exe" : "wallpaper32.exe");
        if (!File.Exists(exe)) return false;
        try
        {
            Process.Start(new ProcessStartInfo(exe, $"-control openWallpaper -file \"{projectFile}\"") { UseShellExecute = false, CreateNoWindow = true });
            return true;
        }
        catch (Exception ex) { Log.Error("Wallpaper Engine", ex); return false; }
    }
}
