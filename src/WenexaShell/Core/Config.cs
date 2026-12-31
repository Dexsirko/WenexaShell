using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WenexaShell.Core;

public static class Paths
{
    public static string ConfigDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WenexaShell");
    public static string DataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WenexaShell");
    public static string ConfigFile => Path.Combine(ConfigDir, "shell.json");
    public static string StateFile => Path.Combine(DataDir, "state.json");
    public static string LogFile => Path.Combine(DataDir, "wenexa.log");
    public static string AppsCache => Path.Combine(DataDir, "apps.json");
    public static string DefaultWallpapers => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Wallpapers");
}

public static class Log
{
    private static readonly object Gate = new();

    public static void Info(string msg) => Write("INFO", msg);
    public static void Error(string msg, Exception? ex = null) => Write("ERREUR", ex == null ? msg : $"{msg} : {ex}");

    private static void Write(string level, string msg)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Paths.DataDir);
                var fi = new FileInfo(Paths.LogFile);
                if (fi.Exists && fi.Length > 1_000_000) fi.Delete();
                File.AppendAllText(Paths.LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {msg}{Environment.NewLine}");
            }
        }
        catch { /* le journal ne doit jamais faire planter le shell */ }
    }
}

public sealed class AppearanceConfig
{
    /// <summary>"dynamic" (couleurs du fond d'ecran) ou le nom d'un theme : mocha, nord, gruvbox, rosepine, tokyonight.</summary>
    public string Scheme { get; set; } = "dynamic";
    /// <summary>"dark" ou "light".</summary>
    public string Mode { get; set; } = "dark";
    public double Rounding { get; set; } = 20;
    /// <summary>Opacite des panneaux du shell (0.5 a 1).</summary>
    public double Transparency { get; set; } = 1.0;
    public double AnimationScale { get; set; } = 1.0;
}

public sealed class BarConfig
{
    public bool Enabled { get; set; } = true;
    /// <summary>left, right, top ou bottom.</summary>
    public string Position { get; set; } = "left";
    public double Size { get; set; } = 44;
    public int Workspaces { get; set; } = 5;
    public bool ShowActiveWindow { get; set; } = true;
    public bool Clock24h { get; set; } = true;
}

public sealed class BorderConfig
{
    public bool Enabled { get; set; } = true;
    public double Thickness { get; set; } = 8;
    public double Rounding { get; set; } = 22;
}

public sealed class OpacityConfig
{
    public bool Enabled { get; set; } = true;
    public double Focused { get; set; } = 0.97;
    public double Unfocused { get; set; } = 0.88;
    public List<string> Exclude { get; set; } = ["process:vlc", "process:mpv", "process:obs64", "process:mstsc"];
}

public sealed class WindowManagerConfig
{
    public bool Enabled { get; set; } = true;
    /// <summary>dwindle ou master.</summary>
    public string Layout { get; set; } = "dwindle";
    public int GapsIn { get; set; } = 6;
    public int GapsOut { get; set; } = 10;
    public double SplitRatio { get; set; } = 0.5;
    public bool Animations { get; set; } = true;
    public int AnimationMs { get; set; } = 160;
    public bool FocusedBorder { get; set; } = true;
    public bool RoundedCorners { get; set; } = true;
    public OpacityConfig Opacity { get; set; } = new();
    /// <summary>Fenetres jamais gerees. Formats : "process:nom", "class:Classe", "title:texte".</summary>
    public List<string> Ignore { get; set; } = [];
    /// <summary>Fenetres laissees flottantes.</summary>
    public List<string> Float { get; set; } = ["title:Calculatrice", "title:Calculator", "process:Taskmgr", "class:#32770", "class:OperationStatusWindow"];
}

public sealed class LauncherConfig
{
    public bool WinKeyOpens { get; set; } = true;
    public int MaxShown { get; set; } = 7;
    public string WallpapersDir { get; set; } = "";
    public List<string> Hidden { get; set; } = [];
}

public sealed class DashboardConfig
{
    /// <summary>Ville pour la meteo (vide = pas de meteo).</summary>
    public string WeatherLocation { get; set; } = "";
    public bool ShowMedia { get; set; } = true;
    public bool ShowPerformance { get; set; } = true;
}

public sealed class AppsConfig
{
    public string Terminal { get; set; } = "wt.exe";
    /// <summary>Vide = navigateur par defaut.</summary>
    public string Browser { get; set; } = "";
    public string Explorer { get; set; } = "explorer.exe";
    /// <summary>Vide = VS Code s'il est installe, sinon le Bloc-notes.</summary>
    public string Editor { get; set; } = "";
}

public sealed class ShellConfig
{
    public AppearanceConfig Appearance { get; set; } = new();
    public BarConfig Bar { get; set; } = new();
    public BorderConfig Border { get; set; } = new();
    public WindowManagerConfig WindowManager { get; set; } = new();
    /// <summary>keep (garder), autohide (masquer automatiquement) ou hide (cacher).</summary>
    public string Taskbar { get; set; } = "autohide";
    public LauncherConfig Launcher { get; set; } = new();
    public DashboardConfig Dashboard { get; set; } = new();
    public bool Osd { get; set; } = true;
    public AppsConfig Apps { get; set; } = new();
    /// <summary>Raccourcis ajoutes ou remplaces. Une valeur vide desactive le raccourci.</summary>
    public Dictionary<string, string> Keybinds { get; set; } = new();

    [JsonIgnore] public Dictionary<string, string> EffectiveKeybinds { get; private set; } = new();

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static Dictionary<string, string> DefaultKeybinds()
    {
        var k = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Win+Q"] = "window.close",
            ["Win+F"] = "window.fullscreen",
            ["Win+Alt+Space"] = "window.float",
            ["Win+Left"] = "window.focus left",
            ["Win+Right"] = "window.focus right",
            ["Win+Up"] = "window.focus up",
            ["Win+Down"] = "window.focus down",
            ["Win+Shift+Left"] = "window.move left",
            ["Win+Shift+Right"] = "window.move right",
            ["Win+Shift+Up"] = "window.move up",
            ["Win+Shift+Down"] = "window.move down",
            ["Win+Alt+Left"] = "layout.ratio -0.05",
            ["Win+Alt+Right"] = "layout.ratio +0.05",
            ["Win+Shift+Space"] = "layout.toggle",
            ["Win+Ctrl+Left"] = "workspace.prev",
            ["Win+Ctrl+Right"] = "workspace.next",
            ["Win+T"] = "app terminal",
            ["Win+W"] = "app browser",
            ["Win+E"] = "app explorer",
            ["Win+C"] = "app editor",
            ["Win+N"] = "dashboard.toggle",
            ["Win+Escape"] = "session.toggle",
            ["Win+Shift+M"] = "volume mute",
            ["Ctrl+Win+Space"] = "media playpause",
            ["Ctrl+Win+OemPlus"] = "media next",
            ["Ctrl+Win+OemMinus"] = "media prev",
            ["Ctrl+Win+Alt+R"] = "shell.reload",
            ["Ctrl+Win+Shift+R"] = "shell.quit",
        };
        for (int i = 1; i <= 10; i++)
        {
            string key = (i % 10).ToString();
            k[$"Win+{key}"] = $"workspace.go {i}";
            k[$"Win+Alt+{key}"] = $"window.toWorkspace {i}";
            k[$"Win+Shift+{key}"] = $"window.toWorkspaceSilent {i}";
        }
        return k;
    }

    public static ShellConfig Load()
    {
        ShellConfig cfg;
        try
        {
            Directory.CreateDirectory(Paths.ConfigDir);
            if (File.Exists(Paths.ConfigFile))
            {
                cfg = JsonSerializer.Deserialize<ShellConfig>(File.ReadAllText(Paths.ConfigFile), Json) ?? new ShellConfig();
            }
            else
            {
                cfg = new ShellConfig();
                cfg.Save();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Configuration illisible, valeurs par defaut utilisees", ex);
            cfg = new ShellConfig();
            cfg.LoadError = ex.Message;
        }

        var binds = DefaultKeybinds();
        foreach (var (key, action) in cfg.Keybinds)
        {
            if (string.IsNullOrWhiteSpace(action)) binds.Remove(key);
            else binds[key] = action;
        }
        cfg.EffectiveKeybinds = binds;
        cfg.Clamp();
        return cfg;
    }

    [JsonIgnore] public string? LoadError { get; private set; }

    private void Clamp()
    {
        Appearance.Transparency = Math.Clamp(Appearance.Transparency, 0.5, 1);
        Appearance.AnimationScale = Math.Clamp(Appearance.AnimationScale, 0, 3);
        Bar.Size = Math.Clamp(Bar.Size, 28, 96);
        Bar.Workspaces = Math.Clamp(Bar.Workspaces, 1, 10);
        Border.Thickness = Math.Clamp(Border.Thickness, 0, 40);
        WindowManager.SplitRatio = Math.Clamp(WindowManager.SplitRatio, 0.1, 0.9);
        WindowManager.Opacity.Focused = Math.Clamp(WindowManager.Opacity.Focused, 0.2, 1);
        WindowManager.Opacity.Unfocused = Math.Clamp(WindowManager.Opacity.Unfocused, 0.2, 1);
        Launcher.MaxShown = Math.Clamp(Launcher.MaxShown, 3, 15);
    }

    public void Save()
    {
        Directory.CreateDirectory(Paths.ConfigDir);
        File.WriteAllText(Paths.ConfigFile, JsonSerializer.Serialize(this, Json));
    }

    public string WallpapersDir => string.IsNullOrWhiteSpace(Launcher.WallpapersDir)
        ? Paths.DefaultWallpapers
        : Environment.ExpandEnvironmentVariables(Launcher.WallpapersDir);
}
