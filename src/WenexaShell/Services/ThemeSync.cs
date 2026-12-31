using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using WenexaShell.Core;

namespace WenexaShell.Services;

/// <summary>
/// Applique les couleurs du shell aux autres interfaces : accent de Windows, Terminal Windows,
/// Spotify (Spicetify) et Discord (Vencord, BetterDiscord, Vesktop). Tout est sauvegarde et reversible.
/// </summary>
public static partial class ThemeSync
{
    private static readonly DispatcherTimer Debounce = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private static string _lastKey = "";
    private static bool _spicetifyApplied;
    private static string BackupFile => Path.Combine(Paths.DataDir, "backup", "accent.json");

    /// <summary>Message a montrer a l'utilisateur (titre, texte).</summary>
    public static event Action<string, string>? Message;
    private static void Say(string title, string? text) { if (!string.IsNullOrEmpty(text)) Message?.Invoke(title, text); }
    private static readonly DispatcherTimer Updates = new() { Interval = TimeSpan.FromMinutes(3) };

    public static void Start()
    {
        // Spotify / Discord se mettent a jour et perdent nos couleurs : on les remet
        Updates.Tick += (_, _) =>
        {
            var ig = App.Config.Integrations;
            if (!ig.Spotify && !ig.Discord) return;
            var pal = Theme.Current;
            Task.Run(() => { try { AppSkins.EnsureAfterUpdate(pal, ig.Spotify, ig.Discord); } catch (Exception ex) { Log.Error("Themes Spotify/Discord", ex); } });
        };
        Updates.Start();
        Debounce.Tick += (_, _) => { Debounce.Stop(); Run(); };
        Theme.Changed += _ => { Debounce.Stop(); Debounce.Start(); };
        Debounce.Start();
    }

    /// <summary>Applique tout de suite (bouton des parametres).</summary>
    public static void Run(bool force = false)
    {
        var p = Theme.Current;
        var ig = App.Config.Integrations;
        bool dark = Theme.Dark;
        string key = $"{Hex(p.Primary)}{Hex(p.Surface)}{dark}{ig.WindowsAccent}{ig.Terminal}{ig.Spotify}{ig.Discord}{ig.VsCode}{ig.JetBrains}{ig.Explorer}";
        if (!force && key == _lastKey) return;
        _lastKey = key;
        Task.Run(() =>
        {
            void Step(string name, Action a) { try { a(); } catch (Exception ex) { Log.Error("Theme " + name, ex); } }
            if (ig.WindowsAccent) Step("Windows", () => ApplyWindows(p, dark)); else Step("Windows (retour)", RestoreWindows);
            if (ig.Terminal) Step("Terminal", () => ApplyTerminal(p));
            // sans outil externe : WenexaShell ajoute lui-meme sa feuille de style a Spotify et a Discord
            if (ig.Spotify) Step("Spotify", () => Say("Spotify", AppSkins.ApplySpotify(p)));
            if (ig.Discord) Step("Discord", () => { ApplyDiscord(p); Say("Discord", AppSkins.ApplyDiscord(p)); });
            if (ig.VsCode) Step("VS Code", () => ApplyVsCode(p, dark));
            if (ig.JetBrains) Step("JetBrains", () => ApplyJetBrains(p, dark));
            if (ig.Explorer && !ig.WindowsAccent) Step("Explorateur", () => ApplyAppsMode(dark));
        });
    }

    private static string Hex(Color c) => $"{c.R:x2}{c.G:x2}{c.B:x2}";
    private static Color Shade(Color c, double l, double satMul = 1)
    {
        var h = Theme.Hsl.From(c);
        return new Theme.Hsl(h.H, Math.Clamp(h.S * satMul, 0, 1), l).ToColor();
    }

    // ------------------------------------------------------------------ Windows

    private const string DwmKey = @"Software\Microsoft\Windows\DWM";
    private const string AccentKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent";
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private static readonly (string Key, string Name)[] Saved =
    [
        (DwmKey, "AccentColor"), (DwmKey, "ColorizationColor"), (DwmKey, "ColorizationAfterglow"),
        (AccentKey, "AccentPalette"), (AccentKey, "AccentColorMenu"), (AccentKey, "StartColorMenu"),
        (PersonalizeKey, "AppsUseLightTheme"), (PersonalizeKey, "SystemUsesLightTheme"),
        (@"Control Panel\Desktop", "AutoColorization"),
    ];

    private sealed record SavedValue(string Key, string Name, string Kind, string? Value);

    private static void Backup()
    {
        if (File.Exists(BackupFile)) return;
        var list = new List<SavedValue>();
        foreach (var (k, n) in Saved)
        {
            using var key = Registry.CurrentUser.OpenSubKey(k);
            var v = key?.GetValue(n);
            list.Add(v switch
            {
                int i => new SavedValue(k, n, "dword", i.ToString()),
                byte[] b => new SavedValue(k, n, "binary", Convert.ToBase64String(b)),
                string s => new SavedValue(k, n, "string", s),
                _ => new SavedValue(k, n, "missing", null),
            });
        }
        Directory.CreateDirectory(Path.GetDirectoryName(BackupFile)!);
        File.WriteAllText(BackupFile, JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static int Abgr(Color c) => unchecked((int)(0xFF000000u | ((uint)c.B << 16) | ((uint)c.G << 8) | c.R));
    private static int Argb(Color c, byte a) => unchecked((int)(((uint)a << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B));

    /// <summary>Couleur d'accent de Windows : menu Demarrer, barre des taches, Parametres, selection de l'Explorateur.</summary>
    private static void ApplyWindows(Palette p, bool dark)
    {
        Backup();
        // 8 nuances de la couleur principale, de la plus claire a la plus foncee
        double[] ls = [0.86, 0.76, 0.66, 0.52, 0.40, 0.30, 0.22, 0.16];
        var shades = ls.Select(l => Shade(p.Primary, l, 1.05)).ToArray();
        var palette = new byte[32];
        for (int i = 0; i < 8; i++) { palette[i * 4] = shades[i].R; palette[i * 4 + 1] = shades[i].G; palette[i * 4 + 2] = shades[i].B; palette[i * 4 + 3] = 0; }

        using (var a = Registry.CurrentUser.CreateSubKey(AccentKey))
        {
            a.SetValue("AccentPalette", palette, RegistryValueKind.Binary);
            a.SetValue("AccentColorMenu", Abgr(shades[4]), RegistryValueKind.DWord);
            a.SetValue("StartColorMenu", Abgr(shades[5]), RegistryValueKind.DWord);
        }
        using (var d = Registry.CurrentUser.CreateSubKey(DwmKey))
        {
            d.SetValue("AccentColor", Abgr(shades[3]), RegistryValueKind.DWord);
            d.SetValue("ColorizationColor", Argb(shades[3], 0xC4), RegistryValueKind.DWord);
            d.SetValue("ColorizationAfterglow", Argb(shades[3], 0xC4), RegistryValueKind.DWord);
        }
        using (var t = Registry.CurrentUser.CreateSubKey(PersonalizeKey))
        {
            t.SetValue("AppsUseLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
            t.SetValue("SystemUsesLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
        }
        using (var c = Registry.CurrentUser.CreateSubKey(@"Control Panel\Desktop"))
            c.SetValue("AutoColorization", "0", RegistryValueKind.String);
        Broadcast();
    }

    /// <summary>Remet l'accent et le mode de Windows d'avant WenexaShell.</summary>
    public static void RestoreWindows()
    {
        if (!File.Exists(BackupFile)) return;
        var list = JsonSerializer.Deserialize<List<SavedValue>>(File.ReadAllText(BackupFile)) ?? [];
        foreach (var v in list)
        {
            using var key = Registry.CurrentUser.CreateSubKey(v.Key);
            switch (v.Kind)
            {
                case "dword": key.SetValue(v.Name, int.Parse(v.Value!), RegistryValueKind.DWord); break;
                case "binary": key.SetValue(v.Name, Convert.FromBase64String(v.Value!), RegistryValueKind.Binary); break;
                case "string": key.SetValue(v.Name, v.Value!, RegistryValueKind.String); break;
                default: key.DeleteValue(v.Name, false); break;
            }
        }
        File.Delete(BackupFile);
        Broadcast();
        Log.Info("Accent de Windows remis comme avant");
    }

    private static void Broadcast()
    {
        const uint WM_SETTINGCHANGE = 0x1A, SMTO_ABORTIFHUNG = 2;
        Native.SendMessageTimeout(new IntPtr(0xFFFF), WM_SETTINGCHANGE, IntPtr.Zero, "ImmersiveColorSet", SMTO_ABORTIFHUNG, 1000, out _);
        Native.SendMessageTimeout(new IntPtr(0xFFFF), WM_SETTINGCHANGE, IntPtr.Zero, "WindowsThemeElement", SMTO_ABORTIFHUNG, 1000, out _);
    }

    // ------------------------------------------------------------------ Terminal Windows

    public static IEnumerable<string> TerminalSettingsFiles()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (var f in new[]
        {
            Path.Combine(local, @"Packages\Microsoft.WindowsTerminal_8wekyb3d8bbwe\LocalState\settings.json"),
            Path.Combine(local, @"Packages\Microsoft.WindowsTerminalPreview_8wekyb3d8bbwe\LocalState\settings.json"),
            Path.Combine(local, @"Microsoft\Windows Terminal\settings.json"),
        })
            if (File.Exists(f)) yield return f;
    }

    /// <summary>Palette "Wenexa" du terminal, mise a jour avec les couleurs du shell.</summary>
    private static void ApplyTerminal(Palette p)
    {
        foreach (var file in TerminalSettingsFiles())
        {
            var root = JsonNode.Parse(File.ReadAllText(file), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })?.AsObject();
            if (root == null) continue;
            string H(Color c) => "#" + Hex(c);
            var scheme = new JsonObject
            {
                ["name"] = "Wenexa",
                ["background"] = H(p.Surface), ["foreground"] = H(p.OnSurface),
                ["cursorColor"] = H(p.Primary), ["selectionBackground"] = H(p.PrimaryContainer),
                ["black"] = H(p.SurfaceHigh), ["red"] = H(p.Error), ["green"] = "#a6e3a1", ["yellow"] = "#f9e2af",
                ["blue"] = H(p.Secondary), ["purple"] = H(p.Primary), ["cyan"] = H(p.Tertiary), ["white"] = H(p.OnSurfaceVariant),
                ["brightBlack"] = H(p.Outline), ["brightRed"] = H(Shade(p.Error, 0.82)), ["brightGreen"] = "#b9eab5", ["brightYellow"] = "#fbe9c2",
                ["brightBlue"] = H(Shade(p.Secondary, 0.85)), ["brightPurple"] = H(Shade(p.Primary, 0.88)), ["brightCyan"] = H(Shade(p.Tertiary, 0.86)), ["brightWhite"] = H(p.OnSurface),
            };
            var schemes = root["schemes"] as JsonArray ?? new JsonArray();
            root["schemes"] = schemes;
            var old = schemes.FirstOrDefault(s => s?["name"]?.GetValue<string>() == "Wenexa");
            // theme de la fenetre (barre d'onglets) aux couleurs du shell
            var wtTheme = new JsonObject
            {
                ["name"] = "Wenexa",
                ["tab"] = new JsonObject { ["background"] = H(p.Surface) + "00", ["unfocusedBackground"] = H(p.Surface) + "00", ["showCloseButton"] = "hover" },
                ["tabRow"] = new JsonObject { ["background"] = H(p.Surface) + "C7", ["unfocusedBackground"] = H(p.Surface) + "C7" },
                ["window"] = new JsonObject { ["applicationTheme"] = Theme.Dark ? "dark" : "light", ["useMica"] = false },
            };
            var themes = root["themes"] as JsonArray ?? new JsonArray();
            root["themes"] = themes;
            var oldTheme = themes.FirstOrDefault(t => t?["name"]?.GetValue<string>() == "Wenexa");
            bool themeSame = oldTheme != null && oldTheme.ToJsonString() == wtTheme.ToJsonString() && root["theme"]?.GetValue<string>() == "Wenexa";
            if (old != null && old.ToJsonString() == scheme.ToJsonString() && themeSame) continue;
            if (oldTheme != null) themes.Remove(oldTheme);
            themes.Add(wtTheme);
            root["theme"] = "Wenexa";
            if (old != null) schemes.Remove(old);
            schemes.Add(scheme);
            if (root["profiles"] is JsonObject profiles)
            {
                if (profiles["defaults"] is not JsonObject defs) { defs = new JsonObject(); profiles["defaults"] = defs; }
                defs["colorScheme"] = "Wenexa";
            }
            var bak = Path.Combine(Paths.DataDir, "backup", "terminal-settings.json");
            if (!File.Exists(bak)) { Directory.CreateDirectory(Path.GetDirectoryName(bak)!); File.Copy(file, bak); }
            File.WriteAllText(file, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        }
    }

    // ------------------------------------------------------------------ Spotify (Spicetify)

    public static string? SpicetifyExe()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();
        dirs.Add(Path.Combine(local, @"Microsoft\WinGet\Links"));
        dirs.Add(Path.Combine(local, "spicetify"));
        foreach (var d in dirs)
        {
            try { var f = Path.Combine(d.Trim(), "spicetify.exe"); if (File.Exists(f)) return f; } catch { }
        }
        try
        {
            var pk = Path.Combine(local, @"Microsoft\WinGet\Packages");
            if (Directory.Exists(pk))
                foreach (var d in Directory.EnumerateDirectories(pk, "Spicetify.Spicetify*"))
                    if (File.Exists(Path.Combine(d, "spicetify.exe"))) return Path.Combine(d, "spicetify.exe");
        }
        catch { }
        return null;
    }

    private static void ApplySpotify(Palette p)
    {
        var exe = SpicetifyExe();
        if (exe == null) { Log.Info("Spicetify introuvable : theme Spotify ignore"); return; }
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "spicetify", "Themes", "Wenexa");
        Directory.CreateDirectory(dir);
        var ini = new StringBuilder("[Wenexa]\n");
        void C(string k, Color c) => ini.Append($"{k,-20} = {Hex(c)}\n");
        C("text", p.OnSurface); C("subtext", p.OnSurfaceVariant); C("main", p.Surface); C("main-elevated", p.SurfaceContainer);
        C("sidebar", p.Surface); C("player", p.SurfaceContainer); C("card", p.SurfaceHigh); C("shadow", Colors.Black);
        C("selected-row", p.OnSurfaceVariant); C("button", p.Primary); C("button-active", p.Primary); C("button-disabled", p.Outline);
        C("tab-active", p.SurfaceHigh); C("notification", p.Primary); C("notification-error", p.Error); C("misc", p.Outline);
        C("highlight", p.SurfaceHigh); C("highlight-elevated", p.SurfaceHighest);
        File.WriteAllText(Path.Combine(dir, "color.ini"), ini.ToString());
        var css = Path.Combine(dir, "user.css");
        if (!File.Exists(css))
            File.WriteAllText(css, "/* Theme Wenexa (genere par WenexaShell) */\n.main-nowPlayingBar-container, .Root__nav-bar, .Root__main-view { border-radius: 14px; }\n");

        var cfg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "spicetify", "config-xpui.ini");
        bool isCurrent = _spicetifyApplied || File.Exists(cfg) && System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(cfg), @"current_theme\s*=\s*Wenexa\b");
        if (!isCurrent)
        {
            RunHidden(exe, "config current_theme Wenexa color_scheme Wenexa inject_css 1 replace_colors 1");
            RunHidden(exe, "apply");
            _spicetifyApplied = true;
        }
        else RunHidden(exe, "refresh");
    }

    private static void RunHidden(string exe, string args)
    {
        using var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true });
        p?.WaitForExit(60000);
    }

    // ------------------------------------------------------------------ Discord

    public static IEnumerable<string> DiscordThemeDirs()
    {
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        foreach (var d in new[] { "Vencord", "Equicord", "BetterDiscord", "Vesktop" })
        {
            var root = Path.Combine(roaming, d);
            if (Directory.Exists(root)) yield return Path.Combine(root, "themes");
        }
    }

    private static void ApplyDiscord(Palette p)
    {
        string H(Color c) => "#" + Hex(c);
        var css = $$"""
            /**
             * @name Wenexa
             * @author WenexaShell
             * @version 1.0.0
             * @description Couleurs de WenexaShell (mises a jour avec le fond d'ecran).
             */
            :root, .theme-dark, .theme-darker, .theme-midnight, .visual-refresh {
              --wx-surface: {{H(p.Surface)}}; --wx-container: {{H(p.SurfaceContainer)}}; --wx-high: {{H(p.SurfaceHigh)}}; --wx-highest: {{H(p.SurfaceHighest)}};
              --wx-text: {{H(p.OnSurface)}}; --wx-muted: {{H(p.OnSurfaceVariant)}}; --wx-primary: {{H(p.Primary)}}; --wx-on-primary: {{H(p.OnPrimary)}};
              --background-primary: var(--wx-surface); --background-secondary: var(--wx-container); --background-secondary-alt: var(--wx-high);
              --background-tertiary: var(--wx-surface); --background-floating: var(--wx-container); --background-accent: var(--wx-highest);
              --background-base-lowest: var(--wx-surface); --background-base-lower: var(--wx-surface); --background-base-low: var(--wx-container);
              --background-surface-high: var(--wx-container); --background-surface-higher: var(--wx-high); --background-surface-highest: var(--wx-highest);
              --bg-base-primary: var(--wx-surface); --bg-base-secondary: var(--wx-container); --bg-base-tertiary: var(--wx-surface);
              --channeltextarea-background: var(--wx-high); --modal-background: var(--wx-container); --chat-background: var(--wx-surface);
              --text-normal: var(--wx-text); --text-default: var(--wx-text); --text-muted: var(--wx-muted); --header-primary: var(--wx-text);
              --header-secondary: var(--wx-muted); --interactive-normal: var(--wx-muted); --interactive-hover: var(--wx-text); --interactive-active: var(--wx-text);
              --brand-500: var(--wx-primary); --brand-560: var(--wx-primary); --brand-experiment: var(--wx-primary); --text-link: var(--wx-primary);
              --control-brand-foreground: var(--wx-primary); --button-filled-brand-background: var(--wx-primary); --button-filled-brand-text: var(--wx-on-primary);
            }
            """;
        foreach (var dir in DiscordThemeDirs())
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "wenexa.theme.css"), css);
        }
    }
}
