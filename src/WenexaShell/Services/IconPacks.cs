using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SharpVectors.Converters;
using SharpVectors.Renderers.Wpf;
using WenexaShell.Core;

namespace WenexaShell.Services;

/// <summary>
/// Packs d'icones d'applications (comme les themes d'icones Linux).
/// Un pack = un dossier dans %AppData%\WenexaShell\icons\&lt;Nom&gt; : soit des fichiers a plat
/// (spotify.svg, discord.png...), soit un theme freedesktop (index.theme + 48x48/apps, scalable/apps...).
/// <see cref="Find"/> renvoie l'icone du pack actif pour une appli, ou null (=> icone Windows par defaut).
/// </summary>
public static class IconPacks
{
    // ---------------------------------------------------------------- etat

    private static readonly object IndexGate = new();
    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, ImageSource?> FileCache = new(StringComparer.OrdinalIgnoreCase);
    private static volatile PackIndex? _index;
    private static volatile string? _current;
    private static int _generation;

    /// <summary>Dossier qui contient les packs (un sous-dossier par pack).</summary>
    public static string PackFolder => Path.Combine(Paths.ConfigDir, "icons");

    /// <summary>Declenche quand le pack actif change ou qu'un pack vient d'etre telecharge (thread quelconque).</summary>
    public static event Action? Changed;

    /// <summary>Nom du pack actif (nom de dossier), null = aucun. Changer la valeur vide le cache.</summary>
    public static string? Current
    {
        get => _current;
        set
        {
            string? v = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (string.Equals(v, _current, StringComparison.OrdinalIgnoreCase) && _index?.Pack == v) return;
            _current = v;
            Reset();
            Log.Info("Pack d'icones : " + (v ?? "aucun"));
            try { Changed?.Invoke(); } catch (Exception ex) { Log.Error("IconPacks.Changed", ex); }
        }
    }

    /// <summary>Noms des packs installes (sous-dossiers de <see cref="PackFolder"/>), tries.</summary>
    public static IReadOnlyList<string> Available()
    {
        try
        {
            if (!Directory.Exists(PackFolder)) return [];
            return Directory.GetDirectories(PackFolder)
                .Select(Path.GetFileName)
                .OfType<string>()
                .Where(n => n.Length > 0 && !n.StartsWith('.'))
                .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
        catch (Exception ex) { Log.Error("IconPacks.Available", ex); return []; }
    }

    /// <summary>Ouvre le dossier des packs dans l'explorateur (le cree si besoin).</summary>
    public static void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(PackFolder);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + PackFolder + "\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Error("IconPacks.OpenFolder", ex); }
    }

    /// <summary>
    /// Construit l'index du pack actif et prechauffe le lecteur SVG en arriere-plan
    /// (le tout premier SVG coute ~0,7 s de chargement de SharpVectors, sinon paye au premier Find).
    /// </summary>
    public static Task WarmUpAsync() => Task.Run(() =>
    {
        var p = _current;
        if (p == null) return;
        GetIndex(p);
        try
        {
            const string svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"4\" height=\"4\"><rect width=\"4\" height=\"4\" fill=\"#000\"/></svg>";
            using var reader = new FileSvgReader(new WpfDrawingSettings { IncludeRuntime = false, TextAsGeometry = true });
            reader.Read(new MemoryStream(Encoding.UTF8.GetBytes(svg)))?.Freeze();
        }
        catch (Exception ex) { Log.Error("IconPacks : prechauffage SVG", ex); }
    });

    /// <summary>Vide les caches (a appeler si le contenu du dossier du pack a change).</summary>
    public static void Reset()
    {
        Interlocked.Increment(ref _generation);
        lock (IndexGate) _index = null;
        Cache.Clear();
        FileCache.Clear();
    }

    // ---------------------------------------------------------------- recherche

    /// <summary>
    /// Icone du pack actif pour une appli. Tous les parametres sont optionnels : nom affiche (AppEntry.Name),
    /// nom du processus, AppId du menu Demarrer, chemin de l'exe. Renvoie null si aucun pack ou pas d'icone.
    /// Resultat fige (Freeze), mis en cache, utilisable depuis n'importe quel thread.
    /// </summary>
    public static ImageSource? Find(string? appName, string? processName, string? appId, string? exePath)
    {
        string? pack = _current;
        if (pack == null) return null;
        if (string.IsNullOrWhiteSpace(appName) && string.IsNullOrWhiteSpace(processName)
            && string.IsNullOrWhiteSpace(appId) && string.IsNullOrWhiteSpace(exePath)) return null;

        string key = string.Concat(appName, "|", processName, "|", appId, "|", exePath).ToLowerInvariant();
        if (Cache.TryGetValue(key, out var hit)) return hit;

        int gen = Volatile.Read(ref _generation);
        ImageSource? img = null;
        try
        {
            var idx = GetIndex(pack);
            if (idx != null && idx.ByName.Count > 0)
            {
                var sources = new List<string>(6);
                AddSource(sources, appName);
                AddSource(sources, processName);
                AddAppIdSources(sources, appId);
                if (!string.IsNullOrWhiteSpace(exePath)) AddSource(sources, Path.GetFileNameWithoutExtension(exePath));
                img = TryResolve(idx, sources);

                // dernier recours : la description de l'exe ("Code.exe" -> "Visual Studio Code")
                if (img == null && !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
                {
                    var more = new List<string>(2);
                    try
                    {
                        var vi = FileVersionInfo.GetVersionInfo(exePath);
                        AddSource(more, vi.FileDescription);
                        AddSource(more, vi.ProductName);
                    }
                    catch { }
                    more.RemoveAll(sources.Contains);
                    if (more.Count > 0) img = TryResolve(idx, more);
                }
            }
        }
        catch (Exception ex) { Log.Error("IconPacks.Find", ex); }

        if (Volatile.Read(ref _generation) == gen)
        {
            if (Cache.Count > 2000) Cache.Clear();
            Cache[key] = img;
        }
        return img;
    }

    private static ImageSource? TryResolve(PackIndex idx, List<string> sources)
    {
        // 1) noms directs ("visual-studio-code", "spotify", "code")
        foreach (var s in sources)
            foreach (var c in Variants(s))
                if (idx.ByName.TryGetValue(c, out var p) && Load(p) is { } img) return img;

        // 2) table d'alias Windows -> noms freedesktop
        foreach (var s in sources)
            if (Aliases.TryGetValue(Letters(s), out var names))
                foreach (var n in names)
                    if (idx.ByName.TryGetValue(n, out var p) && Load(p) is { } img) return img;

        // 3) alias par prefixe ("IntelliJ IDEA Community Edition 2024.1" -> intellijidea)
        foreach (var s in sources)
        {
            string l = Letters(s);
            if (l.Length < 6) continue;
            string? best = null;
            foreach (var k in AliasPrefixes)
                if (l.StartsWith(k, StringComparison.Ordinal) && (best == null || k.Length > best.Length)) best = k;
            if (best != null)
                foreach (var n in Aliases[best])
                    if (idx.ByName.TryGetValue(n, out var p) && Load(p) is { } img) return img;
        }

        // 4) fichiers du pack nommes librement ("Visual Studio Code.png", "VisualStudioCode.svg")
        foreach (var s in sources)
        {
            string l = Letters(s);
            if (l.Length >= 3 && idx.ByLetters.TryGetValue(l, out var p) && Load(p) is { } img) return img;
        }
        return null;
    }

    private static readonly HashSet<string> IdStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "app", "application", "main", "default", "launcher", "update", "client", "desktop", "microsoft", "windows", "com", "org", "net", "www",
    };

    private static void AddSource(List<string> list, string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return;
        s = s.Trim();
        if (s.Length < 2 || list.Contains(s)) return;
        list.Add(s);
    }

    /// <summary>
    /// AppId du menu Demarrer : "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "{GUID}\Microsoft VS Code\Code.exe",
    /// "com.squirrel.Discord.Discord", "Chrome", "MSEdge"...
    /// </summary>
    private static void AddAppIdSources(List<string> list, string? appId)
    {
        if (string.IsNullOrWhiteSpace(appId)) return;
        string id = appId.Trim();
        int bang = id.IndexOf('!');
        if (bang >= 0)
        {
            string entry = id[(bang + 1)..], family = id[..bang];
            int us = family.IndexOf('_');
            if (us > 0) family = family[..us];
            if (!IdStopWords.Contains(entry)) AddSource(list, entry);
            AddSource(list, family);
            foreach (var part in family.Split('.'))
                if (part.Length > 2 && !IdStopWords.Contains(part)) AddSource(list, part);
            return;
        }
        if (id.Contains('\\') || id.Contains('/'))
        {
            AddSource(list, Path.GetFileNameWithoutExtension(id));
            return;
        }
        if (id.StartsWith('{')) return;
        AddSource(list, id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? id[..^4] : id);
        if (id.Contains('.'))
        {
            AddSource(list, id.ToLowerInvariant());
            string last = id.Split('.', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
            if (last.Length > 2 && !IdStopWords.Contains(last)) AddSource(list, last);
        }
    }

    // ---------------------------------------------------------------- normalisation

    private static readonly Regex Parens = new(@"\s*[\(\[].*?[\)\]]\s*", RegexOptions.Compiled);
    private static readonly Regex TrailingVersion = new(@"[\s\-_]+v?\d[\d.]*$", RegexOptions.Compiled);
    private static readonly Regex Dashes = new(@"-{2,}", RegexOptions.Compiled);

    /// <summary>Minuscules, espaces/underscores -> '-', sans ".exe".</summary>
    private static string Normalize(string s)
    {
        s = s.Trim().ToLowerInvariant();
        if (s.EndsWith(".exe", StringComparison.Ordinal)) s = s[..^4];
        var sb = new StringBuilder(s.Length);
        foreach (char c in s) sb.Append(c is ' ' or '_' ? '-' : c);
        return Dashes.Replace(sb.ToString(), "-").Trim('-');
    }

    private static IEnumerable<string> Variants(string raw)
    {
        string n = Normalize(raw);
        if (n.Length > 0) yield return n;
        string noAccent = StripAccents(n);
        if (noAccent != n) yield return noAccent;
        string cleaned = Normalize(TrailingVersion.Replace(Parens.Replace(raw, " "), ""));
        if (cleaned.Length > 0 && cleaned != n) { yield return cleaned; string ca = StripAccents(cleaned); if (ca != cleaned) yield return ca; }
        // "Spotify.exe" deja retire ; "Microsoft.WindowsTerminal" -> "microsoft.windowsterminal" deja couvert
    }

    private static string StripAccents(string s)
    {
        string d = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (char c in d) if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>Lettres et chiffres seulement, minuscules, sans accents (cle de la table d'alias).</summary>
    private static string Letters(string s)
    {
        s = StripAccents(s.ToLowerInvariant());
        if (s.EndsWith(".exe", StringComparison.Ordinal)) s = s[..^4];
        var sb = new StringBuilder(s.Length);
        foreach (char c in s) if (char.IsLetterOrDigit(c)) sb.Append(c);
        return sb.ToString();
    }

    // ---------------------------------------------------------------- alias Windows -> freedesktop

    private static readonly (string[] Keys, string[] Names)[] AliasTable =
    [
        (["Spotify", "SpotifyMusic", "SpotifyAB.SpotifyMusic"], ["spotify", "spotify-client", "com.spotify.client"]),
        (["Discord", "DiscordPTB", "DiscordCanary", "com.squirrel.Discord.Discord"], ["discord", "com.discordapp.discord"]),
        (["Visual Studio Code", "Code", "VSCode", "Microsoft VS Code", "Microsoft.VisualStudioCode"], ["visual-studio-code", "code", "vscode", "com.visualstudio.code"]),
        (["Visual Studio Code Insiders", "Code - Insiders", "Code Insiders"], ["code-insiders", "visual-studio-code-insiders", "com.visualstudio.code.insiders", "visual-studio-code"]),
        (["Visual Studio", "devenv", "Visual Studio 2022", "Visual Studio 2026"], ["visual-studio", "visualstudio", "com.visualstudio.code"]),
        (["Brave", "Brave Browser", "brave"], ["brave-browser", "brave", "com.brave.browser"]),
        (["Google Chrome", "Chrome", "chrome"], ["google-chrome", "chrome", "com.google.chrome", "chromium"]),
        (["Chromium"], ["chromium", "chromium-browser", "org.chromium.chromium"]),
        (["Firefox", "Mozilla Firefox"], ["firefox", "org.mozilla.firefox"]),
        (["Firefox Developer Edition"], ["firefox-developer-edition", "firefox"]),
        (["Thunderbird", "Mozilla Thunderbird"], ["thunderbird", "org.mozilla.thunderbird"]),
        (["Microsoft Edge", "Edge", "msedge", "MSEdge"], ["microsoft-edge", "msedge", "com.microsoft.edge", "microsoft-edge-beta"]),
        (["Opera", "Opera Browser", "opera"], ["opera", "opera-browser"]),
        (["Opera GX", "Opera GX Browser"], ["opera-gx", "opera"]),
        (["Vivaldi"], ["vivaldi", "com.vivaldi.vivaldi"]),
        (["Zen Browser", "Zen"], ["zen-browser", "app.zen_browser.zen", "zen"]),
        (["Arc"], ["arc", "arc-browser"]),
        (["Tor Browser"], ["torbrowser", "tor-browser", "torbrowser-launcher"]),
        (["Steam", "steamwebhelper"], ["steam", "com.valvesoftware.steam"]),
        (["Explorateur de fichiers", "File Explorer", "Explorer", "explorer", "Explorateur Windows", "Windows Explorer"],
            ["system-file-manager", "org.gnome.nautilus", "nautilus", "file-manager", "org.kde.dolphin", "dolphin"]),
        (["Terminal", "Windows Terminal", "WindowsTerminal", "wt", "Microsoft.WindowsTerminal", "Terminal Preview"],
            ["utilities-terminal", "terminal", "org.gnome.terminal", "gnome-terminal", "org.gnome.console", "konsole"]),
        (["Invite de commandes", "Command Prompt", "cmd", "conhost"], ["utilities-terminal", "terminal", "org.gnome.terminal"]),
        (["PowerShell", "Windows PowerShell", "pwsh", "PowerShell 7"], ["powershell", "utilities-terminal", "terminal"]),
        (["IntelliJ IDEA", "IntelliJ IDEA Community Edition", "IntelliJ IDEA Ultimate", "idea64", "idea"], ["intellij-idea", "idea", "jetbrains-idea", "intellij-idea-ultimate-edition", "intellij-idea-community-edition", "com.jetbrains.intellij-idea-community"]),
        (["PyCharm", "PyCharm Community Edition", "pycharm64"], ["pycharm", "jetbrains-pycharm", "pycharm-community", "com.jetbrains.pycharm-community"]),
        (["WebStorm", "webstorm64"], ["webstorm", "jetbrains-webstorm"]),
        (["Rider", "JetBrains Rider", "rider64"], ["rider", "jetbrains-rider"]),
        (["CLion", "clion64"], ["clion", "jetbrains-clion"]),
        (["Android Studio", "studio64"], ["android-studio", "androidstudio", "com.google.androidstudio"]),
        (["JetBrains Toolbox", "jetbrains-toolbox"], ["jetbrains-toolbox"]),
        (["Bloc-notes", "Notepad", "notepad"], ["accessories-text-editor", "text-editor", "org.gnome.texteditor", "gedit"]),
        (["Notepad++", "notepad++", "notepadplusplus"], ["notepadqq", "notepad++", "accessories-text-editor", "text-editor"]),
        (["Sublime Text", "sublime_text"], ["sublime-text", "sublime_text", "com.sublimetext.three"]),
        (["Paramètres", "Parametres", "Settings", "SystemSettings", "windows.immersivecontrolpanel"], ["preferences-system", "gnome-settings", "org.gnome.settings", "systemsettings", "preferences-desktop"]),
        (["Panneau de configuration", "Control Panel", "control"], ["preferences-system", "systemsettings", "gnome-control-center"]),
        (["Calculatrice", "Calculator", "CalculatorApp", "calc"], ["accessories-calculator", "org.gnome.calculator", "gnome-calculator", "calculator"]),
        (["OBS", "OBS Studio", "obs64", "obs"], ["com.obsproject.studio", "obs", "obs-studio"]),
        (["VLC", "VLC media player", "vlc"], ["vlc", "org.videolan.vlc"]),
        (["Telegram", "Telegram Desktop", "TelegramDesktop"], ["telegram", "telegram-desktop", "org.telegram.desktop"]),
        (["WhatsApp", "WhatsApp Desktop", "WhatsAppDesktop"], ["whatsapp", "whatsapp-desktop", "whatsapp-for-linux", "com.github.eneshecan.whatsappforlinux"]),
        (["Signal", "Signal Desktop"], ["signal-desktop", "signal", "org.signal.signal"]),
        (["Slack"], ["slack", "com.slack.slack"]),
        (["Zoom", "Zoom Workplace", "Zoom.us"], ["zoom", "us.zoom.zoom", "zoom-client"]),
        (["Skype"], ["skype", "skypeforlinux", "com.skype.client"]),
        (["Teams", "Microsoft Teams", "ms-teams", "MSTeams"], ["teams", "teams-for-linux", "microsoft-teams", "com.microsoft.teams"]),
        (["Outlook", "Microsoft Outlook", "olk", "Outlook (new)"], ["ms-outlook", "outlook", "prospect-mail", "evolution", "mail-client"]),
        (["Courrier", "Mail", "Windows Mail"], ["mail-client", "internet-mail", "evolution", "thunderbird"]),
        (["Word", "Microsoft Word", "winword"], ["ms-word", "libreoffice-writer", "wps-office-wpsmain"]),
        (["Excel", "Microsoft Excel"], ["ms-excel", "libreoffice-calc", "wps-office-etmain"]),
        (["PowerPoint", "Microsoft PowerPoint", "powerpnt"], ["ms-powerpoint", "libreoffice-impress", "wps-office-wppmain"]),
        (["OneNote", "Microsoft OneNote"], ["ms-onenote", "onenote", "p3x-onenote"]),
        (["OneDrive", "Microsoft OneDrive"], ["onedrive", "ms-onedrive", "folder-onedrive"]),
        (["Microsoft 365", "Office", "Microsoft 365 Copilot", "Microsoft Office"], ["ms-office", "libreoffice-main", "wps-office"]),
        (["LibreOffice", "soffice"], ["libreoffice-startcenter", "libreoffice-main", "libreoffice"]),
        (["Epic Games", "Epic Games Launcher", "EpicGamesLauncher"], ["epic-games-launcher", "com.heroicgameslauncher.hgl", "heroic", "legendary"]),
        (["Garry's Mod", "Garrys Mod", "gmod", "hl2"], ["gmod", "steam_icon_4000", "garrysmod"]),
        (["GOG Galaxy", "GalaxyClient"], ["gog-galaxy", "gog", "minigalaxy"]),
        (["EA", "EA app", "EADesktop", "Origin"], ["origin", "ea-app", "ea"]),
        (["Ubisoft Connect", "UbisoftConnect", "upc"], ["uplay", "ubisoft-connect"]),
        (["Battle.net", "Battlenet", "Battle.net Launcher"], ["battlenet", "battle.net"]),
        (["Riot Client", "RiotClientServices", "League of Legends"], ["leagueoflegends", "league-of-legends", "riot-games"]),
        (["Minecraft", "Minecraft Launcher", "MinecraftLauncher"], ["minecraft", "minecraft-launcher", "com.mojang.minecraft"]),
        (["Prism Launcher", "prismlauncher"], ["org.prismlauncher.prismlauncher", "prismlauncher", "minecraft"]),
        (["Xbox", "Xbox App", "GamingApp"], ["xbox", "com.xbox.app", "steam"]),
        (["GIMP", "gimp-2.10", "gimp"], ["gimp", "org.gimp.gimp"]),
        (["Inkscape"], ["inkscape", "org.inkscape.inkscape"]),
        (["Krita"], ["krita", "org.kde.krita"]),
        (["Blender"], ["blender", "org.blender.blender"]),
        (["Audacity"], ["audacity", "org.audacityteam.audacity"]),
        (["Photoshop", "Adobe Photoshop"], ["photoshop", "adobe-photoshop", "gimp"]),
        (["Premiere Pro", "Adobe Premiere Pro"], ["adobe-premiere", "premiere", "kdenlive"]),
        (["DaVinci Resolve", "Resolve"], ["davinci-resolve", "resolve", "com.blackmagicdesign.resolve"]),
        (["Paint", "mspaint"], ["mspaint", "kolourpaint", "org.kde.kolourpaint", "applications-graphics"]),
        (["Paint.NET", "paintdotnet", "Paint dot net"], ["paint.net", "pinta", "com.github.pinta_project.pinta"]),
        (["Photos", "Microsoft Photos", "Photos Microsoft"], ["org.gnome.eog", "eog", "image-viewer", "shotwell", "multimedia-photo-viewer"]),
        (["Lecteur multimédia", "Media Player", "Windows Media Player", "Films et TV", "Movies & TV"], ["multimedia-video-player", "org.gnome.totem", "totem", "vlc"]),
        (["Groove Musique", "Musique", "Music"], ["multimedia-audio-player", "rhythmbox", "org.gnome.music"]),
        (["Git Bash", "git-bash", "Git GUI", "Git"], ["git", "git-gui", "utilities-terminal"]),
        (["GitHub Desktop", "GitHubDesktop"], ["github-desktop", "io.github.shiftey.desktop", "github"]),
        (["GitKraken"], ["gitkraken", "com.axosoft.gitkraken"]),
        (["Docker Desktop", "Docker"], ["docker-desktop", "docker"]),
        (["Postman"], ["postman", "com.getpostman.postman"]),
        (["FileZilla"], ["filezilla", "org.filezillaproject.filezilla"]),
        (["PuTTY", "putty"], ["putty"]),
        (["WinSCP"], ["winscp", "filezilla"]),
        (["7-Zip", "7zFM", "7zip"], ["7zip", "p7zip", "org.gnome.fileroller", "file-roller", "ark"]),
        (["WinRAR"], ["winrar", "rar", "org.gnome.fileroller", "file-roller"]),
        (["qBittorrent"], ["qbittorrent", "org.qbittorrent.qbittorrent"]),
        (["Bitwarden"], ["bitwarden", "com.bitwarden.desktop"]),
        (["KeePassXC", "KeePass"], ["keepassxc", "org.keepassxc.keepassxc", "keepass"]),
        (["1Password"], ["1password"]),
        (["Obsidian"], ["obsidian", "md.obsidian.obsidian"]),
        (["Notion"], ["notion-app", "notion", "notion-app-enhanced"]),
        (["Evernote"], ["evernote"]),
        (["Joplin"], ["joplin", "net.cozic.joplin_desktop"]),
        (["Cursor"], ["cursor", "co.anysphere.cursor"]),
        (["Windsurf"], ["windsurf"]),
        (["Claude"], ["claude", "claude-desktop"]),
        (["ChatGPT"], ["chatgpt"]),
        (["Unity Hub", "Unity"], ["unityhub", "unity-hub", "unity-editor-icon", "unity"]),
        (["Unreal Engine", "UnrealEditor", "Epic Games Unreal"], ["ue4editor", "unreal-engine", "unrealengine"]),
        (["Godot", "Godot Engine"], ["godot", "org.godotengine.godot"]),
        (["Twitch"], ["twitch", "gnome-twitch"]),
        (["Deezer"], ["deezer", "dev.aunetx.deezer"]),
        (["Apple Music", "iTunes"], ["itunes", "apple-music", "multimedia-audio-player"]),
        (["Tidal"], ["tidal", "tidal-hifi"]),
        (["Netflix"], ["netflix"]),
        (["Prime Video", "Amazon Prime Video"], ["amazon-prime-video", "prime-video"]),
        (["Disney+", "Disney Plus"], ["disney-plus", "disneyplus"]),
        (["YouTube"], ["youtube", "youtube-music"]),
        (["Plex", "Plex HTPC"], ["plex", "plexhometheater", "plex-desktop"]),
        (["Jellyfin", "Jellyfin Media Player"], ["jellyfin", "com.github.iwalton3.jellyfin-media-player", "jellyfin-media-player"]),
        (["Kodi"], ["kodi", "tv.kodi.kodi"]),
        (["mpv"], ["mpv", "io.mpv.mpv"]),
        (["MPC-HC", "mpc-hc64", "MPC-BE"], ["mpc-qt", "multimedia-video-player"]),
        (["foobar2000"], ["foobar2000", "multimedia-audio-player"]),
        (["Gestionnaire des tâches", "Task Manager", "Taskmgr"], ["utilities-system-monitor", "gnome-system-monitor", "org.gnome.systemmonitor", "ksysguard"]),
        (["Moniteur de ressources", "Resource Monitor", "resmon"], ["utilities-system-monitor", "gnome-system-monitor"]),
        (["Microsoft Store", "Store", "WinStore.App"], ["system-software-install", "org.gnome.software", "gnome-software", "plasmadiscover"]),
        (["Horloge", "Clock", "Alarmes et horloge", "Alarms & Clock"], ["org.gnome.clocks", "gnome-clocks", "clock", "alarm-clock"]),
        (["Calendrier", "Calendar"], ["org.gnome.calendar", "gnome-calendar", "office-calendar", "calendar"]),
        (["Météo", "Meteo", "Weather", "MSN Météo"], ["org.gnome.weather", "gnome-weather", "weather"]),
        (["Cartes", "Maps"], ["org.gnome.maps", "gnome-maps", "maps"]),
        (["Caméra", "Camera", "WindowsCamera"], ["org.gnome.snapshot", "cheese", "camera-app", "accessories-camera"]),
        (["Outil Capture d'écran", "Snipping Tool", "SnippingTool", "ScreenSketch", "Capture d'écran"], ["org.gnome.screenshot", "gnome-screenshot", "flameshot", "applets-screenshooter", "accessories-screenshot"]),
        (["Enregistreur vocal", "Voice Recorder", "Sound Recorder", "Magnétophone"], ["org.gnome.soundrecorder", "gnome-sound-recorder", "audio-recorder"]),
        (["Copilot", "Microsoft Copilot"], ["copilot", "github-copilot", "ms-copilot"]),
        (["Conseils", "Tips", "Aide", "Get Help", "Obtenir de l'aide"], ["help-browser", "org.gnome.yelp", "yelp"]),
        (["Editeur du Registre", "Éditeur du Registre", "Registry Editor", "regedit"], ["dconf-editor", "ca.desrt.dconf-editor", "preferences-system"]),
        (["Gestion de l'ordinateur", "Computer Management", "Gestionnaire de périphériques", "Device Manager", "devmgmt"], ["preferences-system", "hardinfo", "systemsettings"]),
        (["Corbeille", "Recycle Bin"], ["user-trash", "user-trash-full"]),
        (["Wenexa Shell", "WenexaShell"], ["wenexashell", "preferences-desktop-theme"]),
        (["Wallpaper Engine", "wallpaper32", "wallpaper64"], ["wallpaper-engine", "preferences-desktop-wallpaper"]),
        (["Rainmeter"], ["rainmeter", "conky"]),
        (["NVIDIA App", "NVIDIA Control Panel", "GeForce Experience"], ["nvidia", "nvidia-settings"]),
        (["AMD Software", "Radeon Software", "RadeonSoftware"], ["amd", "radeon", "corectrl"]),
        (["Logitech G HUB", "lghub"], ["logitech-g-hub", "piper", "solaar"]),
        (["Razer Synapse"], ["razer", "polychromatic", "razergenie"]),
        (["VirtualBox", "Oracle VM VirtualBox", "VirtualBoxVM"], ["virtualbox", "org.virtualbox.virtualbox"]),
        (["VMware Workstation", "vmware"], ["vmware-workstation", "vmware"]),
        (["Remote Desktop", "Bureau à distance", "Connexion Bureau à distance", "mstsc"], ["preferences-desktop-remote-desktop", "org.remmina.remmina", "remmina"]),
        (["AnyDesk"], ["anydesk"]),
        (["TeamViewer"], ["teamviewer", "com.teamviewer.teamviewer"]),
        (["Lunar Client"], ["lunarclient", "lunar-client"]),
        (["CurseForge"], ["curseforge"]),
        (["Modrinth App"], ["modrinth-app", "com.modrinth.theseus"]),
        (["Heroic Games Launcher", "Heroic"], ["com.heroicgameslauncher.hgl", "heroic"]),
        (["Playnite"], ["playnite", "lutris"]),
        (["Rockstar Games Launcher"], ["rockstar-games-launcher", "rockstar"]),
        (["Roblox", "Roblox Player", "RobloxPlayerBeta"], ["roblox", "org.vinegarhq.sober", "grapejuice"]),
        (["Hammer", "Hammer++", "hammerplusplus"], ["hammer", "applications-development"]),
        (["s&box", "sbox", "sbox-dev"], ["sbox", "steam"]),
        (["Python", "IDLE"], ["python", "python3", "idle", "org.python.idle"]),
        (["Node.js", "node"], ["nodejs", "node"]),
        (["Java", "javaw"], ["java", "openjdk", "sun-java"]),
        (["Adobe Acrobat", "Acrobat Reader", "AcroRd32", "Acrobat"], ["acroread", "adobe-reader", "org.gnome.evince", "evince"]),
        (["SumatraPDF"], ["sumatrapdf", "org.gnome.evince", "evince"]),
        (["Zotero"], ["zotero", "org.zotero.zotero"]),
        (["Figma"], ["figma", "figma-linux", "io.github.figma_linux.figma_linux"]),
        (["Canva"], ["canva"]),
        (["Messenger", "Facebook Messenger"], ["messengerfordesktop", "caprine", "messenger"]),
        (["Element"], ["element-desktop", "im.riot.riot", "element"]),
        (["TeamSpeak", "TeamSpeak 3", "ts3client_win64"], ["teamspeak", "teamspeak3", "com.teamspeak.teamspeak"]),
        (["Mumble"], ["mumble", "info.mumble.mumble"]),
        (["Vesktop", "Vencord"], ["vesktop", "dev.vencord.vesktop", "discord"]),
    ];

    private static readonly Dictionary<string, string[]> Aliases = BuildAliases();
    private static readonly string[] AliasPrefixes = Aliases.Keys.Where(k => k.Length >= 6).ToArray();

    private static Dictionary<string, string[]> BuildAliases()
    {
        var d = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var (keys, names) in AliasTable)
            foreach (var k in keys)
            {
                string l = Letters(k);
                if (l.Length == 0) continue;
                d[l] = d.TryGetValue(l, out var old) ? old.Concat(names).Distinct().ToArray() : names;
            }
        return d;
    }

    // ---------------------------------------------------------------- index d'un pack

    private sealed class PackIndex
    {
        public required string Pack { get; init; }
        public Dictionary<string, string> ByName { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> ByLetters { get; } = new(StringComparer.Ordinal);
    }

    private static readonly Regex SizeDir = new(@"^(\d{1,4})(?:x(\d{1,4}))?(?:@(\d)x)?$", RegexOptions.Compiled);
    private static readonly string[] Exts = [".svg", ".png", ".ico"];

    private static PackIndex? GetIndex(string pack)
    {
        var idx = _index;
        if (idx != null && idx.Pack == pack) return idx;
        lock (IndexGate)
        {
            idx = _index;
            if (idx != null && idx.Pack == pack) return idx;
            idx = BuildIndex(pack);
            if (_current == pack) _index = idx;
            return idx;
        }
    }

    private static PackIndex BuildIndex(string pack)
    {
        var sw = Stopwatch.StartNew();
        var idx = new PackIndex { Pack = pack };
        string root = Path.Combine(PackFolder, pack);
        if (!Directory.Exists(root)) { Log.Info($"Pack d'icones introuvable : {root}"); return idx; }

        var files = new List<(string Path, string[] Dirs)>();
        bool hasApps = false;
        try
        {
            var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 6 };
            foreach (var f in Directory.EnumerateFiles(root, "*", opts))
            {
                string ext = Path.GetExtension(f).ToLowerInvariant();
                if (Array.IndexOf(Exts, ext) < 0) continue;
                string relDir = Path.GetRelativePath(root, Path.GetDirectoryName(f) ?? root);
                string[] dirs = relDir == "." ? [] : relDir.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!hasApps && dirs.Any(IsAppsDir)) hasApps = true;
                files.Add((f, dirs));
                if (files.Count > 300_000) break;
            }
        }
        catch (Exception ex) { Log.Error("IconPacks : lecture du pack " + pack, ex); }

        // theme freedesktop : seulement les icones d'applications (pas les mimetypes, actions...)
        var best = new Dictionary<string, (string Path, int Score)>(StringComparer.Ordinal);
        foreach (var (path, dirs) in files)
        {
            if (hasApps && !dirs.Any(IsAppsDir)) continue;
            string name = Normalize(Path.GetFileNameWithoutExtension(path));
            if (name.Length == 0) continue;
            int score = Score(path, dirs);
            if (!best.TryGetValue(name, out var cur) || score > cur.Score) best[name] = (path, score);
        }
        foreach (var (name, v) in best)
        {
            idx.ByName[name] = v.Path;
            string l = Letters(name);
            if (l.Length > 0 && (!idx.ByLetters.TryGetValue(l, out var other) || best[Normalize(Path.GetFileNameWithoutExtension(other))].Score < v.Score))
                idx.ByLetters[l] = v.Path;
        }
        Log.Info($"Pack d'icones {pack} : {idx.ByName.Count} icones indexees en {sw.ElapsedMilliseconds} ms");
        return idx;
    }

    private static bool IsAppsDir(string d) => d.Equals("apps", StringComparison.OrdinalIgnoreCase) || d.Equals("applications", StringComparison.OrdinalIgnoreCase);

    /// <summary>SVG (scalable d'abord) &gt; ICO &gt; PNG le plus grand.</summary>
    private static int Score(string path, string[] dirs)
    {
        int dirSize = 0;
        foreach (var d in dirs)
        {
            if (d.Equals("scalable", StringComparison.OrdinalIgnoreCase)) { dirSize = Math.Max(dirSize, 1000); continue; }
            var m = SizeDir.Match(d);
            if (m.Success)
            {
                int n = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                int scale = m.Groups[3].Success ? int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) : 1;
                dirSize = Math.Max(dirSize, n * scale);
            }
        }
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".svg") return 100_000 + (dirSize > 0 ? dirSize : 500);
        if (ext == ".ico") return 50_000;
        return dirSize > 0 ? dirSize : PngWidth(path);
    }

    private static int PngWidth(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 32);
            Span<byte> h = stackalloc byte[24];
            if (fs.Read(h) < 24 || h[0] != 0x89 || h[1] != (byte)'P') return 1;
            return (h[16] << 24) | (h[17] << 16) | (h[18] << 8) | h[19];
        }
        catch { return 1; }
    }

    // ---------------------------------------------------------------- chargement des images

    private static ImageSource? Load(string path)
    {
        if (FileCache.TryGetValue(path, out var img)) return img;
        img = null;
        try
        {
            string real = FollowTextLinks(path);
            img = Path.GetExtension(real).ToLowerInvariant() switch
            {
                ".svg" => LoadSvg(real),
                ".png" => LoadPng(real),
                ".ico" => LoadIco(real),
                _ => null,
            };
        }
        catch (Exception ex) { Log.Error("IconPacks : icone illisible " + path, ex); }
        if (FileCache.Count > 1500) FileCache.Clear();
        FileCache[path] = img;
        return img;
    }

    /// <summary>Liens symboliques Linux copies sur Windows : un petit fichier texte qui contient "../apps/autre.svg".</summary>
    private static string FollowTextLinks(string path)
    {
        for (int hop = 0; hop < 8; hop++)
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length == 0 || fi.Length > 512) return path;
            byte[] b = File.ReadAllBytes(path);
            if (b[0] is (byte)'<' or 0x89 or 0xEF || (b.Length > 3 && b[0] == 0 && b[1] == 0 && b[2] == 1)) return path;
            string target = Encoding.UTF8.GetString(b).Trim();
            if (target.Length == 0 || target.Contains('\n') || target.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return path;
            string next = Path.GetFullPath(Path.Combine(fi.DirectoryName ?? "", target.Replace('/', Path.DirectorySeparatorChar)));
            if (!File.Exists(next)) return path;
            path = next;
        }
        return path;
    }

    private static ImageSource? LoadSvg(string path)
    {
        var settings = new WpfDrawingSettings { IncludeRuntime = false, TextAsGeometry = true, OptimizePath = true };
        using var reader = new FileSvgReader(settings);
        DrawingGroup? dg = reader.Read(path);
        if (dg == null || dg.Bounds.IsEmpty) return null;
        if (dg.CanFreeze) dg.Freeze();
        var di = new DrawingImage(dg);
        di.Freeze();
        return di;
    }

    private static ImageSource? LoadPng(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        if (bytes.Length > 24 && bytes[0] == 0x89 && ((bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19]) > 128)
            bi.DecodePixelWidth = 128; // assez pour la barre et le lanceur, evite de garder du 512 px en memoire
        bi.StreamSource = new MemoryStream(bytes);
        bi.EndInit();
        bi.Freeze();
        return bi;
    }

    private static ImageSource? LoadIco(string path)
    {
        using var ms = new MemoryStream(File.ReadAllBytes(path));
        var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        BitmapFrame? frame = dec.Frames.OrderByDescending(f => f.PixelWidth).ThenByDescending(f => f.Format.BitsPerPixel).FirstOrDefault();
        if (frame == null) return null;
        if (frame.CanFreeze) frame.Freeze();
        return frame;
    }

    // ---------------------------------------------------------------- telechargement de Papirus

    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("WenexaShell/1.0");
        return h;
    }

    private const string PapirusRepo = "PapirusDevelopmentTeam/papirus-icon-theme";

    // Dans le depot, Papirus-Dark/64x64 est un lien vers ../Papirus/64x64 : on prend le premier vrai dossier trouve.
    private static readonly string[] PapirusSources =
    [
        "Papirus-Dark/64x64/apps/", "Papirus/64x64/apps/", "Papirus-Dark/48x48/apps/", "Papirus/48x48/apps/",
    ];

    /// <summary>
    /// Telecharge le theme Papirus depuis GitHub et installe ses icones d'applications (SVG 64 px)
    /// dans icons\Papirus. Renvoie null si tout va bien, sinon un message d'erreur en francais.
    /// </summary>
    public static Task<string?> DownloadPapirusAsync(IProgress<string>? progress, CancellationToken ct = default)
        => Task.Run(() => DownloadPapirusCoreAsync(progress, ct), ct);

    private static async Task<string?> DownloadPapirusCoreAsync(IProgress<string>? progress, CancellationToken ct)
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "WenexaShell-papirus-" + Guid.NewGuid().ToString("N")[..8]);
        string zipPath = Path.Combine(tempRoot, "papirus.zip");
        string staging = Path.Combine(PackFolder, ".papirus-" + Guid.NewGuid().ToString("N")[..8]);
        string dest = Path.Combine(PackFolder, "Papirus");
        try
        {
            Directory.CreateDirectory(tempRoot);
            Directory.CreateDirectory(PackFolder);

            // 1) adresse de l'archive (derniere version publiee, sinon la branche master)
            progress?.Report("Recherche de la dernière version de Papirus…");
            string url = $"https://github.com/{PapirusRepo}/archive/refs/heads/master.zip";
            string version = "master";
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{PapirusRepo}/releases/latest");
                req.Headers.Accept.ParseAdd("application/vnd.github+json");
                using var resp = await Http.SendAsync(req, ct);
                if (resp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                    if (doc.RootElement.TryGetProperty("zipball_url", out var z) && z.GetString() is { Length: > 0 } zu) url = zu;
                    if (doc.RootElement.TryGetProperty("tag_name", out var t) && t.GetString() is { Length: > 0 } tag) version = tag;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { Log.Error("Papirus : API GitHub", ex); }

            // 2) telechargement
            progress?.Report($"Téléchargement de Papirus {version}…");
            try
            {
                using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!resp.IsSuccessStatusCode) return $"Téléchargement impossible (GitHub a répondu {(int)resp.StatusCode}).";
                long? total = resp.Content.Headers.ContentLength;
                await using var src = await resp.Content.ReadAsStreamAsync(ct);
                await using var dst = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true);
                var buf = new byte[1 << 16];
                long done = 0, lastReport = 0;
                int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    done += n;
                    if (done - lastReport >= 2 << 20)
                    {
                        lastReport = done;
                        progress?.Report(total is > 0
                            ? $"Téléchargement… {done >> 20} / {total.Value >> 20} Mo"
                            : $"Téléchargement… {done >> 20} Mo");
                    }
                }
            }
            catch (HttpRequestException ex) { Log.Error("Papirus : telechargement", ex); return "Pas de connexion à GitHub : " + ex.Message; }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return "Le téléchargement a pris trop de temps (délai dépassé)."; }

            // 3) extraction du seul dossier d'icones d'applications, dans un dossier temporaire
            progress?.Report("Extraction des icônes d'applications…");
            int count;
            try { count = ExtractPapirusApps(zipPath, staging, progress, ct); }
            catch (InvalidDataException ex) { Log.Error("Papirus : archive", ex); return "L'archive téléchargée est abîmée, réessaie."; }
            if (count < 0) return "Archive Papirus inattendue : dossier des icônes d'applications introuvable.";
            if (count == 0) return "Aucune icône trouvée dans l'archive Papirus.";

            // 4) remplacement de l'ancien pack
            progress?.Report("Installation…");
            string? old = null;
            if (Directory.Exists(dest))
            {
                old = Path.Combine(PackFolder, ".papirus-old-" + Guid.NewGuid().ToString("N")[..8]);
                Directory.Move(dest, old);
            }
            Directory.Move(staging, dest);
            if (old != null) TryDelete(old);

            if (string.Equals(_current, "Papirus", StringComparison.OrdinalIgnoreCase)) Reset();
            Log.Info($"Papirus {version} installe : {count} icones dans {dest}");
            progress?.Report($"Papirus installé : {count} icônes.");
            try { Changed?.Invoke(); } catch (Exception ex) { Log.Error("IconPacks.Changed", ex); }
            return null;
        }
        catch (OperationCanceledException) { return "Téléchargement annulé."; }
        catch (UnauthorizedAccessException ex) { Log.Error("Papirus", ex); return "Accès refusé au dossier des icônes : " + ex.Message; }
        catch (IOException ex) { Log.Error("Papirus", ex); return "Erreur disque pendant l'installation : " + ex.Message; }
        catch (Exception ex) { Log.Error("Papirus", ex); return "Installation de Papirus impossible : " + ex.Message; }
        finally
        {
            TryDelete(tempRoot);
            TryDelete(staging);
        }
    }

    /// <summary>Extrait les icones d'applis (liens symboliques resolus) a plat dans <paramref name="outDir"/>. -1 = dossier introuvable.</summary>
    private static int ExtractPapirusApps(string zipPath, string outDir, IProgress<string>? progress, CancellationToken ct)
    {
        using var zip = ZipFile.OpenRead(zipPath);

        // chemins sans le dossier racine de l'archive ("PapirusDevelopmentTeam-papirus-icon-theme-xxxx/")
        var map = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        foreach (var e in zip.Entries)
        {
            string full = e.FullName.Replace('\\', '/');
            int slash = full.IndexOf('/');
            if (slash < 0 || slash == full.Length - 1) continue;
            map[full[(slash + 1)..]] = e;
        }

        string? srcDir = null;
        foreach (var cand in PapirusSources)
        {
            int real = map.Keys.Count(k => k.StartsWith(cand, StringComparison.Ordinal) && k.Length > cand.Length);
            if (real >= 50) { srcDir = cand; break; }
        }
        if (srcDir == null) return -1;

        Directory.CreateDirectory(outDir);
        int count = 0;
        var invalid = Path.GetInvalidFileNameChars();
        foreach (var (rel, entry) in map)
        {
            ct.ThrowIfCancellationRequested();
            if (!rel.StartsWith(srcDir, StringComparison.Ordinal)) continue;
            string name = rel[srcDir.Length..];
            if (name.Length == 0 || name.Contains('/') || name.IndexOfAny(invalid) >= 0 || name.StartsWith('.')) continue;
            string ext = Path.GetExtension(name).ToLowerInvariant();
            if (ext is not (".svg" or ".png")) continue;

            var target = ResolveZipLink(map, rel, entry);
            if (target == null || target.Length == 0 || target.Length > 4 << 20) continue;

            string outPath = Path.Combine(outDir, name);
            using (var s = target.Open())
            using (var f = File.Create(outPath))
                s.CopyTo(f);
            count++;
            if (count % 1000 == 0) progress?.Report($"Extraction… {count} icônes");
        }

        // licence GPL de Papirus, a garder avec les icones
        if (map.TryGetValue("LICENSE", out var lic) && !IsZipSymlink(lic))
            try { lic.ExtractToFile(Path.Combine(outDir, "LICENSE.txt"), true); } catch { }
        return count;
    }

    private static bool IsZipSymlink(ZipArchiveEntry e) => ((e.ExternalAttributes >> 16) & 0xF000) == 0xA000;

    /// <summary>Suit les liens symboliques stockes dans l'archive (le contenu d'un lien = chemin relatif de la cible).</summary>
    private static ZipArchiveEntry? ResolveZipLink(Dictionary<string, ZipArchiveEntry> map, string rel, ZipArchiveEntry entry)
    {
        for (int hop = 0; hop < 12; hop++)
        {
            if (!IsZipSymlink(entry)) return entry;
            if (entry.Length > 1024) return null;
            string link;
            using (var s = entry.Open())
            using (var r = new StreamReader(s, Encoding.UTF8))
                link = r.ReadToEnd().Trim();
            if (link.Length == 0) return null;
            string? next = CombineZipPath(rel, link);
            if (next == null || !map.TryGetValue(next, out var e2)) return null;
            rel = next;
            entry = e2;
        }
        return null;
    }

    private static string? CombineZipPath(string from, string link)
    {
        if (link.StartsWith('/')) return null;
        var parts = from.Split('/').ToList();
        parts.RemoveAt(parts.Count - 1); // dossier du lien
        foreach (var p in link.Split('/'))
        {
            if (p.Length == 0 || p == ".") continue;
            if (p == "..") { if (parts.Count == 0) return null; parts.RemoveAt(parts.Count - 1); }
            else parts.Add(p);
        }
        return string.Join('/', parts);
    }

    private static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); else if (File.Exists(dir)) File.Delete(dir); }
        catch (Exception ex) { Log.Error("IconPacks : nettoyage " + dir, ex); }
    }
}
