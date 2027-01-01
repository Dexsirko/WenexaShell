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
    private static readonly HashSet<string> Once = [];
    /// <summary>N'ecrit le message qu'une fois par session (etats qui se repetent a chaque synchronisation).</summary>
    public static void InfoOnce(string msg) { lock (Once) if (!Once.Add(msg)) return; Write("INFO", msg); }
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
    /// <summary>Variante du theme dynamique : tonalspot, vibrant, expressive, fidelity, rainbow, neutral, monochrome.</summary>
    public string Variant { get; set; } = "tonalspot";
    /// <summary>Pack d'icones (dossier dans %APPDATA%\\WenexaShell\\icons) ; vide = icones de Windows.</summary>
    public string IconPack { get; set; } = "";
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
    /// <summary>Zone de notification (icones des applis en arriere-plan).</summary>
    public bool ShowTray { get; set; } = true;
    /// <summary>Applis ouvertes non epinglees, apres les favoris.</summary>
    public bool ShowOpenApps { get; set; } = true;
    /// <summary>Icones des fenetres dans les pastilles des bureaux.</summary>
    public bool WorkspaceIcons { get; set; } = true;
    /// <summary>left, right, top ou bottom.</summary>
    public string Position { get; set; } = "left";
    public double Size { get; set; } = 44;
    public int Workspaces { get; set; } = 5;
    public bool ShowActiveWindow { get; set; } = true;
    public bool Clock24h { get; set; } = true;
    /// <summary>dots (points) ou numbers (numeros).</summary>
    public string WorkspaceStyle { get; set; } = "dots";
    /// <summary>Applis favorites dans la barre (avec un point sous celles qui tournent).</summary>
    public bool ShowFavorites { get; set; } = true;
    /// <summary>Petit visualiseur audio quand de la musique joue.</summary>
    public bool ShowVisualizer { get; set; } = true;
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
    public double Focused { get; set; } = 0.95;
    public double Unfocused { get; set; } = 0.85;
    public List<string> Exclude { get; set; } = ["process:vlc", "process:mpv", "process:obs64", "process:mstsc"];
}

public sealed class WindowManagerConfig
{
    public bool Enabled { get; set; } = true;
    /// <summary>dwindle ou master.</summary>
    public string Layout { get; set; } = "dwindle";
    public int GapsIn { get; set; } = 5;
    public int GapsOut { get; set; } = 10;
    public double SplitRatio { get; set; } = 0.5;
    public bool Animations { get; set; } = true;
    public int AnimationMs { get; set; } = 320;
    /// <summary>Voile sombre derriere les bureaux speciaux (dim_special de Hyprland).</summary>
    public bool DimSpecial { get; set; } = true;
    /// <summary>Alt+Tab du shell (fenetres de tous les bureaux, change de bureau) au lieu de celui de Windows.</summary>
    public bool AltTab { get; set; } = true;
    /// <summary>La fenetre sous la souris prend le focus (follow_mouse de Hyprland).</summary>
    public bool FocusFollowsMouse { get; set; } = true;
    public bool FocusedBorder { get; set; } = true;
    public bool RoundedCorners { get; set; } = true;
    public OpacityConfig Opacity { get; set; } = new();
    /// <summary>Fenetres jamais gerees. Formats : "process:nom", "class:Classe", "title:texte".</summary>
    public List<string> Ignore { get; set; } = [];
    /// <summary>Fenetres laissees flottantes.</summary>
    public List<string> Float { get; set; } = ["title:Calculatrice", "title:Calculator", "process:Taskmgr", "class:#32770", "class:OperationStatusWindow",
        "title:Discord Updater", "title:Picture-in-Picture", "title:Incrustation vid\u00e9o",
        "class:SunAwtDialog", "title:splash", "title:Welcome to IntelliJ IDEA", "title:Bienvenue dans IntelliJ IDEA"];
    /// <summary>Win + clic gauche glisse une fenetre, Win + clic droit la redimensionne, Win + molette change de bureau.</summary>
    public bool MouseBinds { get; set; } = true;
    /// <summary>
    /// Bureaux speciaux (comme les "special workspaces" de Hyprland) : ils s'affichent par-dessus le bureau courant.
    /// rules : fenetres qui y vont toutes seules ; exec : commande lancee s'il est vide.
    /// </summary>
    public Dictionary<string, SpecialConfig> Specials { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["music"] = new() { Rules = ["process:Spotify"], Exec = "spotify:" },
        ["chat"] = new() { Rules = ["process:Discord", "process:Vesktop"], Exec = "app:Discord" },
        ["term"] = new() { Rules = ["title:WenexaTerm"], Exec = "wt.exe -w wenexa-term --title WenexaTerm --suppressApplicationTitle" },
        ["magic"] = new(),
    };
}

public sealed class SpecialConfig
{
    public List<string> Rules { get; set; } = [];
    public string Exec { get; set; } = "";
}

public sealed class IntegrationsConfig
{
    /// <summary>Couleur d'accent de Windows (menu Demarrer, barre des taches, Parametres, Explorateur) tiree du theme.</summary>
    public bool WindowsAccent { get; set; } = true;
    /// <summary>Barres de titre des fenetres aux couleurs du theme (Windows 11).</summary>
    public bool TitleBars { get; set; } = true;
    /// <summary>Palette "Wenexa" du Terminal Windows mise a jour avec le theme.</summary>
    public bool Terminal { get; set; } = true;
    /// <summary>Logo affiche par fastfetch dans le terminal : wenexa, windows, none, ou le chemin d'une image.</summary>
    public string TerminalLogo { get; set; } = "wenexa";
    /// <summary>Theme Spicetify "Wenexa" pour Spotify.</summary>
    public bool Spotify { get; set; } = false;
    /// <summary>Theme CSS pour Vencord / BetterDiscord / Vesktop.</summary>
    public bool Discord { get; set; } = false;
    /// <summary>Couleurs tirees du fond anime de Wallpaper Engine quand il tourne.</summary>
    public bool WallpaperEngine { get; set; } = true;
    /// <summary>Theme "Wenexa" pour VS Code (extension locale, mise a jour avec le theme).</summary>
    public bool VsCode { get; set; } = true;
    /// <summary>Jeu de couleurs "Wenexa" pour les IDE JetBrains (IntelliJ, PyCharm, Rider...).</summary>
    public bool JetBrains { get; set; } = true;
    /// <summary>Explorateur de fichiers : mode sombre / clair et fond translucide aux couleurs du theme.</summary>
    public bool Explorer { get; set; } = true;
}

public sealed class TopBarConfig
{
    /// <summary>Barre d'informations en haut de l'ecran (musique, date, meteo, performances).</summary>
    public bool Enabled { get; set; } = true;
    public int Size { get; set; } = 34;
    public bool ShowMedia { get; set; } = true;
    public bool ShowWeather { get; set; } = true;
    public bool ShowStats { get; set; } = true;
}

public sealed class LauncherConfig
{
    public bool WinKeyOpens { get; set; } = true;
    public int MaxShown { get; set; } = 7;
    public string WallpapersDir { get; set; } = "";
    public List<string> Hidden { get; set; } = [];
    /// <summary>Applis epinglees (identifiants du menu Demarrer). Ctrl+P dans le lanceur pour epingler.</summary>
    public List<string> Favorites { get; set; } = [];
    /// <summary>Vrai quand les favoris de depart (Spotify, Discord, navigateur...) ont ete proposes.</summary>
    public bool FavoritesSeeded { get; set; }
}

public sealed class DashboardConfig
{
    /// <summary>Ville pour la meteo ; "auto" = position approximative d'apres l'adresse IP ; vide = pas de meteo.</summary>
    public string WeatherLocation { get; set; } = "auto";
    public bool ShowVisualizer { get; set; } = true;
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
    public string Taskbar { get; set; } = "hide";
    public TopBarConfig TopBar { get; set; } = new();
    /// <summary>Souris contre le bord droit : panneau de reglages ; contre le haut : tableau de bord (comme Caelestia).</summary>
    public bool EdgeHover { get; set; } = true;
    public LauncherConfig Launcher { get; set; } = new();
    public DashboardConfig Dashboard { get; set; } = new();
    public bool Osd { get; set; } = true;
    /// <summary>Cache les bannieres de Windows : seules les notifications du shell s'affichent (elles restent dans le centre de Windows).</summary>
    public bool ReplaceWindowsNotifications { get; set; } = true;
    /// <summary>Cherche une nouvelle version sur GitHub au demarrage puis toutes les 6 h (une notification, rien n'est installe sans clic).</summary>
    public bool CheckUpdates { get; set; } = true;
    public AppsConfig Apps { get; set; } = new();
    public IntegrationsConfig Integrations { get; set; } = new();
    /// <summary>hyprland (raccourcis par defaut de Hyprland) ou wenexa (facon Caelestia).</summary>
    public string KeybindPreset { get; set; } = "hyprland";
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

    public static readonly string[] Presets = ["hyprland", "wenexa"];

    public static Dictionary<string, string> DefaultKeybinds(string preset = "hyprland")
    {
        var k = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // communs aux deux prereglages
            ["Win+F"] = "window.fullscreen",
            ["Win+Alt+F"] = "window.maximize",
            ["Win+Left"] = "window.focus left",
            ["Win+Right"] = "window.focus right",
            ["Win+Up"] = "window.focus up",
            ["Win+Down"] = "window.focus down",
            ["Win+Shift+Left"] = "window.move left",
            ["Win+Shift+Right"] = "window.move right",
            ["Win+Shift+Up"] = "window.move up",
            ["Win+Shift+Down"] = "window.move down",
            ["Win+Ctrl+Left"] = "workspace.prev",
            ["Win+Ctrl+Right"] = "workspace.next",
            ["Win+J"] = "layout.toggle",
            ["Win+S"] = "special.toggle magic",
            ["Win+Ctrl+S"] = "window.toSpecial magic", // Win+Maj+S reste la capture d'ecran de Windows
            ["Win+Oem3"] = "special.toggle term",
            ["Win+Oem7"] = "special.toggle term",
            ["Win+N"] = "dashboard.toggle",
            ["Win+Escape"] = "session.toggle",
            ["Win+Alt+S"] = "settings.open",
            ["Win+A"] = "controlcenter.toggle",
            ["Win+Alt+N"] = "notifications.toggle",
            ["Win+Shift+M"] = "volume mute",
            ["Ctrl+Win+Space"] = "media playpause",
            ["Ctrl+Win+OemPlus"] = "media next",
            ["Ctrl+Win+OemMinus"] = "media prev",
            ["Ctrl+Win+Alt+R"] = "shell.reload",
            ["Ctrl+Win+Shift+R"] = "shell.quit",
        };
        if (preset.Equals("wenexa", StringComparison.OrdinalIgnoreCase))
        {
            // facon Caelestia
            k["Win+Q"] = "window.close";
            k["Win+T"] = "app terminal";
            k["Win+W"] = "app browser";
            k["Win+E"] = "files.open";
            k["Win+C"] = "app editor";
            k["Win+Alt+Space"] = "window.float";
            k["Win+Alt+Left"] = "layout.ratio -0.05";
            k["Win+Alt+Right"] = "layout.ratio +0.05";
            k["Win+Shift+Space"] = "layout.toggle";
            k["Win+M"] = "special.toggle music";
            k["Win+D"] = "special.toggle chat";
            for (int i = 1; i <= 10; i++)
            {
                string key = (i % 10).ToString();
                k[$"Win+{key}"] = $"workspace.go {i}";
                k[$"Win+Alt+{key}"] = $"window.toWorkspace {i}";
                k[$"Win+Shift+{key}"] = $"window.toWorkspaceSilent {i}";
            }
        }
        else
        {
            // raccourcis par defaut de Hyprland (hyprland.conf)
            k["Win+Q"] = "app terminal";
            k["Win+Return"] = "app terminal";
            k["Win+C"] = "window.close";
            k["Win+M"] = "special.toggle music";
            k["Win+D"] = "special.toggle chat";
            k["Win+E"] = "files.open";
            k["Win+B"] = "app browser";
            k["Win+V"] = "window.float";
            k["Win+R"] = "launcher.toggle";
            k["Win+P"] = "window.center";
            k["Win+Ctrl+Up"] = "layout.ratio +0.05";
            k["Win+Ctrl+Down"] = "layout.ratio -0.05";
            for (int i = 1; i <= 10; i++)
            {
                string key = (i % 10).ToString();
                k[$"Win+{key}"] = $"workspace.go {i}";
                k[$"Win+Shift+{key}"] = $"window.toWorkspace {i}";
                k[$"Win+Alt+{key}"] = $"window.toWorkspaceSilent {i}";
            }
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

        var binds = DefaultKeybinds(cfg.KeybindPreset);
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
        TopBar.Size = Math.Clamp(TopBar.Size, 24, 64);
        Bar.Workspaces = Math.Clamp(Bar.Workspaces, 1, 10);
        Border.Thickness = Math.Clamp(Border.Thickness, 0, 40);
        WindowManager.SplitRatio = Math.Clamp(WindowManager.SplitRatio, 0.1, 0.9);
        if (WindowManager.AnimationMs == 160) WindowManager.AnimationMs = 320; // ancienne valeur par defaut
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
