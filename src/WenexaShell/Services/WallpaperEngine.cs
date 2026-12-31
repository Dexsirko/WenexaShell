using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using WenexaShell.Core;

namespace WenexaShell.Services;

/// <summary>
/// Fond Wallpaper Engine installe. Project = chemin du project.json (a passer a Apply ou a "wallpaper.engine").
/// Preview = image d'apercu (jpg/png/gif), vide s'il n'y en a pas. Kind = scene, video, web ou application.
/// Source = workshop, default (fonds fournis) ou local (myprojects).
/// </summary>
public sealed record WeWallpaper(string Title, string Preview, string Project, string Kind = "scene", string Source = "workshop")
{
    public string Dir => Path.GetDirectoryName(Project) ?? "";

    /// <summary>Type en francais : Scène, Vidéo, Web, Application.</summary>
    public string KindLabel => Kind switch { "video" => "Vidéo", "web" => "Web", "application" => "Application", _ => "Scène" };
}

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

    private static readonly JsonDocumentOptions JsonOpts = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    /// <summary>Dossier du projet du fond actuel (premier ecran), ou null.</summary>
    public static string? CurrentProjectDir()
    {
        try
        {
            if (ConfigFile is not { } f || !File.Exists(f)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(f), JsonOpts);
            // config.json : { "<utilisateur>": { "general": { "wallpaperconfig": { "selectedwallpapers": { "Monitor0": { "file": ... } } } } } }
            // "file" pointe vers le fichier du fond (scene.pkg, video.mp4, index.html, project.json...) dans le dossier du projet.
            foreach (var user in doc.RootElement.EnumerateObject())
            {
                if (user.Value.ValueKind != JsonValueKind.Object) continue;
                if (!user.Value.TryGetProperty("general", out var g) || !g.TryGetProperty("wallpaperconfig", out var wc)) continue;
                if (!wc.TryGetProperty("selectedwallpapers", out var sel) || sel.ValueKind != JsonValueKind.Object) continue;
                foreach (var mon in sel.EnumerateObject())
                    if (mon.Value.ValueKind == JsonValueKind.Object && mon.Value.TryGetProperty("file", out var file)
                        && file.ValueKind == JsonValueKind.String && file.GetString() is { Length: > 0 } path)
                        return Path.GetDirectoryName(path.Replace('/', '\\'));
            }
        }
        catch (Exception ex) { Log.Error("Wallpaper Engine : fond actuel", ex); }
        return null;
    }

    /// <summary>Image d'apercu du fond actuel (premier ecran), pour en tirer les couleurs.</summary>
    public static string? CurrentPreview() => CurrentProjectDir() is { } d && Directory.Exists(d) ? PreviewOf(d) : null;

    private static string? PreviewOf(string projectDir)
    {
        try
        {
            var pj = Path.Combine(projectDir, "project.json");
            if (File.Exists(pj))
            {
                using var d = JsonDocument.Parse(File.ReadAllText(pj), JsonOpts);
                if (d.RootElement.TryGetProperty("preview", out var pv) && pv.ValueKind == JsonValueKind.String && pv.GetString() is { Length: > 0 } name)
                {
                    var p = Path.Combine(projectDir, name);
                    if (File.Exists(p)) return p;
                }
            }
            return Directory.EnumerateFiles(projectDir, "preview.*").FirstOrDefault();
        }
        catch { return null; }
    }

    private static string Str(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    /// <summary>Type du fond : scene, video, web ou application (deduit du fichier quand project.json ne le dit pas).</summary>
    private static string KindOf(string type, string file)
    {
        type = type.Trim().ToLowerInvariant();
        if (type is "scene" or "video" or "web" or "application") return type;
        return Path.GetExtension(file).ToLowerInvariant() switch
        {
            ".mp4" or ".webm" or ".avi" or ".mkv" or ".mov" or ".wmv" or ".m4v" => "video",
            ".html" or ".htm" => "web",
            ".exe" => "application",
            _ => "scene",
        };
    }

    private static readonly object CacheLock = new();
    private static List<WeWallpaper>? _cache;
    private static DateTime _cacheTime;

    /// <summary>
    /// Fonds installes : Workshop (toutes les bibliotheques Steam) et projets locaux (defaultprojects, myprojects).
    /// Les elements du Workshop qui ne sont pas des fonds (category "Asset" : effets, horloges a importer) sont ignores.
    /// Resultat garde 20 s en memoire (refresh pour forcer la relecture). Sans danger hors du fil d'interface.
    /// </summary>
    public static IReadOnlyList<WeWallpaper> Projects(bool refresh = false)
    {
        lock (CacheLock)
        {
            if (!refresh && _cache != null && DateTime.UtcNow - _cacheTime < TimeSpan.FromSeconds(20)) return _cache;
            _cache = Scan();
            _cacheTime = DateTime.UtcNow;
            return _cache;
        }
    }

    /// <summary>Ancien nom, garde pour compatibilite.</summary>
    public static List<WeWallpaper> List() => Projects().ToList();

    private static List<WeWallpaper> Scan()
    {
        var list = new List<WeWallpaper>();
        if (InstallDir is not { } dir) return list;
        var roots = new List<(string Path, string Source)>
        {
            (Path.Combine(dir, "projects", "myprojects"), "local"),
            (Path.Combine(dir, "projects", "defaultprojects"), "default"),
        };
        var steamapps = Path.GetFullPath(Path.Combine(dir, "..", ".."));
        roots.Add((Path.Combine(steamapps, "workshop", "content", "431960"), "workshop"));
        foreach (var lib in SteamLibraries()) roots.Add((Path.Combine(lib, "steamapps", "workshop", "content", "431960"), "workshop"));
        foreach (var (root, source) in roots.DistinctBy(r => Path.GetFullPath(r.Path).TrimEnd('\\'), StringComparer.OrdinalIgnoreCase).Where(r => Directory.Exists(r.Path)))
        {
            IEnumerable<string> projects;
            try { projects = Directory.EnumerateDirectories(root).ToList(); } catch { continue; }
            foreach (var proj in projects)
            {
                try
                {
                    var pj = Path.Combine(proj, "project.json");
                    if (!File.Exists(pj)) continue;
                    using var d = JsonDocument.Parse(File.ReadAllText(pj), JsonOpts);
                    var r = d.RootElement;
                    if (r.ValueKind != JsonValueKind.Object) continue;
                    if (Str(r, "category").Equals("asset", StringComparison.OrdinalIgnoreCase)) continue; // pas un fond
                    string title = Str(r, "title").Trim();
                    if (title.Length == 0) title = Path.GetFileName(proj);
                    string kind = KindOf(Str(r, "type"), Str(r, "file"));
                    list.Add(new WeWallpaper(title, PreviewOf(proj) ?? "", pj, kind, source));
                }
                catch (Exception ex) { Log.Error("Wallpaper Engine : " + proj, ex); }
            }
        }
        return list.DistinctBy(w => w.Project, StringComparer.OrdinalIgnoreCase)
            .OrderBy(w => w.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>
    /// Applique un fond Wallpaper Engine : projectFile = project.json (ou son dossier).
    /// Wallpaper Engine est lance s'il ne l'est pas ; il reecrit ensuite config.json, ce qui fait suivre les couleurs (ConfigChanged).
    /// </summary>
    public static bool Apply(string projectFile)
    {
        if (InstallDir is not { } dir) return false;
        if (Directory.Exists(projectFile)) projectFile = Path.Combine(projectFile, "project.json");
        if (!File.Exists(projectFile)) return false;
        var exe = Path.Combine(dir, Environment.Is64BitOperatingSystem ? "wallpaper64.exe" : "wallpaper32.exe");
        if (!File.Exists(exe)) exe = Path.Combine(dir, "wallpaper32.exe");
        if (!File.Exists(exe)) return false;
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = dir };
            foreach (var a in new[] { "-control", "openWallpaper", "-file", projectFile }) psi.ArgumentList.Add(a);
            Process.Start(psi)?.Dispose();
            return true;
        }
        catch (Exception ex) { Log.Error("Wallpaper Engine", ex); return false; }
    }

    /// <summary>Ferme le fond anime (une image classique est choisie) : sinon Wallpaper Engine reste par-dessus le bureau.</summary>
    public static void CloseWallpaper()
    {
        if (!Running || InstallDir is not { } dir) return;
        var exe = Path.Combine(dir, Environment.Is64BitOperatingSystem ? "wallpaper64.exe" : "wallpaper32.exe");
        if (!File.Exists(exe)) return;
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = dir };
            psi.ArgumentList.Add("-control"); psi.ArgumentList.Add("closeWallpaper");
            Process.Start(psi)?.Dispose();
        }
        catch (Exception ex) { Log.Error("Wallpaper Engine (fermeture)", ex); }
    }
}
