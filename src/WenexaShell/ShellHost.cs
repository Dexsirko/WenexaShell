using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using WenexaShell.Core;
using WenexaShell.Services;
using WenexaShell.Ui;
using WenexaShell.Wm;

namespace WenexaShell;

/// <summary>Assemble tous les morceaux du shell et execute les commandes (raccourcis, barre, ligne de commande).</summary>
public sealed class ShellHost : IDisposable
{
    public static string PipeName => "WenexaShell-" + Environment.UserName;

    public WindowManager? Wm { get; private set; }
    public AudioService? Audio { get; private set; }
    public MediaService Media { get; } = new();
    public WeatherService Weather { get; } = new();
    public AppIndex Apps { get; } = new();

    private readonly List<MonitorState> _monitors = new();
    private readonly Dictionary<string, (BorderWindow? Border, BarWindow? Bar)> _chrome = new();
    private LauncherWindow? _launcher;
    private DashboardWindow? _dashboard;
    private SessionWindow? _session;
    private OsdWindow? _osd;
    private SettingsWindow? _settings;
    private AudioPopup? _audioPopup;
    private List<(string Process, string? Exe)>? _running;
    private DateTime _runningAt;
    private KeyboardHook? _keys;
    private System.Windows.Forms.NotifyIcon? _tray;
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(1) };
    private FileSystemWatcher? _watcher;
    private readonly DispatcherTimer _reloadDebounce = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly DispatcherTimer _displayDebounce = new() { Interval = TimeSpan.FromMilliseconds(800) };
    private readonly CancellationTokenSource _cts = new();
    private int _lastMinute = -1;
    private bool _disposed;
    private readonly Dictionary<string, Native.RECT> _workBefore = new();

    public void Start()
    {
        var cfg = App.Config;
        Apps.LoadCache();
        _ = Apps.RefreshAsync();
        try { Audio = new AudioService(); Audio.VolumeChanged += OnVolume; } catch (Exception ex) { Log.Error("Audio", ex); }
        _ = Media.StartAsync();

        BuildMonitors();
        Taskbar.Apply(cfg.Taskbar);

        _launcher = new LauncherWindow(this);
        _dashboard = new DashboardWindow(this);
        _session = new SessionWindow(this);
        if (cfg.Osd) _osd = new OsdWindow();

        BuildChrome();

        if (cfg.WindowManager.Enabled)
        {
            Wm = new WindowManager(cfg, _monitors.ToList());
            Wm.Changed += () => { foreach (var c in _chrome.Values) c.Bar?.UpdateWorkspaces(); };
            Wm.FullscreenChanged += _ => CheckFullscreen();
            Wm.SetPalette(Theme.Current);
            Wm.Start();
        }
        Theme.Changed += p => Wm?.SetPalette(p);
        ThemeSync.Start();
        WallpaperEngine.ConfigChanged(); // memorise l'etat de depart

        _keys = new KeyboardHook(cmd => Application.Current.Dispatcher.BeginInvoke(() => Command(cmd)));
        _keys.SetBinds(cfg.EffectiveKeybinds, cfg.Launcher.WinKeyOpens ? "launcher.toggle" : null);
        _keys.MouseBinds = cfg.WindowManager.MouseBinds && cfg.WindowManager.Enabled;
        _keys.Mouse = OnMouse;
        _keys.Start();

        _poll.Tick += (_, _) => Poll();
        _poll.Start();
        _reloadDebounce.Tick += (_, _) => { _reloadDebounce.Stop(); ReloadConfig(); };
        _displayDebounce.Tick += (_, _) => { _displayDebounce.Stop(); OnDisplaysChanged(); };
        SystemEvents.DisplaySettingsChanged += (_, _) => Application.Current.Dispatcher.BeginInvoke(() => { _displayDebounce.Stop(); _displayDebounce.Start(); });
        SystemEvents.SessionEnding += (_, _) => Dispose();

        WatchConfig();
        StartTray();
        _ = ListenPipeAsync(_cts.Token);
        Log.Info("WenexaShell demarre");
        if (cfg.LoadError != null) Notify("Configuration illisible", "shell.json contient une erreur, valeurs par défaut utilisées : " + cfg.LoadError);
    }

    // ------------------------------------------------------------------ ecrans

    private void BuildMonitors()
    {
        _monitors.Clear();
        bool keep = App.Config.Taskbar.Equals("keep", StringComparison.OrdinalIgnoreCase);
        foreach (var (handle, bounds, work, device) in Native.Monitors())
        {
            if (!_workBefore.ContainsKey(device)) _workBefore[device] = work;
            var mon = new MonitorState { Handle = handle, Bounds = keep ? _workBefore[device] : bounds, Device = device, Scale = Native.MonitorScale(handle) };
            mon.TileArea = ShellLayout.Compute(App.Config, mon.Bounds, mon.Scale).Content;
            _monitors.Add(mon);
        }
    }

    private void BuildChrome()
    {
        var cfg = App.Config;
        foreach (var (b, bar) in _chrome.Values) { b?.Close(); bar?.Close(); }
        _chrome.Clear();
        foreach (var mon in _monitors)
        {
            BorderWindow? border = null;
            BarWindow? bar = null;
            if (cfg.Border.Enabled && cfg.Border.Thickness > 0)
            {
                border = new BorderWindow();
                border.Layout(cfg, mon);
                border.Show();
            }
            if (cfg.Bar.Enabled)
            {
                bar = new BarWindow(this, mon);
                bar.Layout(mon);
                bar.Show();
            }
            _chrome[mon.Device] = (border, bar);
        }
    }

    private void OnDisplaysChanged()
    {
        _workBefore.Clear();
        BuildMonitors();
        BuildChrome();
        Wm?.SetMonitors(_monitors.ToList());
    }

    private MonitorState CurrentMonitor() => Wm?.CurrentMonitor() ?? CursorMonitor();

    private MonitorState CursorMonitor()
    {
        Native.GetCursorPos(out var p);
        var hm = Native.MonitorFromPoint(p, Native.MONITOR_DEFAULTTONEAREST);
        return _monitors.FirstOrDefault(m => m.Handle == hm) ?? _monitors[0];
    }

    // ------------------------------------------------------------------ tache de fond

    private void Poll()
    {
        int minute = DateTime.Now.Minute;
        foreach (var (_, bar) in _chrome.Values)
        {
            if (minute != _lastMinute) bar?.UpdateClock();
            bar?.UpdateStatus();
        }
        _lastMinute = minute;
        Taskbar.Maintain();
        CheckFullscreen();
        // Wallpaper Engine : un nouveau fond animé change les couleurs (thème dynamique)
        if (App.Config.Integrations.WallpaperEngine && WallpaperEngine.ConfigChanged()
            && App.Config.Appearance.Scheme.Equals("dynamic", StringComparison.OrdinalIgnoreCase))
            Application.Current.Dispatcher.BeginInvoke(() => Theme.Apply(App.Config), DispatcherPriority.Background);
    }

    /// <summary>Gestes Win + souris (appeles depuis le crochet, ramenes sur le fil de l'interface).</summary>
    private void OnMouse(string kind, int x, int y)
    {
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            if (Wm == null || _keys == null) return;
            switch (kind)
            {
                case "move": Wm.MouseBegin(x, y, resize: false); break;
                case "resize": Wm.MouseBegin(x, y, resize: true); break;
                case "drag":
                    var (lx, ly) = _keys.LastPoint;
                    _keys.DragHandled();
                    Wm.MouseDrag(lx, ly);
                    break;
                case "end": Wm.MouseEnd(x, y); break;
                case "wheelup": Wm.Cycle(-1); break;
                case "wheeldown": Wm.Cycle(1); break;
            }
        }, DispatcherPriority.Input);
    }

    /// <summary>Fenetres ouvertes (processus, exe), pour les points sous les favoris. Garde le resultat une seconde.</summary>
    public List<(string Process, string? Exe)> RunningWindows()
    {
        if (_running != null && (DateTime.UtcNow - _runningAt).TotalMilliseconds < 900) return _running;
        if (Wm != null) _running = Wm.AllWindows.Select(w => (w.Process, w.ExePath)).ToList();
        else
        {
            _running = new();
            foreach (var p in Process.GetProcesses())
            {
                try { if (p.MainWindowHandle != IntPtr.Zero) _running.Add((p.ProcessName, null)); } catch { }
                finally { p.Dispose(); }
            }
        }
        _runningAt = DateTime.UtcNow;
        return _running;
    }

    /// <summary>Cache la barre et le cadre quand un jeu ou une vidéo est en plein écran.</summary>
    private void CheckFullscreen()
    {
        var fg = Native.GetForegroundWindow();
        bool mine = fg != IntPtr.Zero && Native.ProcessId(fg) == (uint)Environment.ProcessId;
        string cls = fg != IntPtr.Zero ? Native.ClassName(fg) : "";
        foreach (var mon in _monitors)
        {
            bool fs;
            if (Wm?.IsWmFullscreen(mon) == true) fs = true;
            else if (mine) fs = mon.FullscreenApp;
            else
            {
                fs = false;
                // une fenetre agrandie n'est pas en plein ecran : seule une fenetre sans cadre qui couvre tout l'ecran compte
                if (fg != IntPtr.Zero && !Native.IsZoomed(fg) && cls is not ("Progman" or "WorkerW") && Native.MonitorFromWindow(fg, Native.MONITOR_DEFAULTTONEAREST) == mon.Handle)
                {
                    Native.GetWindowRect(fg, out var r);
                    var b = Native.Monitors().FirstOrDefault(m => m.Handle == mon.Handle).Bounds;
                    fs = r.Left <= b.Left && r.Top <= b.Top && r.Right >= b.Right && r.Bottom >= b.Bottom;
                }
            }
            if (fs == mon.FullscreenApp) continue;
            mon.FullscreenApp = fs;
            if (_chrome.TryGetValue(mon.Device, out var c))
            {
                if (fs) { c.Border?.Hide(); c.Bar?.Hide(); }
                else { c.Border?.Show(); c.Bar?.Show(); c.Border?.RaiseTop(); c.Bar?.RaiseTop(); }
            }
        }
    }

    private void OnVolume(float v, bool muted)
    {
        foreach (var (_, bar) in _chrome.Values) bar?.UpdateStatus();
        if (_osd != null && !CurrentMonitor().FullscreenApp) _osd.ShowVolume(CurrentMonitor(), v, muted);
    }

    // ------------------------------------------------------------------ configuration

    private void WatchConfig()
    {
        try
        {
            _watcher = new FileSystemWatcher(Paths.ConfigDir, "shell.json") { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName };
            FileSystemEventHandler h = (_, _) => Application.Current.Dispatcher.BeginInvoke(() => { _reloadDebounce.Stop(); _reloadDebounce.Start(); });
            _watcher.Changed += h;
            _watcher.Created += h;
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) { Log.Error("Surveillance de la configuration", ex); }
    }

    /// <summary>Relit shell.json et applique les changements sans redemarrer (sauf activation du gestionnaire de fenetres).</summary>
    private void ReloadConfig()
    {
        var old = App.Config;
        var cfg = ShellConfig.Load();
        if (cfg.LoadError != null) { Notify("Erreur dans shell.json", cfg.LoadError); return; }
        App.Config = cfg;
        if (old.WindowManager.Enabled != cfg.WindowManager.Enabled || old.Osd != cfg.Osd) { Restart(); return; }
        Theme.Apply(cfg);
        Taskbar.Apply(cfg.Taskbar);
        _workBefore.Clear();
        BuildMonitors();
        BuildChrome();
        if (Wm != null) { Wm.SetMonitors(_monitors.ToList()); Wm.ApplyConfig(cfg); }
        _keys?.SetBinds(cfg.EffectiveKeybinds, cfg.Launcher.WinKeyOpens ? "launcher.toggle" : null);
        if (_keys != null) _keys.MouseBinds = cfg.WindowManager.MouseBinds && cfg.WindowManager.Enabled;
        if (old.Integrations.WindowsAccent && !cfg.Integrations.WindowsAccent) ThemeSync.RestoreWindows();
        ThemeSync.Run(force: true);
        _settings?.Refresh();
        Log.Info("Configuration rechargee");
    }

    private static void SetConfigValue(string section, string key, string value) => SetConfig(($"{section}.{key}", value));

    /// <summary>
    /// Change des valeurs dans shell.json (chemins pointes, ex. "windowManager.opacity.enabled") en gardant le reste du fichier.
    /// Le rechargement automatique applique ensuite le changement.
    /// </summary>
    public static void SetConfig(params (string Path, JsonNode? Value)[] values)
    {
        try
        {
            Directory.CreateDirectory(Paths.ConfigDir);
            JsonObject root = File.Exists(Paths.ConfigFile)
                ? JsonNode.Parse(File.ReadAllText(Paths.ConfigFile), documentOptions: new System.Text.Json.JsonDocumentOptions { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true })?.AsObject() ?? new JsonObject()
                : new JsonObject();
            foreach (var (path, value) in values)
            {
                var keys = path.Split('.');
                JsonObject node = root;
                foreach (var k in keys[..^1])
                {
                    var existing = node.FirstOrDefault(p => p.Key.Equals(k, StringComparison.OrdinalIgnoreCase));
                    if (existing.Value is JsonObject o) node = o;
                    else { if (existing.Key != null) node.Remove(existing.Key); var n = new JsonObject(); node[k] = n; node = n; }
                }
                var last = node.FirstOrDefault(p => p.Key.Equals(keys[^1], StringComparison.OrdinalIgnoreCase)).Key;
                if (last != null) node.Remove(last);
                node[keys[^1]] = value?.DeepClone();
            }
            File.WriteAllText(Paths.ConfigFile, root.ToJsonString(ShellConfig.Json));
        }
        catch (Exception ex) { Log.Error("Ecriture de shell.json", ex); }
    }

    // ------------------------------------------------------------------ commandes

    public void Command(string line)
    {
        if (_disposed || string.IsNullOrWhiteSpace(line)) return;
        var parts = line.Trim().Split(' ', 2);
        string cmd = parts[0].ToLowerInvariant(), arg = parts.Length > 1 ? parts[1].Trim() : "";
        int.TryParse(arg, out int n);
        try
        {
            switch (cmd)
            {
                case "launcher.toggle": CloseOthers(_launcher); _launcher?.Toggle(CurrentMonitor()); break;
                case "launcher.open": CloseOthers(_launcher); _launcher?.OpenWith(CurrentMonitor(), arg); break;
                case "dashboard.toggle": CloseOthers(_dashboard); _dashboard?.Toggle(CurrentMonitor()); break;
                case "session.toggle": CloseOthers(_session); _session?.Toggle(CurrentMonitor()); break;

                case "window.close": if (Wm != null) Wm.CloseFocused(); else CloseForeground(); break;
                case "window.float": Wm?.ToggleFloat(); break;
                case "window.fullscreen": Wm?.ToggleFullscreen(); break;
                case "window.focus": Wm?.FocusDirection(arg); break;
                case "window.move": Wm?.MoveDirection(arg); break;
                case "window.toworkspace": Wm?.MoveFocusedTo(n, follow: true); break;
                case "window.toworkspacesilent": Wm?.MoveFocusedTo(n, follow: false); break;
                case "workspace.go": Wm?.GoTo(n); break;
                case "workspace.next": Wm?.Cycle(1); break;
                case "workspace.prev": Wm?.Cycle(-1); break;
                case "layout.toggle": Wm?.ToggleLayout(); break;
                case "layout.ratio":
                    if (double.TryParse(arg, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d)) Wm?.AdjustRatio(d);
                    break;

                case "app": Launch.Named(arg, App.Config.Apps); break;
                case "exec": Launch.Run(arg); break;
                case "media":
                    if (arg == "next") Media.Next(); else if (arg == "prev") Media.Previous(); else Media.PlayPause();
                    break;
                case "volume":
                    if (arg == "up") Audio?.Change(0.05f);
                    else if (arg == "down") Audio?.Change(-0.05f);
                    else Audio?.ToggleMute();
                    break;
                case "power":
                    if (arg is "logout" or "reboot" or "shutdown") Dispose();
                    Launch.Power(arg);
                    break;

                case "wallpaper.set": SetWallpaper(arg); break;
                case "wallpaper.random":
                    var all = Wallpaper.List(App.Config.WallpapersDir);
                    if (all.Count > 0) SetWallpaper(all[Random.Shared.Next(all.Count)]);
                    else Notify("Aucun fond d'écran", "Mets des images dans " + App.Config.WallpapersDir);
                    break;
                case "scheme.set": SetConfigValue("appearance", "scheme", arg); break;
                case "scheme.mode": SetConfigValue("appearance", "mode", arg); break;
                case "config.open": OpenConfig(); break;
                case "settings.open": OpenSettings(arg); break;

                case "special.toggle": Wm?.ToggleSpecial(arg.Length > 0 ? arg : "magic"); break;
                case "window.tospecial": Wm?.MoveFocusedToSpecial(arg.Length > 0 ? arg : "magic"); break;
                case "window.center": Wm?.CenterFocused(); break;

                case "favorite.toggle": ToggleFavorite(arg); break;
                case "favorite.open": OpenFavorite(arg); break;
                case "favorite.new": Launch.AppId(arg); break;

                case "awake.toggle":
                    KeepAwake.Toggle();
                    Notify(KeepAwake.On ? "Rester éveillé" : "Veille normale", KeepAwake.On ? "Le PC ne se mettra pas en veille." : "Le PC peut de nouveau se mettre en veille.");
                    break;
                case "audio.popup": OpenAudioPopup(); break;
                case "wallpaper.engine":
                    if (!WallpaperEngine.Apply(arg)) Notify("Wallpaper Engine", "Impossible d'appliquer ce fond (Wallpaper Engine est-il lancé ?).");
                    break;
                case "terminal.setup": TerminalSetup(arg); break;

                case "shell.reload": Restart(); break;
                case "shell.quit": Application.Current.Shutdown(); break;
                case "shell.recover":
                    Wm?.Dispose();
                    Wm = null;
                    Notify("Fenêtres rendues", "Le gestionnaire de fenêtres est en pause. Recharge le shell pour le relancer.");
                    break;
                case "shell.hello": Notify("WenexaShell tourne déjà", "Touche Windows : lanceur  ·  Win+N : tableau de bord"); break;
                default: Log.Error($"Commande inconnue : {line}"); break;
            }
        }
        catch (Exception ex) { Log.Error($"Commande {line}", ex); }
    }

    private void OpenSettings(string page)
    {
        CloseOthers(null);
        if (_settings == null || !_settings.IsLoaded)
        {
            _settings = new SettingsWindow(this);
            _settings.Closed += (_, _) => _settings = null;
            _settings.Show();
        }
        if (page.Length > 0) _settings.Show(page);
        if (_settings.WindowState == WindowState.Minimized) _settings.WindowState = WindowState.Normal;
        _settings.Activate();
        Native.ForceForeground(new System.Windows.Interop.WindowInteropHelper(_settings).Handle);
    }

    /// <summary>Ouvre shell.json avec VS Code s'il est installe, sinon le Bloc-notes.</summary>
    private static void OpenConfig()
    {
        var code = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Microsoft VS Code\Code.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft VS Code\Code.exe"),
        }.FirstOrDefault(File.Exists);
        Launch.Run(code != null ? $"\"{code}\" \"{Paths.ConfigFile}\"" : $"notepad.exe \"{Paths.ConfigFile}\"");
    }

    private void ToggleFavorite(string appId)
    {
        if (appId.Length == 0) return;
        var list = App.Config.Launcher.Favorites.ToList();
        bool had = list.RemoveAll(x => x.Equals(appId, StringComparison.OrdinalIgnoreCase)) > 0;
        if (!had) list.Add(appId);
        App.Config.Launcher.Favorites = list; // tout de suite, sans attendre le rechargement
        SetConfig(("launcher.favorites", new JsonArray(list.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray())));
        foreach (var (_, bar) in _chrome.Values) bar?.BuildFavorites();
        var name = Apps.Find(appId)?.Name ?? appId;
        Notify(had ? "Favori retiré" : "Favori ajouté", name);
    }

    /// <summary>Favori : retrouve une fenetre deja ouverte de l'appli (la suivante a chaque clic), sinon la lance.</summary>
    private void OpenFavorite(string appId)
    {
        var app = Apps.Find(appId);
        if (app == null) { Launch.AppId(appId); return; }
        if (Wm != null)
        {
            var wins = Wm.AllWindows.Where(w => AppIndex.Matches(app, w.Process, w.ExePath)).OrderBy(w => w.Handle.ToInt64()).ToList();
            if (wins.Count > 0)
            {
                int i = Wm.Focused != null ? wins.IndexOf(Wm.Focused) : -1;
                Wm.Activate(wins[(i + 1) % wins.Count]);
                return;
            }
        }
        Apps.Used(app);
        Launch.AppId(app.AppId);
    }

    private void OpenAudioPopup()
    {
        var mon = CurrentMonitor();
        if (!_chrome.TryGetValue(mon.Device, out var c) || c.Bar == null) { Launch.Run("ms-settings:sound"); return; }
        _audioPopup ??= new AudioPopup(this);
        if (_audioPopup.IsOpen) { _audioPopup.Close2(); return; }
        var anchor = c.Bar.VolumeButtonScreen ?? new Point(c.Bar.BarRect.Left, c.Bar.BarRect.Top);
        _audioPopup.OpenNear(c.Bar.BarRect, anchor, App.Config.Bar.Position.ToLowerInvariant(), mon.Scale);
    }

    /// <summary>Lance le script du terminal Wenexa (embarque dans le programme) dans une fenetre PowerShell visible.</summary>
    private void TerminalSetup(string arg)
    {
        try
        {
            using var res = typeof(ShellHost).Assembly.GetManifestResourceStream("WenexaShell.terminal.ps1");
            if (res == null) { Notify("Terminal", "Script introuvable dans le programme."); return; }
            Directory.CreateDirectory(Paths.DataDir);
            var path = Path.Combine(Paths.DataDir, "terminal.ps1");
            using (var f = File.Create(path)) res.CopyTo(f);
            var p = Theme.Current;
            string Hex(System.Windows.Media.Color col) => $"#{col.R:X2}{col.G:X2}{col.B:X2}";
            string colors = $"-Primary {Hex(p.Primary)} -Secondary {Hex(p.Secondary)} -Tertiary {Hex(p.Tertiary)} -Surface {Hex(p.Surface)} -OnSurface {Hex(p.OnSurface)} -ErrorColor {Hex(p.Error)}";
            string mode = arg.Equals("uninstall", StringComparison.OrdinalIgnoreCase) ? "-Uninstall" : "";
            Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -NoExit -File \"{path}\" {mode} {colors}") { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Error("Terminal Wenexa", ex); }
    }

    private void CloseOthers(PanelWindow? keep)
    {
        foreach (var p in new PanelWindow?[] { _launcher, _dashboard, _session })
            if (p != null && p != keep && p.IsOpen) p.Close(animated: false);
        if (keep != null) _audioPopup?.Close2();
    }

    private static void CloseForeground()
    {
        var h = Native.GetForegroundWindow();
        if (h != IntPtr.Zero && Native.ProcessId(h) != (uint)Environment.ProcessId) Native.PostMessage(h, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    private void SetWallpaper(string path)
    {
        if (!Wallpaper.Set(path)) { Notify("Fond d'écran", "Impossible d'appliquer " + path); return; }
        if (App.Config.Appearance.Scheme.Equals("dynamic", StringComparison.OrdinalIgnoreCase))
            Application.Current.Dispatcher.BeginInvoke(() => Theme.Apply(App.Config), DispatcherPriority.Background);
    }

    private void Restart()
    {
        var exe = Environment.ProcessPath;
        Dispose();
        if (exe != null) Process.Start(new ProcessStartInfo(exe, "--restart") { UseShellExecute = false });
        Application.Current.Shutdown();
    }

    // ------------------------------------------------------------------ icone de notification et IPC

    private void StartTray()
    {
        try
        {
            using var s = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/wenexa.ico")).Stream;
            var menu = new System.Windows.Forms.ContextMenuStrip();
            void Item(string text, string cmd) => menu.Items.Add(text, null, (_, _) => Application.Current.Dispatcher.BeginInvoke(() => Command(cmd)));
            Item("Lanceur", "launcher.toggle");
            Item("Tableau de bord", "dashboard.toggle");
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            Item("Paramètres", "settings.open");
            Item("Ouvrir shell.json", "config.open");
            Item("Recharger", "shell.reload");
            Item("Rendre toutes les fenêtres", "shell.recover");
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            Item("Quitter WenexaShell", "shell.quit");
            _tray = new System.Windows.Forms.NotifyIcon
            {
                Icon = new System.Drawing.Icon(s),
                Text = "WenexaShell",
                Visible = true,
                ContextMenuStrip = menu,
            };
            _tray.MouseClick += (_, e) => { if (e.Button == System.Windows.Forms.MouseButtons.Left) Command("launcher.toggle"); };
        }
        catch (Exception ex) { Log.Error("Icone de notification", ex); }
    }

    public void Notify(string title, string text)
    {
        Log.Info($"{title} : {text}");
        _tray?.ShowBalloonTip(4000, title, text, System.Windows.Forms.ToolTipIcon.Info);
    }

    private async Task ListenPipeAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync(ct);
                using var reader = new StreamReader(server);
                var line = await reader.ReadLineAsync(ct);
                if (line != null) await Application.Current.Dispatcher.InvokeAsync(() => Command(line));
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { Log.Error("Commande externe", ex); await Task.Delay(500, ct).ContinueWith(_ => { }); }
        }
    }

    public static bool SendToRunning(string command)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(1500);
            using var w = new StreamWriter(client) { AutoFlush = true };
            w.WriteLine(command);
            return true;
        }
        catch { return false; }
    }

    // ------------------------------------------------------------------ fin

    /// <summary>Remet Windows comme avant : fenetres visibles, barre des taches, zone de travail.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // chaque etape est protegee : une erreur ne doit jamais empecher de rendre les fenetres
        void Step(string name, Action a) { try { a(); } catch (Exception ex) { Log.Error("Arret : " + name, ex); } }
        Step("ipc", () => _cts.Cancel());
        Step("minuteur", () => _poll.Stop());
        Step("clavier", () => _keys?.Dispose());
        Step("fenetres", () => Wm?.Dispose());
        Step("barres", () => { foreach (var (_, bar) in _chrome.Values) bar?.RemoveAppBar(); });
        Step("barre des taches", Taskbar.Restore);
        Step("audio", () => Audio?.Dispose());
        Step("eveil", () => KeepAwake.Set(false));
        Step("icone", () => { if (_tray != null) { _tray.Visible = false; _tray.Dispose(); } });
        Step("config", () => _watcher?.Dispose());
        Step("etat", SafetyState.Clear);
        Log.Info("WenexaShell arrete proprement");
    }
}
