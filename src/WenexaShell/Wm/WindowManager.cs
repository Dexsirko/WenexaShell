using System.Windows.Threading;
using WenexaShell.Core;

namespace WenexaShell.Wm;

/// <summary>
/// Gestionnaire de fenetres en tuiles : 10 bureaux virtuels, disposition dwindle ou master,
/// bordure coloree sur la fenetre active, transparence des fenetres inactives.
/// </summary>
public sealed class WindowManager : IDisposable
{
    private readonly Dictionary<IntPtr, ManagedWindow> _windows = new();
    private readonly HashSet<IntPtr> _hiddenByUs = new();
    private readonly List<IntPtr> _hooks = new();
    private readonly Native.WinEventDelegate _callback;
    private readonly WindowAnimator _anim = new();
    private readonly DispatcherTimer _retileTimer;
    private readonly uint _myPid = (uint)Environment.ProcessId;
    private ShellConfig _cfg;
    private IntPtr _dragging;
    private Native.RECT _dragStart;
    private uint _borderColor = 0x00F8B8CE; // COLORREF (BGR)
    private uint _captionColor = Native.DWMWA_COLOR_DEFAULT, _textColor = Native.DWMWA_COLOR_DEFAULT;
    private readonly Dictionary<string, Workspace> _specials = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _sizeCheck;

    public List<Workspace> Workspaces { get; } = new();
    public List<MonitorState> Monitors { get; private set; } = new();
    public ManagedWindow? Focused { get; private set; }

    /// <summary>Bureaux, fenetres ou focus modifies.</summary>
    public event Action? Changed;
    /// <summary>Une fenetre passe en plein ecran (ou en sort) sur un ecran.</summary>
    public event Action<MonitorState>? FullscreenChanged;

    public WindowManager(ShellConfig cfg, List<MonitorState> monitors)
    {
        _cfg = cfg;
        _callback = OnWinEvent;
        _retileTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
        _retileTimer.Tick += (_, _) => { _retileTimer.Stop(); RetileAll(); };
        _sizeCheck = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _sizeCheck.Tick += (_, _) => { _sizeCheck.Stop(); CheckSizes(); };
        // les applis Chromium/Electron (Spotify, Discord, VS Code) se redimensionnent seules juste apres leur ouverture
        // ou en sortant de la reduction : on les remet dans leur tuile
        _drift.Tick += (_, _) => FixDrift();
        _drift.Start();
        _follow.Tick += (_, _) => FollowMouse();
        _follow.Start();
        for (int i = 1; i <= 10; i++) Workspaces.Add(new Workspace(i, cfg.WindowManager.Layout, cfg.WindowManager.SplitRatio));
        _restore = LoadPlacements();
        _placementSave.Tick += (_, _) => { _placementSave.Stop(); SavePlacements(); };
        Changed += () => { _placementSave.Stop(); _placementSave.Start(); };
        SetMonitors(monitors);
        ApplyConfig(cfg);
    }

    public void ApplyConfig(ShellConfig cfg)
    {
        _cfg = cfg;
        _anim.Enabled = cfg.WindowManager.Animations;
        _anim.DurationMs = (int)(cfg.WindowManager.AnimationMs * cfg.Appearance.AnimationScale);
        foreach (var w in _windows.Values) Decorate(w);
        RequestRetile();
    }

    private static uint ColorRef(System.Windows.Media.Color c) => (uint)(c.R | (c.G << 8) | (c.B << 16));

    /// <summary>Couleurs du theme : bordure de la fenetre active et barres de titre.</summary>
    public void SetPalette(Palette p)
    {
        _borderColor = ColorRef(p.Primary);
        _captionColor = ColorRef(p.Surface);
        _textColor = ColorRef(p.OnSurface);
        foreach (var w in _windows.Values) { w.BorderFocused = null; w.CaptionSet = false; Decorate(w); }
    }

    /// <summary>Met a jour les ecrans (au demarrage ou quand on branche/debranche un ecran).</summary>
    public void SetMonitors(List<MonitorState> monitors)
    {
        var old = Monitors;
        Monitors = monitors;
        var used = new HashSet<Workspace>();
        for (int i = 0; i < monitors.Count; i++)
        {
            var prev = old.FirstOrDefault(o => o.Device == monitors[i].Device)?.Active;
            int wanted = i + 1;
            var ws = prev != null && !used.Contains(prev) ? prev
                : Workspaces.FirstOrDefault(w => w.Id == wanted && !used.Contains(w))
                  ?? Workspaces.First(w => !used.Contains(w));
            used.Add(ws);
            monitors[i].Active = ws;
            ws.Monitor = monitors[i];
            var sp = old.FirstOrDefault(o => o.Device == monitors[i].Device)?.Special;
            if (sp != null) { monitors[i].Special = sp; sp.Monitor = monitors[i]; }
        }
        foreach (var sp in _specials.Values)
            if (sp.Monitor != null && !monitors.Contains(sp.Monitor)) { sp.Monitor = null; foreach (var w in sp.Windows) Hide(w); }
        foreach (var ws in Workspaces)
            if (!used.Contains(ws)) { ws.Monitor = null; foreach (var w in ws.Windows) Hide(w); }
        foreach (var ws in used) foreach (var w in ws.Windows) Show(w);
        RequestRetile();
        Changed?.Invoke();
    }

    public void Start()
    {
        void Hook(uint min, uint max) =>
            _hooks.Add(Native.SetWinEventHook(min, max, IntPtr.Zero, _callback, 0, 0, Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS));
        Hook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND);
        Hook(Native.EVENT_SYSTEM_MOVESIZESTART, Native.EVENT_SYSTEM_MOVESIZEEND);
        Hook(Native.EVENT_SYSTEM_MINIMIZESTART, Native.EVENT_SYSTEM_MINIMIZEEND);
        Hook(Native.EVENT_OBJECT_DESTROY, Native.EVENT_OBJECT_HIDE);
        Hook(Native.EVENT_OBJECT_NAMECHANGE, Native.EVENT_OBJECT_NAMECHANGE);
        Hook(Native.EVENT_OBJECT_CLOAKED, Native.EVENT_OBJECT_UNCLOAKED);

        Native.EnumWindows((h, _) => { TryManage(h, initial: true); return true; }, IntPtr.Zero);
        OnFocus(Native.GetForegroundWindow());
        RetileAll();
        Changed?.Invoke();
        Log.Info($"Gestionnaire de fenetres demarre : {_windows.Count} fenetres, {Monitors.Count} ecran(s)");
    }

    // ------------------------------------------------------------------ evenements

    private void OnWinEvent(IntPtr hook, uint ev, IntPtr h, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 || idChild != 0 || h == IntPtr.Zero) return;
        try
        {
            switch (ev)
            {
                case Native.EVENT_OBJECT_SHOW:
                case Native.EVENT_OBJECT_UNCLOAKED:
                    if (_windows.TryGetValue(h, out var shown))
                    {
                        if (_hiddenByUs.Contains(h)) // l'appli s'est reaffichee seule (notification, etc.)
                        {
                            _hiddenByUs.Remove(h);
                            Forget(SafetyState.Current.Hidden, h);
                            if (shown.Workspace != null) GoTo(shown.Workspace.Id, focus: shown);
                        }
                    }
                    else LaterManage(h);
                    break;

                case Native.EVENT_OBJECT_HIDE:
                case Native.EVENT_OBJECT_CLOAKED:
                    if (_windows.ContainsKey(h) && !_hiddenByUs.Contains(h)) Unmanage(h);
                    break;

                case Native.EVENT_OBJECT_DESTROY:
                    if (_windows.ContainsKey(h)) Unmanage(h);
                    if (_hiddenByUs.Remove(h)) Forget(SafetyState.Current.Hidden, h);
                    break;

                case Native.EVENT_SYSTEM_MINIMIZESTART:
                case Native.EVENT_SYSTEM_MINIMIZEEND:
                    if (_windows.ContainsKey(h)) { RequestRetile(); Changed?.Invoke(); }
                    break;

                case Native.EVENT_SYSTEM_FOREGROUND:
                    if (!_windows.ContainsKey(h)) LaterManage(h);
                    OnFocus(h);
                    break;

                case Native.EVENT_SYSTEM_MOVESIZESTART:
                    if (_windows.ContainsKey(h)) { _dragging = h; Native.GetWindowRect(h, out _dragStart); _anim.Cancel(h); }
                    break;

                case Native.EVENT_SYSTEM_MOVESIZEEND:
                    if (h == _dragging) { _dragging = IntPtr.Zero; OnDragEnd(h); }
                    break;

                case Native.EVENT_OBJECT_NAMECHANGE:
                    if (_windows.TryGetValue(h, out var named) && named.Workspace is { IsSpecial: false }
                        && (DateTime.UtcNow - named.ManagedAt).TotalSeconds < 8 && SpecialFor(named.Process, named.ClassName, named.Title) is { } target)
                    {
                        // le titre definitif arrive parfois apres l'ouverture (Spotify, terminal...)
                        Transfer(named, target);
                        if (!target.IsVisible && CurrentMonitor() is { } cm) ShowSpecial(target, cm);
                        RequestRetile();
                    }
                    if (Focused?.Handle == h) Changed?.Invoke();
                    break;
            }
        }
        catch (Exception ex) { Log.Error("Evenement fenetre", ex); }
    }

    /// <summary>Une nouvelle fenetre n'est pas toujours prete tout de suite (titre, style) : on reessaie.</summary>
    private void LaterManage(IntPtr h)
    {
        int tries = 0;
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        t.Tick += (_, _) =>
        {
            tries++;
            if (_windows.ContainsKey(h) || TryManage(h, initial: false) || tries >= 6 || !Native.IsWindow(h)) t.Stop();
        };
        t.Start();
    }

    // ------------------------------------------------------------------ gestion

    /// <summary>Jeu ou appli en plein ecran sans bordure : fenetre popup qui couvre tout son ecran.</summary>
    private static bool LooksLikeGame(IntPtr h, long style, long ex)
    {
        if ((style & Native.WS_CAPTION) == Native.WS_CAPTION) return false;
        if ((ex & Native.WS_EX_TOOLWINDOW) != 0 || (ex & Native.WS_EX_NOACTIVATE) != 0) return false;
        if (Native.GetWindow(h, Native.GW_OWNER) != IntPtr.Zero) return false;
        Native.GetWindowRect(h, out var r);
        var mon = Native.Monitors().FirstOrDefault(m => m.Handle == Native.MonitorFromWindow(h, Native.MONITOR_DEFAULTTONEAREST));
        if (mon.Bounds.Width == 0) return false;
        return r.Left <= mon.Bounds.Left && r.Top <= mon.Bounds.Top && r.Right >= mon.Bounds.Right && r.Bottom >= mon.Bounds.Bottom;
    }

    private bool IsManageable(IntPtr h, out bool floating, out string process, out string cls, out string? path) =>
        IsManageable(h, out floating, out _, out process, out cls, out path);

    private bool IsManageable(IntPtr h, out bool floating, out bool game, out string process, out string cls, out string? path)
    {
        floating = false; game = false; process = ""; cls = ""; path = null;
        if (!Native.IsWindow(h) || !Native.IsWindowVisible(h) || Native.IsCloaked(h)) return false;
        long style = Native.Style(h), ex = Native.ExStyle(h);
        if ((style & Native.WS_CHILD) != 0 || (style & Native.WS_DISABLED) != 0) return false;
        if ((ex & Native.WS_EX_TOOLWINDOW) != 0 && (ex & Native.WS_EX_APPWINDOW) == 0) return false;
        if ((ex & Native.WS_EX_NOACTIVATE) != 0) return false;
        string title = Native.WindowTitle(h);
        uint pid = Native.ProcessId(h);
        // nos fenetres normales (Parametres, Fichiers) : WPF leur donne un proprietaire cache, on les gere quand meme
        bool ours = pid == _myPid && (title == "Paramètres de WenexaShell" || title.StartsWith(Ui.Files.FilesWindow.TitlePrefix));
        if (!ours && Native.GetWindow(h, Native.GW_OWNER) != IntPtr.Zero && (ex & Native.WS_EX_APPWINDOW) == 0) return false;
        // un jeu en plein ecran (Garry's Mod...) appartient a son bureau : il se range quand on en change
        game = pid != _myPid && title.Length > 0 && LooksLikeGame(h, style, ex);
        if (!game && (style & Native.WS_CAPTION) != Native.WS_CAPTION && (style & Native.WS_THICKFRAME) == 0) return false;
        if (title.Length == 0) return false;
        // nos propres fenetres : seuls les Parametres sont geres (sinon ils restent sur tous les bureaux)
        if (pid == _myPid && !ours) return false;
        cls = Native.ClassName(h);
        if (WindowRules.IgnoredClasses.Contains(cls)) return false;
        (process, path) = WindowRules.ProcessOf(pid);
        if (WindowRules.IgnoredProcesses.Contains(process)) return false;
        if (WindowRules.Matches(_cfg.WindowManager.Ignore, process, cls, title)) return false;
        if (Native.IsElevated(pid)) return false; // Windows interdit de deplacer les fenetres administrateur

        floating = game || (pid == _myPid && !title.StartsWith(Ui.Files.FilesWindow.TitlePrefix)) || (style & Native.WS_THICKFRAME) == 0
                   || (style & Native.WS_MAXIMIZEBOX) == 0
                   || (ex & Native.WS_EX_DLGMODALFRAME) != 0
                   || WindowRules.Matches(_cfg.WindowManager.Float, process, cls, title);
        return true;
    }

    private bool TryManage(IntPtr h, bool initial)
    {
        if (_windows.ContainsKey(h)) return true;
        if (!IsManageable(h, out bool floating, out bool game, out string process, out string cls, out string? path)) return false;

        var mon = MonitorOf(h);
        var special = SpecialFor(process, cls, Native.WindowTitle(h));
        var ws = special ?? mon?.Active ?? Workspaces[0];
        // redemarrage du shell : chaque fenetre retrouve le bureau ou elle etait
        bool restored = false;
        if (initial && _restore != null && _restore.TryGetValue(h.ToInt64(), out var saved) && saved.Proc.Equals(process, StringComparison.OrdinalIgnoreCase))
        {
            var back = saved.Ws.StartsWith("special:") ? Special(saved.Ws[8..])
                     : int.TryParse(saved.Ws, out int id) ? Workspaces.FirstOrDefault(x => x.Id == id) : null;
            if (back != null) { ws = back; special = back.IsSpecial ? back : null; restored = true; }
        }
        var w = new ManagedWindow { Handle = h, Process = process, ClassName = cls, ExePath = path, Floating = floating, Workspace = ws, Game = game };
        if (game) Log.Info($"{process} : jeu en plein écran, rangé avec le bureau {ws.Id}");
        int at = ws.Focused != null ? ws.Windows.IndexOf(ws.Focused) + 1 : ws.Windows.Count;
        ws.Windows.Insert(Math.Clamp(at, 0, ws.Windows.Count), w);
        _windows[h] = w;

        if (_cfg.WindowManager.RoundedCorners && !game)
        {
            int pref = Native.DWMWCP_ROUND;
            Native.DwmSetWindowAttribute(h, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, 4);
        }
        if (!initial && Native.GetForegroundWindow() == h) { ws.Focused = w; Focused = w; }
        if (restored && special == null && !ws.IsVisible) Hide(w);
        if (special != null && !special.IsVisible)
        {
            if (initial || mon == null) Hide(w);
            else ShowSpecial(special, CurrentMonitor() ?? mon);
        }
        if (!initial && _anim.Enabled && special == null && !game && !w.Floating)
        {
            w.PopIn = true;
            // invisible tout de suite : on ne la voit pas a sa place d'origine avant qu'elle rejoigne sa tuile
            if (PrepareFade(w)) Native.SetLayeredWindowAttributes(h, 0, 0, Native.LWA_ALPHA);
            // filet de securite : si elle n'a pas ete placee avec animation (flottante, trop grande...), on la rend visible
            var safety = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
            safety.Tick += (_, _) =>
            {
                safety.Stop();
                if (!w.PopIn || !_windows.ContainsKey(h)) return;
                w.PopIn = false;
                w.Alpha = 0;
                if (w.WeMadeLayered || w.Alpha == 0) Native.SetLayeredWindowAttributes(h, 0, 255, Native.LWA_ALPHA);
                Decorate(w);
            };
            safety.Start();
        }
        Decorate(w);
        if (!initial) { RequestRetile(); Changed?.Invoke(); }
        return true;
    }

    private void Unmanage(IntPtr h)
    {
        if (!_windows.Remove(h, out var w)) return;
        _anim.Cancel(h);
        var ws = w.Workspace;
        if (ws != null)
        {
            int idx = ws.Windows.IndexOf(w);
            ws.Windows.Remove(w);
            if (ws.Fullscreen == w) { ws.Fullscreen = null; if (ws.Monitor != null) FullscreenChanged?.Invoke(ws.Monitor); }
            if (ws.Focused == w) ws.Focused = ws.Windows.Count > 0 ? ws.Windows[Math.Clamp(idx - 1, 0, ws.Windows.Count - 1)] : null;
        }
        if (Focused == w) Focused = null;
        // bureau special vide (l'appli s'est rangee dans la zone de notification) : on retire le voile
        if (ws is { IsSpecial: true, Windows.Count: 0, Monitor: { } sm } && sm.Special == ws)
        {
            HideSpecial(sm);
            FocusWindow(sm.Active?.Focused ?? sm.Active?.Windows.FirstOrDefault());
        }
        Undecorate(w);
        RequestRetile();
        Changed?.Invoke();
    }

    private MonitorState? MonitorOf(IntPtr h)
    {
        var hm = Native.MonitorFromWindow(h, Native.MONITOR_DEFAULTTONEAREST);
        return Monitors.FirstOrDefault(m => m.Handle == hm) ?? Monitors.FirstOrDefault();
    }

    public MonitorState? CurrentMonitor()
    {
        if (Focused?.Workspace?.Monitor is { } m) return m;
        Native.GetCursorPos(out var p);
        var hm = Native.MonitorFromPoint(p, Native.MONITOR_DEFAULTTONEAREST);
        return Monitors.FirstOrDefault(x => x.Handle == hm) ?? Monitors.FirstOrDefault();
    }

    // ------------------------------------------------------------------ disposition

    public void RequestRetile()
    {
        _retileTimer.Stop();
        _retileTimer.Start();
    }

    public void RetileAll()
    {
        foreach (var m in Monitors)
        {
            if (m.Active != null) Layout(m.Active, m);
            if (m.Special != null) Layout(m.Special, m);
        }
    }

    private void Layout(Workspace ws, MonitorState mon)
    {
        if (ws.Fullscreen is { } fs && _windows.ContainsKey(fs.Handle))
        {
            Place(fs, mon.Bounds, animate: false, adjustFrame: false);
            return;
        }
        var area = AreaFor(ws, mon);
        var tiles = ws.Tiled.ToList();
        // fenetre agrandie (bouton Agrandir, double-clic sur le titre) : elle prend toute la zone, par-dessus, comme "fullscreen 1" de Hyprland
        if (ws.Maximized is { } mx && (!_windows.ContainsKey(mx.Handle) || mx.Workspace != ws)) ws.Maximized = null;
        if (ws.Maximized is { } max)
        {
            Place(max, area, animate: true, adjustFrame: true);
            Native.SetWindowPos(max.Handle, Native.HWND_TOP, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            tiles.Remove(max);
        }
        if (ws.Layout.Equals("master", StringComparison.OrdinalIgnoreCase))
        {
            var rects = Layouts.Compute(ws.Layout, area, tiles.Count, ws.Ratio, _cfg.WindowManager.GapsIn);
            for (int i = 0; i < tiles.Count; i++) Place(tiles[i], rects[i], animate: true, adjustFrame: true);
        }
        else
        {
            var map = Dwindle.Layout(ws, tiles, area, _cfg.WindowManager.GapsIn);
            foreach (var (w, r) in map) Place(w, r, animate: true, adjustFrame: true);
        }
        if (tiles.Count > 0) { _sizeCheck.Stop(); _sizeCheck.Start(); }
    }

    private Native.RECT AreaFor(Workspace ws, MonitorState mon)
    {
        var a = mon.TileArea.Deflate(_cfg.WindowManager.GapsOut);
        if (!ws.IsSpecial) return a;
        // bureau special : un peu plus petit, centre, par-dessus le bureau courant
        int dx = a.Width / 12, dy = a.Height / 12;
        return new Native.RECT(a.Left + dx, a.Top + dy, a.Right - dx, a.Bottom - dy);
    }

    /// <summary>
    /// Certaines applis refusent d'etre plus petites qu'une taille minimale (Parametres, Store...) :
    /// elles deborderaient de leur tuile, on les laisse donc flotter au centre.
    /// </summary>
    private readonly DispatcherTimer _drift = new() { Interval = TimeSpan.FromMilliseconds(600) };

    private readonly DispatcherTimer _follow = new() { Interval = TimeSpan.FromMilliseconds(90) };
    private IntPtr _hoverWin;
    private int _hoverTicks;
    private Native.POINT _lastCursor;

    /// <summary>follow_mouse de Hyprland : la fenetre sous la souris prend le focus apres un court arret.</summary>
    private void FollowMouse()
    {
        if (!_cfg.WindowManager.FocusFollowsMouse || _dragging != IntPtr.Zero || _md != null) return;
        if (Native.GetAsyncKeyState(0x01) < 0 || Native.GetAsyncKeyState(0x02) < 0 || Native.GetAsyncKeyState(0x04) < 0) { _hoverTicks = 0; return; }
        Native.GetCursorPos(out var p);
        bool moved = p.X != _lastCursor.X || p.Y != _lastCursor.Y;
        _lastCursor = p;
        var under = Native.GetAncestor(Native.WindowFromPoint(p), Native.GA_ROOT);
        if (under != _hoverWin) { _hoverWin = under; _hoverTicks = 0; return; }
        if (moved && _hoverTicks == 0) return;
        if (++_hoverTicks != 2) return;
        if (!_windows.TryGetValue(under, out var w) || w == Focused || w.Workspace?.IsVisible != true) return;
        // un menu ou une fenetre non geree est au premier plan (menu contextuel, dialogue) : on ne vole pas le focus
        var fg = Native.GetForegroundWindow();
        if (fg != IntPtr.Zero && !_windows.ContainsKey(fg) && Native.ProcessId(fg) != _myPid && Native.IsWindowVisible(fg)) return;
        // le bureau special est ouvert : survoler le bureau dessous ne doit pas le fermer
        if (!w.Workspace.IsSpecial && w.Workspace.Monitor?.Special != null) return;
        FocusWindow(w);
    }

    private SpecialDim? _dim;

    private SpecialDim CreateDim()
    {
        var d = new SpecialDim();
        d.Clicked += () => { foreach (var m in Monitors) if (m.Special != null) HideSpecial(m); };
        return d;
    }

    private DwindleNode? _mdNode;
    private double _mdSign = 1;

    private void FixDrift()
    {
        KeepAlpha();
        if (_dragging != IntPtr.Zero || _md != null || Native.GetAsyncKeyState(0x01) < 0) return;
        foreach (var m in Monitors)
            foreach (var ws in new[] { m.Active, m.Special })
            {
                if (ws == null || !ws.IsVisible) continue;
                foreach (var w in ws.Windows.ToList())
                {
                    if (w.Floating && !ws.IsSpecial) continue;
                    if (!w.Game && ws.Fullscreen != w && Native.IsWindow(w.Handle) && Native.IsZoomed(w.Handle) && !_anim.IsAnimating(w.Handle))
                    {
                        // l'appli s'est agrandie toute seule (bouton Agrandir) : Windows la poserait sur le cadre et la barre
                        Native.ShowWindow(w.Handle, Native.SW_RESTORE);
                        ws.Maximized = ws.Maximized == w ? null : w;
                        RequestRetile();
                        continue;
                    }
                    if (w.LastTarget is not { } t || _anim.IsAnimating(w.Handle) || !Native.IsWindow(w.Handle) || Native.IsIconic(w.Handle) || Native.IsZoomed(w.Handle)) continue;
                    if (ws.Fullscreen == w) continue;
                    var vr = Native.VisibleRect(w.Handle);
                    int d = Math.Max(Math.Max(Math.Abs(vr.Left - t.Left), Math.Abs(vr.Top - t.Top)), Math.Max(Math.Abs(vr.Right - t.Right), Math.Abs(vr.Bottom - t.Bottom)));
                    if (d <= 4) continue;
                    // plus grande que sa tuile : CheckSizes la fera flotter
                    if (vr.Width > t.Width + 40 || vr.Height > t.Height + 40) { _sizeCheck.Stop(); _sizeCheck.Start(); continue; }
                    if (++w.DriftFixes > 4) continue; // l'appli refuse : on n'insiste pas (pas de clignotement)
                    Place(w, t, animate: false, adjustFrame: true);
                }
            }
    }

    /// <summary>
    /// Chromium / Electron (Brave, Discord, Spotify, VS Code) retirent ou remettent a 255 la transparence
    /// qu'on pose sur leurs fenetres (redimensionnement, plein ecran, changement d'onglet) : on la repose.
    /// </summary>
    private void KeepAlpha()
    {
        if (!_cfg.WindowManager.Opacity.Enabled) return;
        foreach (var w in _windows.Values.ToList())
        {
            if (w.Alpha == 255 || w.LayeredByApp || _anim.IsAnimating(w.Handle) || !Native.IsWindow(w.Handle) || !Native.IsWindowVisible(w.Handle)) continue;
            long ex = Native.ExStyle(w.Handle);
            bool lost = (ex & Native.WS_EX_LAYERED) == 0
                        || !Native.GetLayeredWindowAttributes(w.Handle, out _, out byte a, out uint flags) || (flags & Native.LWA_ALPHA) == 0 || a != w.Alpha;
            if (!lost) continue;
            w.Alpha = 255;
            w.WeMadeLayered = (ex & Native.WS_EX_LAYERED) != 0 && w.WeMadeLayered;
            Decorate(w);
        }
    }

    private void CheckSizes()
    {
        bool changed = false;
        foreach (var m in Monitors)
            foreach (var ws in new[] { m.Active, m.Special })
            {
                if (ws == null) continue;
                foreach (var w in ws.Tiled.ToList())
                {
                    if (w.LastTarget is not { } t || _anim.IsAnimating(w.Handle) || !Native.IsWindow(w.Handle)) continue;
                    var vr = Native.VisibleRect(w.Handle);
                    bool wide = vr.Width > t.Width + 40, tall = vr.Height > t.Height + 40;
                    if (!wide && !tall) continue;
                    // comme Hyprland : elle reste en tuile, on deplace la separation pour lui laisser la place
                    if (w.FitTries < 8 && Dwindle.Grow(ws, w, wide, tall))
                    {
                        w.FitTries++;
                        changed = true;
                        continue;
                    }
                    w.Floating = true;
                    w.AutoFloated = true;
                    var a = AreaFor(ws, m);
                    int cw = Math.Min(vr.Width, a.Width), ch = Math.Min(vr.Height, a.Height);
                    int x = a.Left + (a.Width - cw) / 2, y = a.Top + (a.Height - ch) / 2;
                    Place(w, new Native.RECT(x, y, x + cw, y + ch), animate: true, adjustFrame: true);
                    Log.Info($"{w.Process} est trop grande pour sa tuile : elle flotte au centre");
                    changed = true;
                }
            }
        if (changed) RetileAll();
    }

    private void Place(ManagedWindow w, Native.RECT target, bool animate, bool adjustFrame)
    {
        var h = w.Handle;
        if (Native.IsZoomed(h))
        {
            Native.ShowWindow(h, Native.SW_RESTORE);
            animate = false;
        }
        Native.GetWindowRect(h, out var wr);
        var raw = target;
        if (adjustFrame)
        {
            // Windows 10/11 ajoute des bordures invisibles autour des fenetres : on les compense.
            var vr = Native.VisibleRect(h);
            int dl = Math.Clamp(vr.Left - wr.Left, 0, 20), dt = Math.Clamp(vr.Top - wr.Top, 0, 20);
            int dr = Math.Clamp(wr.Right - vr.Right, 0, 20), db = Math.Clamp(wr.Bottom - vr.Bottom, 0, 20);
            raw = new Native.RECT(target.Left - dl, target.Top - dt, target.Right + dr, target.Bottom + db);
        }
        if (!w.LastTarget.Equals(target)) w.DriftFixes = 0;
        w.LastTarget = target;
        if (w.PopIn && !animate)
        {
            w.PopIn = false;
            Native.SetLayeredWindowAttributes(h, 0, 255, Native.LWA_ALPHA);
            w.Alpha = 0;
            Decorate(w);
        }
        if (w.PopIn && animate && _anim.Enabled)
        {
            // comme Hyprland : la nouvelle fenetre grandit depuis 85 % de sa taille, en fondu
            w.PopIn = false;
            int sx = raw.Width * 15 / 200, sy = raw.Height * 15 / 200;
            var from = new Native.RECT(raw.Left + sx, raw.Top + sy, raw.Right - sx, raw.Bottom - sy);
            bool fade = PrepareFade(w);
            byte final = TargetAlpha(w);
            _anim.MoveTo(h, from, from, false);
            _anim.MoveTo(h, from, raw, true, WindowAnimator.Kind.In, fade ? (byte)0 : null, fade ? final : null,
                () => { if (fade) { w.Alpha = 0; Decorate(w); } }, 1.25);
            return;
        }
        if (wr.Equals(raw)) return;
        _anim.MoveTo(h, wr, raw, animate);
    }

    // ------------------------------------------------------------------ focus et decorations

    private void OnFocus(IntPtr h)
    {
        if (!_windows.TryGetValue(h, out var w)) return;
        var prev = Focused;
        Focused = w;
        if (w.Workspace != null)
        {
            w.Workspace.Focused = w;
            if (w.Workspace.IsSpecial)
            {
                if (!w.Workspace.IsVisible && CurrentMonitor() is { } cm) ShowSpecial(w.Workspace, cm);
            }
            else
            {
                if (!w.Workspace.IsVisible) GoTo(w.Workspace.Id, focus: w);
                // cliquer sur une fenetre normale referme le bureau special de cet ecran
                if (w.Workspace.Monitor is { Special: not null } m && _md == null) HideSpecial(m);
            }
        }
        if (prev != null && prev != w) Decorate(prev);
        Decorate(w);
        Changed?.Invoke();
    }

    private void Decorate(ManagedWindow w)
    {
        var h = w.Handle;
        if (!Native.IsWindow(h) || w.Game) return; // un jeu garde son rendu tel quel
        if (w.PopIn && _anim.Enabled) return; // l'animation d'apparition posera la transparence a la fin
        bool focused = Focused == w;
        bool fullscreen = w.Workspace?.Fullscreen == w;

        if (_cfg.WindowManager.FocusedBorder && w.BorderFocused != focused)
        {
            uint color = focused ? _borderColor : Native.DWMWA_COLOR_DEFAULT;
            Native.DwmSetWindowAttribute(h, Native.DWMWA_BORDER_COLOR, ref color, 4);
            w.BorderFocused = focused;
            if (!w.BorderSet) { w.BorderSet = true; Remember(SafetyState.Current.Bordered, h); }
        }

        if (_cfg.Integrations.TitleBars && !w.CaptionSet && _captionColor != Native.DWMWA_COLOR_DEFAULT)
        {
            uint cap = _captionColor, txt = _textColor;
            Native.DwmSetWindowAttribute(h, Native.DWMWA_CAPTION_COLOR, ref cap, 4);
            Native.DwmSetWindowAttribute(h, Native.DWMWA_TEXT_COLOR, ref txt, 4);
            w.CaptionSet = true;
            if (!w.BorderSet) { w.BorderSet = true; Remember(SafetyState.Current.Bordered, h); }
        }
        else if (!_cfg.Integrations.TitleBars && w.CaptionSet) ResetCaption(w);

        // Explorateur : mode sombre / clair du shell et fond Mica teinte (comme les fenetres de Caelestia)
        if (_cfg.Integrations.Explorer && !w.BackdropSet && w.ClassName == "CabinetWClass")
        {
            int darkMode = Theme.Dark ? 1 : 0, backdrop = 2; // 2 = Mica
            Native.DwmSetWindowAttribute(h, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, 4);
            Native.DwmSetWindowAttribute(h, Native.DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, 4);
            w.BackdropSet = true;
        }

        var op = _cfg.WindowManager.Opacity;
        bool excluded = !op.Enabled || fullscreen || WindowRules.Matches(op.Exclude, w.Process, w.ClassName, "")
                        || WindowRules.NoAlphaClasses.Contains(w.ClassName) || WindowRules.NoAlphaProcesses.Contains(w.Process);
        byte alpha = excluded ? (byte)255 : (byte)Math.Round(255 * (focused ? op.Focused : op.Unfocused));
        if (alpha == w.Alpha) return;

        long ex = Native.ExStyle(h);
        if (!w.WeMadeLayered)
        {
            if (alpha == 255) return;
            if ((ex & Native.WS_EX_LAYERED) != 0)
            {
                // L'appli gere deja sa propre transparence : on n'y touche pas pour ne pas la casser.
                if (!Native.GetLayeredWindowAttributes(h, out _, out _, out uint flags) || (flags & Native.LWA_ALPHA) == 0)
                { w.LayeredByApp = true; return; }
            }
            else
            {
                Native.SetWindowLongPtr(h, Native.GWL_EXSTYLE, new IntPtr(ex | Native.WS_EX_LAYERED));
                w.WeMadeLayered = true;
                Remember(SafetyState.Current.Layered, h);
            }
        }
        if (w.LayeredByApp) return;
        Native.SetLayeredWindowAttributes(h, 0, alpha, Native.LWA_ALPHA);
        w.Alpha = alpha;
    }

    /// <summary>Transparence voulue pour cette fenetre (regles d'opacite).</summary>
    private byte TargetAlpha(ManagedWindow w)
    {
        var op = _cfg.WindowManager.Opacity;
        bool excluded = !op.Enabled || w.Workspace?.Fullscreen == w || WindowRules.Matches(op.Exclude, w.Process, w.ClassName, "")
                        || WindowRules.NoAlphaClasses.Contains(w.ClassName) || WindowRules.NoAlphaProcesses.Contains(w.Process);
        return excluded ? (byte)255 : (byte)Math.Round(255 * (Focused == w ? op.Focused : op.Unfocused));
    }

    /// <summary>Rend la fenetre capable d'un fondu (WS_EX_LAYERED) ; faux si l'appli ne le supporte pas.</summary>
    private bool PrepareFade(ManagedWindow w)
    {
        if (w.LayeredByApp || WindowRules.NoAlphaClasses.Contains(w.ClassName) || WindowRules.NoAlphaProcesses.Contains(w.Process)) return false;
        long ex = Native.ExStyle(w.Handle);
        if ((ex & Native.WS_EX_NOREDIRECTIONBITMAP) != 0 && (ex & Native.WS_EX_LAYERED) == 0) return false;
        if ((ex & Native.WS_EX_LAYERED) == 0)
        {
            Native.SetWindowLongPtr(w.Handle, Native.GWL_EXSTYLE, new IntPtr(ex | Native.WS_EX_LAYERED));
            w.WeMadeLayered = true;
            Remember(SafetyState.Current.Layered, w.Handle);
        }
        return true;
    }

    private static void ResetCaption(ManagedWindow w)
    {
        uint d = Native.DWMWA_COLOR_DEFAULT;
        Native.DwmSetWindowAttribute(w.Handle, Native.DWMWA_CAPTION_COLOR, ref d, 4);
        Native.DwmSetWindowAttribute(w.Handle, Native.DWMWA_TEXT_COLOR, ref d, 4);
        w.CaptionSet = false;
    }

    private void Undecorate(ManagedWindow w)
    {
        var h = w.Handle;
        if (Native.IsWindow(h))
        {
            if (w.CaptionSet) ResetCaption(w);
            if (w.WeMadeLayered)
            {
                Native.SetLayeredWindowAttributes(h, 0, 255, Native.LWA_ALPHA);
                Native.SetWindowLongPtr(h, Native.GWL_EXSTYLE, new IntPtr(Native.ExStyle(h) & ~Native.WS_EX_LAYERED));
            }
            if (w.BorderSet)
            {
                uint c = Native.DWMWA_COLOR_DEFAULT;
                Native.DwmSetWindowAttribute(h, Native.DWMWA_BORDER_COLOR, ref c, 4);
            }
        }
        w.WeMadeLayered = false; w.BorderSet = false; w.Alpha = 255; w.BorderFocused = null;
        Forget(SafetyState.Current.Layered, h);
        Forget(SafetyState.Current.Bordered, h);
    }

    private static void Remember(List<long> list, IntPtr h)
    {
        if (!list.Contains(h.ToInt64())) { list.Add(h.ToInt64()); SafetyState.Changed(); }
    }

    private static void Forget(List<long> list, IntPtr h)
    {
        if (list.Remove(h.ToInt64())) SafetyState.Changed();
    }

    private void Hide(ManagedWindow w)
    {
        if (!_hiddenByUs.Add(w.Handle)) return;
        Remember(SafetyState.Current.Hidden, w.Handle);
        _anim.Cancel(w.Handle);
        // un jeu est reduit plutot que cache (DirectX supporte mal d'etre cache)
        Native.ShowWindowAsync(w.Handle, w.Game ? Native.SW_SHOWMINNOACTIVE : Native.SW_HIDE);
    }

    private void Show(ManagedWindow w)
    {
        if (!_hiddenByUs.Remove(w.Handle)) return;
        Forget(SafetyState.Current.Hidden, w.Handle);
        Native.ShowWindowAsync(w.Handle, w.Game ? Native.SW_RESTORE : Native.SW_SHOWNA);
    }

    private void FocusWindow(ManagedWindow? w)
    {
        if (w == null)
        {
            Native.ForceForeground(Native.FindWindow("Progman", null));
            return;
        }
        Native.ForceForeground(w.Handle);
    }

    // ------------------------------------------------------------------ commandes

    public int ActiveWorkspaceId => CurrentMonitor()?.Active?.Id ?? 1;

    public void GoTo(int id, ManagedWindow? focus = null)
    {
        if (id < 1 || id > Workspaces.Count) return;
        var target = Workspaces[id - 1];
        var mon = target.Monitor ?? CurrentMonitor();
        if (mon == null) return;
        if (mon.Special != null) HideSpecial(mon);
        if (mon.Active != target)
        {
            var old = mon.Active;
            bool slide = _anim.Enabled && old != null && _cfg.WindowManager.Animations;
            // glissement horizontal comme Hyprland : le nouveau bureau arrive du cote de son numero
            int dir = old != null && target.Id < old.Id ? -1 : 1;
            int shift = mon.Bounds.Width * dir;
            foreach (var w in target.Windows)
            {
                if (slide && w.LastTarget is { } lt && !w.Floating)
                {
                    var vr = Native.VisibleRect(w.Handle);
                    Native.GetWindowRect(w.Handle, out var wr0);
                    int dl = vr.Left - wr0.Left, dt = vr.Top - wr0.Top, dr = wr0.Right - vr.Right, db = wr0.Bottom - vr.Bottom;
                    var off = new Native.RECT(lt.Left - dl + shift, lt.Top - dt, lt.Right + dr + shift, lt.Bottom + db);
                    _anim.MoveTo(w.Handle, off, off, false);
                }
                Show(w);
            }
            if (old != null)
            {
                foreach (var w in old.Windows)
                {
                    if (slide && !w.Floating && Native.IsWindowVisible(w.Handle))
                    {
                        Native.GetWindowRect(w.Handle, out var wr);
                        var to = new Native.RECT(wr.Left - shift, wr.Top, wr.Right - shift, wr.Bottom);
                        var ww = w;
                        _anim.MoveTo(w.Handle, wr, to, true, WindowAnimator.Kind.Move, done: () =>
                        {
                            // revenu entre-temps ? on ne cache pas
                            if (ww.Workspace?.IsVisible == true) return;
                            Hide(ww);
                            if (ww.LastTarget is { } back) { Native.GetWindowRect(ww.Handle, out var cur); Place(ww, back, false, true); }
                        });
                    }
                    else Hide(w);
                }
                old.Monitor = null;
            }
            mon.Active = target;
            target.Monitor = mon;
            Layout(target, mon);
            FullscreenChanged?.Invoke(mon);
        }
        var f = focus ?? target.Focused ?? target.Windows.FirstOrDefault();
        FocusWindow(f);
        if (f == null) Focused = null;
        Changed?.Invoke();
    }

    public void Cycle(int delta)
    {
        int id = ActiveWorkspaceId - 1;
        GoTo(((id + delta) % 10 + 10) % 10 + 1);
    }

    public void MoveFocusedTo(int id, bool follow)
    {
        var w = Focused;
        if (w?.Workspace == null || id < 1 || id > Workspaces.Count || w.Workspace.Id == id) return;
        var from = w.Workspace;
        Transfer(w, Workspaces[id - 1]);
        if (follow) GoTo(id, focus: w);
        else
        {
            Focused = null;
            FocusWindow(from.Focused);
        }
        RequestRetile();
        Changed?.Invoke();
    }

    public void CloseFocused()
    {
        var h = Focused?.Handle ?? Native.GetForegroundWindow();
        if (h != IntPtr.Zero && Native.ProcessId(h) != _myPid) Native.PostMessage(h, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    public void ToggleFloat()
    {
        var w = Focused;
        if (w?.Workspace?.Monitor is not { } mon) return;
        w.Floating = !w.Floating;
        if (w.Floating)
        {
            var a = mon.TileArea;
            int cw = (int)(a.Width * 0.6), ch = (int)(a.Height * 0.65);
            var r = new Native.RECT(a.Left + (a.Width - cw) / 2, a.Top + (a.Height - ch) / 2, 0, 0);
            r.Right = r.Left + cw; r.Bottom = r.Top + ch;
            Place(w, r, animate: true, adjustFrame: true);
            Native.SetWindowPos(w.Handle, Native.HWND_TOP, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }
        RequestRetile();
    }

    public void ToggleFullscreen()
    {
        var w = Focused;
        if (w?.Workspace?.Monitor is not { } mon) return;
        var ws = w.Workspace;
        ws.Fullscreen = ws.Fullscreen == w ? null : w;
        if (ws.Fullscreen == w)
            Native.SetWindowPos(w.Handle, Native.HWND_TOP, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE);
        Decorate(w);
        Layout(ws, mon);
        FullscreenChanged?.Invoke(mon);
    }

    /// <summary>Agrandir la fenetre active dans la zone du bureau (la barre et le cadre restent), comme "fullscreen 1" de Hyprland.</summary>
    public void ToggleMaximize()
    {
        var w = Focused;
        if (w?.Workspace?.Monitor is not { } mon || w.Floating) return;
        var ws = w.Workspace;
        ws.Maximized = ws.Maximized == w ? null : w;
        Layout(ws, mon);
    }

    public bool IsWmFullscreen(MonitorState mon) => mon.Active?.Fullscreen != null;

    public void ToggleLayout()
    {
        if (CurrentMonitor()?.Active is not { } ws) return;
        ws.Layout = ws.Layout == "master" ? "dwindle" : "master";
        RequestRetile();
        Changed?.Invoke();
    }

    public void AdjustRatio(double delta)
    {
        if (CurrentMonitor()?.Active is not { } ws) return;
        if (ws.Layout != "master" && Focused is { } f && f.Workspace == ws) Dwindle.Resize(ws, f, delta);
        else ws.Ratio = Math.Clamp(ws.Ratio + delta, 0.15, 0.85);
        RequestRetile();
    }

    private ManagedWindow? Neighbor(ManagedWindow from, string dir)
    {
        var ws = from.Workspace;
        if (ws == null) return null;
        var f = from.LastTarget ?? Native.VisibleRect(from.Handle);
        var (fx, fy) = f.Center;
        ManagedWindow? best = null;
        double bestScore = double.MaxValue;
        foreach (var w in ws.Tiled)
        {
            if (w == from) continue;
            var r = w.LastTarget ?? Native.VisibleRect(w.Handle);
            var (x, y) = r.Center;
            double main, side;
            switch (dir)
            {
                case "left": if (r.Right > f.Left + 2) continue; main = fx - x; side = Math.Abs(fy - y); break;
                case "right": if (r.Left < f.Right - 2) continue; main = x - fx; side = Math.Abs(fy - y); break;
                case "up": if (r.Bottom > f.Top + 2) continue; main = fy - y; side = Math.Abs(fx - x); break;
                case "down": if (r.Top < f.Bottom - 2) continue; main = y - fy; side = Math.Abs(fx - x); break;
                default: continue;
            }
            double score = main + side * 2;
            if (score < bestScore) { bestScore = score; best = w; }
        }
        return best;
    }

    public void FocusDirection(string dir)
    {
        var from = Focused;
        if (from == null) { FocusWindow(CurrentMonitor()?.Active?.Windows.FirstOrDefault()); return; }
        var n = Neighbor(from, dir);
        if (n != null) FocusWindow(n);
    }

    public void MoveDirection(string dir)
    {
        var from = Focused;
        if (from?.Workspace == null || from.Floating) return;
        var n = Neighbor(from, dir);
        if (n == null) return;
        Swap(from.Workspace, from, n);
    }

    private void Swap(Workspace ws, ManagedWindow a, ManagedWindow b)
    {
        int i = ws.Windows.IndexOf(a), j = ws.Windows.IndexOf(b);
        if (i < 0 || j < 0) return;
        (ws.Windows[i], ws.Windows[j]) = (ws.Windows[j], ws.Windows[i]);
        Dwindle.Swap(ws, a, b);
        RequestRetile();
    }

    private void OnDragEnd(IntPtr h)
    {
        if (!_windows.TryGetValue(h, out var w) || w.Workspace == null) return;
        Native.GetWindowRect(h, out var now);
        bool resized = Math.Abs(now.Width - _dragStart.Width) > 4 || Math.Abs(now.Height - _dragStart.Height) > 4;
        if (w.Floating) return;
        Native.GetCursorPos(out var p);
        var targetMon = Monitors.FirstOrDefault(m => m.Bounds.Contains(p.X, p.Y));

        if (!resized && targetMon != null && targetMon != w.Workspace.Monitor && targetMon.Active != null)
        {
            // Deplacee sur un autre ecran : elle rejoint le bureau affiche la-bas.
            w.Workspace.Windows.Remove(w);
            targetMon.Active.Windows.Add(w);
            w.Workspace = targetMon.Active;
        }
        else if (!resized)
        {
            var other = w.Workspace.Tiled.FirstOrDefault(o => o != w && o.LastTarget is { } r && r.Contains(p.X, p.Y));
            if (other != null) Swap(w.Workspace, w, other);
        }
        else
        {
            var tiles = w.Workspace.Tiled.ToList();
            if (tiles.Count >= 2 && tiles[0] == w && w.Workspace.Monitor is { } mon)
            {
                var area = mon.TileArea.Deflate(_cfg.WindowManager.GapsOut);
                w.Workspace.Ratio = area.Width >= area.Height
                    ? Math.Clamp((double)Native.VisibleRect(h).Width / area.Width, 0.15, 0.85)
                    : Math.Clamp((double)Native.VisibleRect(h).Height / area.Height, 0.15, 0.85);
            }
        }
        RequestRetile();
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ bureaux speciaux

    private Workspace Special(string name)
    {
        name = string.IsNullOrWhiteSpace(name) ? "magic" : name.Trim().ToLowerInvariant();
        if (!_specials.TryGetValue(name, out var ws))
            _specials[name] = ws = new Workspace(100 + _specials.Count, "dwindle", 0.5, name);
        return ws;
    }

    private SpecialConfig? SpecialConfigOf(string name)
        => _cfg.WindowManager.Specials.FirstOrDefault(kv => kv.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;

    private Workspace? SpecialFor(string process, string cls, string title)
    {
        foreach (var (name, sc) in _cfg.WindowManager.Specials)
            if (sc.Rules.Count > 0 && WindowRules.Matches(sc.Rules, process, cls, title)) return Special(name);
        return null;
    }

    /// <summary>Deplace une fenetre vers un autre bureau (normal ou special).</summary>
    // ------------------------------------------------------------------ memoire des bureaux (redemarrage du shell)

    private readonly Dictionary<long, (string Ws, string Proc)>? _restore;
    private readonly DispatcherTimer _placementSave = new() { Interval = TimeSpan.FromSeconds(1) };
    private static string PlacementFile => System.IO.Path.Combine(Paths.DataDir, "placements.json");

    private static Dictionary<long, (string Ws, string Proc)>? LoadPlacements()
    {
        try
        {
            var f = new System.IO.FileInfo(PlacementFile);
            // plus vieux qu'une journee : les fenetres ne sont plus les memes (redemarrage de Windows)
            if (!f.Exists || DateTime.Now - f.LastWriteTime > TimeSpan.FromHours(24)) return null;
            var raw = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string[]>>(System.IO.File.ReadAllText(f.FullName));
            if (raw == null) return null;
            var d = new Dictionary<long, (string, string)>();
            foreach (var (k, v) in raw)
                if (long.TryParse(k, out long hw) && v.Length == 2) d[hw] = (v[0], v[1]);
            return d;
        }
        catch { return null; }
    }

    private void SavePlacements()
    {
        try
        {
            var d = new Dictionary<string, string[]>();
            foreach (var w in _windows.Values)
                if (w.Workspace != null)
                    d[w.Handle.ToInt64().ToString()] = [w.Workspace.IsSpecial ? "special:" + w.Workspace.Special : w.Workspace.Id.ToString(), w.Process];
            System.IO.Directory.CreateDirectory(Paths.DataDir);
            System.IO.File.WriteAllText(PlacementFile, System.Text.Json.JsonSerializer.Serialize(d));
        }
        catch (Exception ex) { Log.Error("Memoire des bureaux", ex); }
    }

    private void Transfer(ManagedWindow w, Workspace to)
    {
        var from = w.Workspace;
        if (from == to) return;
        if (from != null)
        {
            from.Windows.Remove(w);
            if (from.Focused == w) from.Focused = from.Windows.LastOrDefault();
            if (from.Fullscreen == w) from.Fullscreen = null;
        }
        to.Windows.Add(w);
        to.Focused = w;
        w.Workspace = to;
        if (to.IsVisible) Show(w); else Hide(w);
    }

    public string? ActiveSpecial => CurrentMonitor()?.Special?.Special;

    public void ToggleSpecial(string name)
    {
        var mon = CurrentMonitor();
        if (mon == null) return;
        var sp = Special(name);
        if (mon.Special == sp)
        {
            HideSpecial(mon);
            FocusWindow(mon.Active?.Focused ?? mon.Active?.Windows.FirstOrDefault());
        }
        else
        {
            ShowSpecial(sp, mon);
            if (sp.Windows.Count == 0 && SpecialConfigOf(sp.Special!) is { Exec.Length: > 0 } sc)
                WenexaShell.Services.Launch.Run(sc.Exec);
        }
        Changed?.Invoke();
    }

    private void ShowSpecial(Workspace sp, MonitorState mon)
    {
        if (sp.Monitor != null && sp.Monitor != mon) HideSpecial(sp.Monitor);
        if (mon.Special != null && mon.Special != sp) HideSpecial(mon);
        mon.Special = sp;
        sp.Monitor = mon;
        bool slide = _anim.Enabled;
        int up = mon.Bounds.Height * 15 / 100;
        foreach (var w in sp.Windows)
        {
            // "slidefadevert 15%" de Caelestia : descend de 15 % en fondu
            if (slide && w.LastTarget is { } lt)
            {
                var vr = Native.VisibleRect(w.Handle);
                Native.GetWindowRect(w.Handle, out var wr0);
                int dl = vr.Left - wr0.Left, dt = vr.Top - wr0.Top, dr = wr0.Right - vr.Right, db = wr0.Bottom - vr.Bottom;
                var raw = new Native.RECT(lt.Left - dl, lt.Top - dt, lt.Right + dr, lt.Bottom + db);
                var off = new Native.RECT(raw.Left, raw.Top - up, raw.Right, raw.Bottom - up);
                bool fade = PrepareFade(w);
                byte final = TargetAlpha(w);
                var ww = w;
                _anim.MoveTo(w.Handle, off, off, false);
                if (fade) Native.SetLayeredWindowAttributes(w.Handle, 0, 0, Native.LWA_ALPHA);
                Show(w);
                _anim.MoveTo(w.Handle, off, raw, true, WindowAnimator.Kind.In, fade ? (byte)0 : null, fade ? final : null,
                    () => { if (fade) { ww.Alpha = 0; Decorate(ww); } }, 1.2);
            }
            else Show(w);
            Native.SetWindowPos(w.Handle, Native.HWND_TOP, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }
        if (_cfg.WindowManager.DimSpecial)
        {
            _dim ??= CreateDim();
            _dim.ShowOn(mon.Bounds, sp.Windows.Select(x => x.Handle).ToList());
        }
        Layout(sp, mon);
        if ((sp.Focused ?? sp.Windows.FirstOrDefault()) is { } f) FocusWindow(f);
        Changed?.Invoke();
    }

    private void HideSpecial(MonitorState mon)
    {
        var sp = mon.Special;
        if (sp == null) return;
        mon.Special = null;
        sp.Monitor = null;
        _dim?.HideDim();
        int up = mon.Bounds.Height * 15 / 100;
        foreach (var w in sp.Windows)
        {
            if (_anim.Enabled && Native.IsWindowVisible(w.Handle) && PrepareFade(w))
            {
                Native.GetWindowRect(w.Handle, out var wr);
                var to = new Native.RECT(wr.Left, wr.Top - up, wr.Right, wr.Bottom - up);
                var ww = w;
                _anim.MoveTo(w.Handle, wr, to, true, WindowAnimator.Kind.Out, ww.Alpha, 0, () =>
                {
                    if (ww.Workspace?.IsVisible == true) return;
                    Hide(ww);
                    Native.SetWindowPos(ww.Handle, IntPtr.Zero, wr.Left, wr.Top, wr.Width, wr.Height, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
                    ww.Alpha = 0; Decorate(ww);
                }, 0.7);
            }
            else Hide(w);
        }
        Changed?.Invoke();
    }

    /// <summary>Envoie la fenetre active sur un bureau special (ou la ramene si elle y est deja).</summary>
    public void MoveFocusedToSpecial(string name)
    {
        var w = Focused;
        var mon = CurrentMonitor();
        if (w?.Workspace == null || mon?.Active == null) return;
        var sp = Special(name);
        if (w.Workspace == sp) { Transfer(w, mon.Active); FocusWindow(w); }
        else { Transfer(w, sp); if (!sp.IsVisible) FocusWindow(mon.Active.Focused); }
        RequestRetile();
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ souris facon Hyprland

    private ManagedWindow? _md;
    private bool _mdResize;
    private Native.POINT _mdStart;
    private Native.RECT _mdRect;
    private double _mdRatio;

    /// <summary>Win + clic : commence a deplacer (ou redimensionner) la fenetre sous la souris.</summary>
    public void MouseBegin(int x, int y, bool resize)
    {
        var pt = new Native.POINT { X = x, Y = y };
        var root = Native.GetAncestor(Native.WindowFromPoint(pt), Native.GA_ROOT);
        if (!_windows.TryGetValue(root, out var w)) { _md = null; return; }
        _md = w;
        _mdResize = resize;
        _mdStart = pt;
        _anim.Cancel(w.Handle);
        if (Native.IsZoomed(w.Handle)) Native.ShowWindow(w.Handle, Native.SW_RESTORE);
        Native.GetWindowRect(w.Handle, out _mdRect);
        _mdRatio = w.Workspace?.Ratio ?? 0.5;
        (_mdNode, _mdSign) = w.Workspace != null && w.Workspace.Layout != "master" ? Dwindle.Parent(w.Workspace, w) : (null, 1);
        if (_mdNode != null) _mdRatio = _mdNode.Ratio;
        FocusWindow(w);
        Native.SetWindowPos(w.Handle, Native.HWND_TOP, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    public void MouseDrag(int x, int y)
    {
        var w = _md;
        if (w == null || !Native.IsWindow(w.Handle)) return;
        int dx = x - _mdStart.X, dy = y - _mdStart.Y;
        const uint f = Native.SWP_NOACTIVATE | Native.SWP_ASYNCWINDOWPOS | Native.SWP_NOZORDER;
        if (!_mdResize)
            Native.SetWindowPos(w.Handle, IntPtr.Zero, _mdRect.Left + dx, _mdRect.Top + dy, 0, 0, f | Native.SWP_NOSIZE);
        else if (w.Floating || w.Workspace?.Monitor == null)
            Native.SetWindowPos(w.Handle, IntPtr.Zero, 0, 0, Math.Max(240, _mdRect.Width + dx), Math.Max(140, _mdRect.Height + dy), f | Native.SWP_NOMOVE);
        else
        {
            var ws = w.Workspace!;
            var mon = ws.Monitor!;
            var area = AreaFor(ws, mon);
            var tiles = ws.Tiled.ToList();
            if (_mdNode != null)
            {
                double d = _mdNode.SideBySide ? dx / (double)area.Width : dy / (double)area.Height;
                _mdNode.Ratio = Math.Clamp(_mdRatio + _mdSign * d * 1.6, 0.15, 0.85);
            }
            else
            {
                double sign = tiles.IndexOf(w) == 0 ? 1 : -1;
                double delta = area.Width >= area.Height ? dx / (double)area.Width : dy / (double)area.Height;
                ws.Ratio = Math.Clamp(_mdRatio + sign * delta, 0.15, 0.85);
            }
            bool anim = _anim.Enabled;
            _anim.Enabled = false;
            Layout(ws, mon);
            _anim.Enabled = anim;
        }
    }

    public void MouseEnd(int x, int y)
    {
        var w = _md;
        _md = null;
        if (w?.Workspace == null) return;
        if (!_mdResize && !w.Floating)
        {
            var targetMon = Monitors.FirstOrDefault(m => m.Bounds.Contains(x, y));
            if (targetMon?.Active != null && targetMon != w.Workspace.Monitor && !w.Workspace.IsSpecial) Transfer(w, targetMon.Active);
            else if (w.Workspace.Tiled.FirstOrDefault(o => o != w && o.LastTarget is { } r && r.Contains(x, y)) is { } other) Swap(w.Workspace, w, other);
            w.LastTarget = null;
        }
        RequestRetile();
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ divers

    /// <summary>Centre la fenetre active (et la rend flottante), comme "centerwindow" de Hyprland.</summary>
    public void CenterFocused()
    {
        var w = Focused;
        if (w?.Workspace?.Monitor is not { } mon) return;
        if (!w.Floating) { ToggleFloat(); return; }
        var a = AreaFor(w.Workspace, mon);
        var vr = Native.VisibleRect(w.Handle);
        int cw = Math.Min(vr.Width, a.Width), ch = Math.Min(vr.Height, a.Height);
        int x = a.Left + (a.Width - cw) / 2, y = a.Top + (a.Height - ch) / 2;
        Place(w, new Native.RECT(x, y, x + cw, y + ch), animate: true, adjustFrame: true);
    }

    public IEnumerable<ManagedWindow> AllWindows => _windows.Values;

    /// <summary>Affiche le bureau d'une fenetre et lui donne le focus (barre de favoris).</summary>
    public void Activate(ManagedWindow w)
    {
        if (w.Workspace is { } ws && !ws.IsVisible)
        {
            if (ws.IsSpecial) { if (CurrentMonitor() is { } m) ShowSpecial(ws, m); }
            else GoTo(ws.Id, focus: w);
        }
        if (Native.IsIconic(w.Handle)) Native.ShowWindow(w.Handle, Native.SW_RESTORE);
        FocusWindow(w);
    }

    /// <summary>Rend toutes les fenetres et retire les effets (quand on quitte).</summary>
    public void Dispose()
    {
        _sizeCheck.Stop();
        foreach (var hk in _hooks) Native.UnhookWinEvent(hk);
        _hooks.Clear();
        foreach (var h in _hiddenByUs.ToList()) Native.ShowWindowAsync(h, Native.SW_SHOWNA);
        _hiddenByUs.Clear();
        SafetyState.Current.Hidden.Clear();
        foreach (var w in _windows.Values) Undecorate(w);
        _windows.Clear();
        SafetyState.Changed();
        SafetyState.Flush();
    }
}
