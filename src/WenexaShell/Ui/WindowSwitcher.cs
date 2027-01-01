using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using WenexaShell.Core;
using WenexaShell.Services;
using WenexaShell.Wm;

namespace WenexaShell.Ui;

/// <summary>
/// Alt+Tab du shell, facon Material 3 : les fenetres de TOUS les bureaux (normaux et speciaux), de la plus recente
/// a la plus ancienne, avec apercu en direct (miniatures DWM) quand la fenetre est visible, sinon sa grande icone.
/// Valider emmene sur le bureau de la fenetre et lui donne le focus.
/// Tab / Maj+Tab / fleches / molette : parcourir. Relacher Alt ou Entree : valider. Echap : annuler.
/// Suppr ou clic molette : fermer la fenetre choisie. Clic : valider.
/// Un Alt+Tab rapide (moins de 120 ms) bascule directement, sans afficher le selecteur.
/// </summary>
public sealed class WindowSwitcher : ShellWindow, IDisposable
{
    // Dimensions en DIP
    private const double M = 26;        // marge autour du panneau (ombre)
    private const double Pad = 14, Gap = 10, CardW = 232, CardH = 196;
    private const double BoxX = 8, BoxY = 8, BoxW = 216, BoxH = 128;
    private const double FooterH = 34;
    private const int VK_MENU = 0x12;

    private readonly WindowManager _wm;
    private readonly KeyboardHook _keys;
    private readonly WindowMru _mru;

    private readonly Grid _root = new();
    private readonly Border _panel = new();
    private readonly Canvas _canvas = new();
    private readonly Border _highlight = new();
    private readonly TextBlock _footer;
    private readonly ScaleTransform _zoom = new(1, 1);
    private readonly DispatcherTimer _delay, _altWatch, _fade;
    private readonly List<PreviewHost> _pool = new();
    private readonly List<Card> _cards = new();

    private List<Entry> _items = new();
    private int _sel, _cols = 1;
    private bool _session, _sticky, _shown, _mouseArmed, _disposed;
    private Point? _mouseStart;
    private int _pxLeft, _pxTop;
    private double _scale = 1;
    private DateTime _fadeStart;

    // instantanes lus par le fil du crochet clavier
    private volatile HashSet<IntPtr> _games = new(), _managed = new();

    private sealed class Entry
    {
        public required IntPtr Handle { get; init; }
        public ManagedWindow? W { get; init; }
        public string Process { get; init; } = "";
        public string? Exe { get; init; }
    }

    private sealed class Card
    {
        public required Entry E { get; init; }
        public required Rect Rect { get; init; }
        public required TextBlock Title { get; init; }
        public required TextBlock App { get; init; }
        public bool Live { get; init; }
        public string FullTitle { get; init; } = "";
    }

    /// <summary>
    /// Option windowManager.altTab (vrai par defaut). Lue par reflexion tant que la propriete n'existe pas dans Config.cs.
    /// Lue aussi depuis le fil du crochet (simple lecture de proprietes).
    /// </summary>
    public static bool Enabled
    {
        get
        {
            var wm = App.Config?.WindowManager;
            if (wm == null || !wm.Enabled) return false;
            return wm.AltTab;
        }
    }

    public WindowSwitcher(WindowManager wm, KeyboardHook keys)
    {
        _wm = wm;
        _keys = keys;
        _mru = new WindowMru(wm);
        Title = "WenexaShell fenetres";

        _panel.SetResourceReference(Border.BackgroundProperty, "Surface");
        _panel.CornerRadius = new CornerRadius(Math.Max(16, App.Config.Appearance.Rounding));
        _panel.Padding = new Thickness(Pad, Pad, Pad, 0);
        _panel.Margin = new Thickness(M);
        _panel.Effect = new DropShadowEffect { BlurRadius = 26, ShadowDepth = 0, Opacity = 0.5, Color = Colors.Black };

        _highlight.CornerRadius = new CornerRadius(16);
        _highlight.BorderThickness = new Thickness(2);
        _highlight.Width = CardW;
        _highlight.Height = CardH;
        _highlight.SetResourceReference(Border.BackgroundProperty, "PrimaryContainer");
        _highlight.SetResourceReference(Border.BorderBrushProperty, "Primary");

        _footer = Kit.Text("", 13, "OnSurface", FontWeights.SemiBold);
        _footer.HorizontalAlignment = HorizontalAlignment.Center;
        _footer.VerticalAlignment = VerticalAlignment.Center;
        _footer.Margin = new Thickness(8, 0, 8, 0);

        var inner = new Grid();
        inner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(FooterH) });
        inner.Children.Add(_canvas);
        Grid.SetRow(_footer, 1);
        inner.Children.Add(_footer);
        _panel.Child = inner;

        _root.Children.Add(_panel);
        _root.RenderTransform = _zoom;
        _root.RenderTransformOrigin = new Point(0.5, 0.5);
        _root.Opacity = 0;
        Content = _root;

        _root.MouseMove += (_, e) =>
        {
            var p = e.GetPosition(this);
            if (_mouseStart is not { } s) _mouseStart = p;
            else if ((p - s).Length > 4) _mouseArmed = true;
        };

        _delay = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(120) };
        _delay.Tick += (_, _) => { _delay.Stop(); if (_session && !_shown) ShowOverlay(); };
        _altWatch = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(60) };
        _altWatch.Tick += (_, _) =>
        {
            // filet de securite : relachement d'Alt jamais recu (ecran securise, etc.)
            if (_session && !_sticky && (Native.GetAsyncKeyState(VK_MENU) & 0x8000) == 0) Commit();
        };
        _fade = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
        _fade.Tick += (_, _) => FadeStep();

        _wm.Changed += OnWmChanged;
        OnWmChanged();

        _keys.SwitcherAllowed = AllowedOnHook;
        _keys.Switcher = ev => Dispatcher.BeginInvoke(() => OnHookEvent(ev), DispatcherPriority.Input);
    }

    /// <summary>Vrai pendant une session du selecteur (Alt tenu ou ouvert par commande).</summary>
    public bool IsSwitching => _session;

    // ------------------------------------------------------------------ entrees

    /// <summary>Commandes switcher.next / switcher.prev : ouvre le selecteur sans Alt (ou avance s'il est deja ouvert).</summary>
    public void Command(string dir)
    {
        if (_disposed) return;
        bool prev = dir.Trim().Equals("prev", StringComparison.OrdinalIgnoreCase);
        if (_session) { Move(prev ? -1 : 1); return; }
        if (App.Config?.WindowManager.Enabled == false) return;
        _keys.BeginStickySwitcher();
        Begin(prev, sticky: true);
    }

    private void OnHookEvent(string ev)
    {
        if (_disposed) return;
        try
        {
            switch (ev)
            {
                case "open": Begin(false, sticky: false); break;
                case "openprev": Begin(true, sticky: false); break;
                case "next" or "right": Move(1); break;
                case "prev" or "left": Move(-1); break;
                case "up": MoveRow(-1); break;
                case "down": MoveRow(1); break;
                case "commit": Commit(); break;
                case "cancel": Cancel(); break;
                case "close": CloseSelected(); break;
                case "mouse": OutsideClick(); break;
            }
        }
        catch (Exception ex) { Log.Error("Selecteur de fenetres", ex); Cancel(); }
    }

    /// <summary>Fil du crochet : faux = on laisse l'Alt+Tab de Windows (jeu, plein ecran exclusif, option coupee).</summary>
    private bool AllowedOnHook(IntPtr fg)
    {
        if (_disposed || !Enabled) return false;
        if (fg == IntPtr.Zero) return true;
        var root = Native.GetAncestor(fg, Native.GA_ROOT);
        if (root != IntPtr.Zero) fg = root;
        if (_games.Contains(fg)) return false;
        if (SHQueryUserNotificationState(out int q) == 0 && q == 3 /* QUNS_RUNNING_D3D_FULL_SCREEN */) return false;
        if (!_managed.Contains(fg) && CoversMonitor(fg)) return false; // plein ecran hors gestionnaire : sans doute un jeu
        return true;
    }

    private static bool CoversMonitor(IntPtr h)
    {
        if (!Native.IsWindowVisible(h) || Native.IsIconic(h)) return false;
        if (Native.ProcessId(h) == (uint)Environment.ProcessId) return false;
        string cls = Native.ClassName(h);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd") return false;
        var hm = Native.MonitorFromWindow(h, Native.MONITOR_DEFAULTTONEAREST);
        var mi = new Native.MONITORINFOEX { cbSize = Marshal.SizeOf<Native.MONITORINFOEX>() };
        if (!Native.GetMonitorInfo(hm, ref mi)) return false;
        Native.GetWindowRect(h, out var r);
        var m = mi.rcMonitor;
        return r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
    }

    private void OnWmChanged()
    {
        var games = new HashSet<IntPtr>();
        var managed = new HashSet<IntPtr>();
        foreach (var w in _wm.AllWindows)
        {
            managed.Add(w.Handle);
            if (w.Game) games.Add(w.Handle);
        }
        _games = games;
        _managed = managed;

        // une fenetre s'est fermee pendant que le selecteur est ouvert
        if (_session && _items.Any(i => !Native.IsWindow(i.Handle)))
        {
            var cur = _sel >= 0 && _sel < _items.Count ? _items[_sel].Handle : IntPtr.Zero;
            _items = _items.Where(i => Native.IsWindow(i.Handle)).ToList();
            if (_items.Count == 0) { End(); return; }
            int idx = _items.FindIndex(i => i.Handle == cur);
            _sel = idx >= 0 ? idx : Math.Min(_sel, _items.Count - 1);
            if (_shown) Relayout();
        }
    }

    // ------------------------------------------------------------------ session

    private void Begin(bool reverse, bool sticky)
    {
        if (_session) { Move(reverse ? -1 : 1); return; }
        var items = Collect();
        if (items.Count == 0) { _keys.EndSwitcher(); return; }

        _items = items;
        _session = true;
        _sticky = sticky;
        _mouseArmed = false;
        _mouseStart = null;

        var fg = Native.GetForegroundWindow();
        var fgRoot = Native.GetAncestor(fg, Native.GA_ROOT);
        bool firstIsFg = items[0].Handle == fg || items[0].Handle == fgRoot;
        int n = items.Count;
        _sel = n == 1 ? 0 : reverse ? n - 1 : firstIsFg ? 1 : 0;

        if (sticky) ShowOverlay();
        else
        {
            _delay.Stop();
            _delay.Start();
            _altWatch.Start();
        }
    }

    private void Move(int d)
    {
        if (!_session || _items.Count == 0) return;
        int n = _items.Count;
        _sel = ((_sel + d) % n + n) % n;
        UpdateSelection(true);
    }

    private void MoveRow(int d)
    {
        if (!_session || _items.Count == 0) return;
        int t = _sel + d * _cols;
        if (t < 0 || t >= _items.Count) return;
        _sel = t;
        UpdateSelection(true);
    }

    private void Commit()
    {
        if (!_session) return;
        var e = _sel >= 0 && _sel < _items.Count ? _items[_sel] : null;
        End();
        if (e == null || !Native.IsWindow(e.Handle)) return;
        try
        {
            if (e.W != null && _wm.AllWindows.Contains(e.W)) _wm.Activate(e.W);
            else Native.ForceForeground(e.Handle); // fenetre hors gestionnaire (restauree si reduite)
        }
        catch (Exception ex) { Log.Error("Alt+Tab : activation", ex); }
    }

    private void Cancel()
    {
        if (!_session) { _keys.EndSwitcher(); return; }
        End();
    }

    private void End()
    {
        _session = false;
        _delay.Stop();
        _altWatch.Stop();
        _keys.EndSwitcher();
        HideOverlay();
    }

    private void CloseSelected()
    {
        if (!_session || _sel < 0 || _sel >= _items.Count) return;
        var e = _items[_sel];
        Native.PostMessage(e.Handle, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        _items.RemoveAt(_sel);
        if (_items.Count == 0) { End(); return; }
        _sel = Math.Min(_sel, _items.Count - 1);
        if (_shown) Relayout();
    }

    private void OutsideClick()
    {
        if (!_session) return;
        if (_shown && Native.GetCursorPos(out var p) && Native.GetWindowRect(Handle, out var r) && r.Contains(p.X, p.Y)) return;
        Cancel();
    }

    // ------------------------------------------------------------------ liste des fenetres

    private List<Entry> Collect()
    {
        var list = new List<Entry>();
        var seen = new HashSet<IntPtr>();
        foreach (var w in _mru.Ordered())
        {
            if (!seen.Add(w.Handle)) continue;
            list.Add(new Entry { Handle = w.Handle, W = w, Process = w.Process, Exe = w.ExePath });
        }

        // fenetres que le gestionnaire ne gere pas (dialogues, applis exclues...) : comme l'Alt+Tab de Windows
        var extra = new List<IntPtr>();
        Native.EnumWindows((h, _) => { if (!seen.Contains(h) && AltTabEligible(h)) extra.Add(h); return true; }, IntPtr.Zero);
        var fg = Native.GetAncestor(Native.GetForegroundWindow(), Native.GA_ROOT);
        foreach (var h in extra)
        {
            var (name, path) = WindowRules.ProcessOf(Native.ProcessId(h));
            var entry = new Entry { Handle = h, Process = name, Exe = path };
            if (h == fg) list.Insert(0, entry); else list.Add(entry);
        }
        return list;
    }

    private static bool AltTabEligible(IntPtr h)
    {
        if (!Native.IsWindowVisible(h) || Native.IsCloaked(h)) return false;
        long ex = Native.ExStyle(h);
        bool app = (ex & Native.WS_EX_APPWINDOW) != 0;
        if ((ex & Native.WS_EX_TOOLWINDOW) != 0 && !app) return false;
        if ((ex & Native.WS_EX_NOACTIVATE) != 0) return false;
        if (Native.GetWindow(h, Native.GW_OWNER) != IntPtr.Zero && !app) return false;
        if (Native.GetWindowTextLength(h) == 0) return false;
        uint pid = Native.ProcessId(h);
        if (pid == (uint)Environment.ProcessId) return false;
        if (WindowRules.IgnoredClasses.Contains(Native.ClassName(h))) return false;
        if (WindowRules.IgnoredProcesses.Contains(WindowRules.ProcessOf(pid).Name)) return false;
        if (!Native.IsIconic(h) && Native.GetWindowRect(h, out var r) && (r.Width < 40 || r.Height < 40)) return false;
        return true;
    }

    private static bool IsLive(IntPtr h) => Native.IsWindowVisible(h) && !Native.IsIconic(h) && !Native.IsCloaked(h);

    // ------------------------------------------------------------------ affichage

    private MonitorState? TargetMonitor()
    {
        MonitorState? mon = null;
        try { mon = _wm.CurrentMonitor(); } catch { }
        if (mon == null && Native.GetCursorPos(out var p)) mon = _wm.Monitors.FirstOrDefault(m => m.Bounds.Contains(p.X, p.Y));
        return mon ?? _wm.Monitors.FirstOrDefault();
    }

    private void ShowOverlay()
    {
        var mon = TargetMonitor();
        if (mon == null || _items.Count == 0) return;
        _scale = mon.Scale > 0 ? mon.Scale : 1;
        foreach (var ph in _pool) ph.Detach();
        _fade.Stop();

        var (cw, ch) = BuildCards(mon);
        double wDip = 2 * M + 2 * Pad + cw, hDip = 2 * M + Pad + ch + FooterH;
        int w = (int)Math.Round(wDip * _scale), h = (int)Math.Round(hDip * _scale);
        var b = mon.Bounds;
        _pxLeft = (b.Left + b.Right) / 2 - w / 2;
        _pxTop = (b.Top + b.Bottom) / 2 - h / 2;
        var rect = new Native.RECT(_pxLeft, _pxTop, _pxLeft + w, _pxTop + h);

        _shown = true;
        PlacePx(rect);
        if (!IsVisible) Show();
        PlacePx(rect);
        UpdateSelection(false);

        _root.BeginAnimation(OpacityProperty, null);
        _zoom.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _zoom.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        if (Motion.Scale <= 0)
        {
            _root.Opacity = 1; _zoom.ScaleX = _zoom.ScaleY = 1;
            ShowPreviews();
            return;
        }
        var dur = Motion.Ms(200);
        var fade = new DoubleAnimation(0, 1, Motion.Ms(150)) { EasingFunction = Motion.EmphasizedDecel };
        var grow = new DoubleAnimation(0.94, 1, dur) { EasingFunction = Motion.EmphasizedDecel };
        grow.Completed += (_, _) => { if (_shown && _session) ShowPreviews(); };
        _root.BeginAnimation(OpacityProperty, fade);
        _zoom.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        _zoom.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.94, 1, dur) { EasingFunction = Motion.EmphasizedDecel });
    }

    /// <summary>Reconstruit le selecteur deja affiche (fenetre fermee, etc.), sans animation d'entree.</summary>
    private void Relayout()
    {
        var mon = TargetMonitor();
        if (mon == null) return;
        foreach (var ph in _pool) ph.Detach();
        _fade.Stop();
        _scale = mon.Scale > 0 ? mon.Scale : 1;
        var (cw, ch) = BuildCards(mon);
        double wDip = 2 * M + 2 * Pad + cw, hDip = 2 * M + Pad + ch + FooterH;
        int w = (int)Math.Round(wDip * _scale), h = (int)Math.Round(hDip * _scale);
        var b = mon.Bounds;
        _pxLeft = (b.Left + b.Right) / 2 - w / 2;
        _pxTop = (b.Top + b.Bottom) / 2 - h / 2;
        PlacePx(new Native.RECT(_pxLeft, _pxTop, _pxLeft + w, _pxTop + h));
        UpdateSelection(false);
        _root.UpdateLayout();
        ShowPreviews();
    }

    private void HideOverlay()
    {
        _fade.Stop();
        foreach (var h in _pool) h.Detach();
        if (!_shown) return;
        _shown = false;
        if (Motion.Scale <= 0) { FinishHide(); return; }
        var fade = new DoubleAnimation(0, Motion.Ms(110)) { EasingFunction = Motion.EmphasizedAccel };
        fade.Completed += (_, _) => { if (!_shown) FinishHide(); };
        _root.BeginAnimation(OpacityProperty, fade);
        _zoom.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.97, Motion.Ms(110)) { EasingFunction = Motion.EmphasizedAccel });
        _zoom.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.97, Motion.Ms(110)) { EasingFunction = Motion.EmphasizedAccel });
    }

    private void FinishHide()
    {
        Hide();
        _canvas.Children.Clear();
        _cards.Clear();
    }

    /// <summary>Place les cartes (lignes centrees). Renvoie la taille du canevas en DIP.</summary>
    private (double W, double H) BuildCards(MonitorState mon)
    {
        _canvas.Children.Clear();
        _cards.Clear();
        double s = _scale;
        double maxW = mon.Bounds.Width / s * 0.92 - 2 * (M + Pad);
        double maxH = mon.Bounds.Height / s * 0.86 - 2 * M - Pad - FooterH;
        int n = _items.Count;
        _cols = Math.Clamp((int)Math.Floor((maxW + Gap) / (CardW + Gap)), 1, Math.Max(1, n));
        int maxRows = Math.Max(1, (int)Math.Floor((maxH + Gap) / (CardH + Gap)));
        if (n > _cols * maxRows)
        {
            // les plus anciennes ne tiennent pas : on garde la selection visible
            var keep = _items[_sel];
            _items = _items.Take(_cols * maxRows).ToList();
            if (!_items.Contains(keep)) _items[^1] = keep;
            _sel = _items.IndexOf(keep);
            n = _items.Count;
        }
        int rows = (n + _cols - 1) / _cols;
        double cw = _cols * CardW + (_cols - 1) * Gap;
        double ch = rows * CardH + (rows - 1) * Gap;
        _canvas.Width = cw;
        _canvas.Height = ch;

        var rects = new List<Rect>(n);
        for (int i = 0; i < n; i++)
        {
            int r = i / _cols, c = i % _cols;
            int inRow = Math.Min(_cols, n - r * _cols);
            double off = (cw - (inRow * CardW + (inRow - 1) * Gap)) / 2;
            rects.Add(new Rect(off + c * (CardW + Gap), r * (CardH + Gap), CardW, CardH));
        }

        // 1. fonds des cartes
        foreach (var rc in rects)
        {
            var slot = new Border { Width = CardW, Height = CardH, CornerRadius = new CornerRadius(16) };
            slot.SetResourceReference(Border.BackgroundProperty, "SurfaceContainer");
            Canvas.SetLeft(slot, rc.X); Canvas.SetTop(slot, rc.Y);
            _canvas.Children.Add(slot);
        }
        // 2. surbrillance (glisse d'une carte a l'autre)
        _canvas.Children.Add(_highlight);
        // 3. contenu
        for (int i = 0; i < n; i++)
        {
            var card = BuildCard(_items[i], rects[i], i);
            _cards.Add(card);
        }
        return (cw, ch);
    }

    private Card BuildCard(Entry e, Rect rc, int index)
    {
        var w = e.W;
        string title = w?.Title ?? Native.WindowTitle(e.Handle);
        string app = AppName(e, title);
        if (string.IsNullOrWhiteSpace(title)) title = app;
        bool live = IsLive(e.Handle);

        var grid = new Grid { Width = CardW, Height = CardH, Background = Brushes.Transparent, Cursor = Cursors.Hand };

        // apercu / grande icone
        var box = new Border
        {
            Width = BoxW, Height = BoxH, CornerRadius = new CornerRadius(12),
            Margin = new Thickness(BoxX, BoxY, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        };
        box.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh");
        box.Child = IconElement(e, live ? 40 : 68, live ? 0.6 : 1);
        grid.Children.Add(box);

        // ligne 1 : petite icone + titre
        var row1 = new DockPanel
        {
            Margin = new Thickness(BoxX + 2, BoxY + BoxH + 9, BoxX + 2, 0),
            VerticalAlignment = VerticalAlignment.Top, Height = 20, LastChildFill = true,
        };
        var small = IconElement(e, 18, 1);
        small.Margin = new Thickness(0, 0, 7, 0);
        DockPanel.SetDock(small, Dock.Left);
        row1.Children.Add(small);
        var titleText = Kit.Text(title, 13, "OnSurface", FontWeights.SemiBold);
        titleText.VerticalAlignment = VerticalAlignment.Center;
        row1.Children.Add(titleText);
        grid.Children.Add(row1);

        // ligne 2 : appli (+ etat) a gauche, bureau a droite
        var row2 = new DockPanel
        {
            Margin = new Thickness(BoxX + 2, BoxY + BoxH + 34, BoxX + 2, 0),
            VerticalAlignment = VerticalAlignment.Top, Height = 20, LastChildFill = true,
        };
        if (Badge(w) is { } badge)
        {
            DockPanel.SetDock(badge, Dock.Right);
            badge.Margin = new Thickness(6, 0, 0, 0);
            row2.Children.Add(badge);
        }
        string sub = app;
        if (Native.IsIconic(e.Handle)) sub += " · réduite";
        var appText = Kit.Text(sub, 11.5, "OnSurfaceVariant");
        appText.VerticalAlignment = VerticalAlignment.Center;
        row2.Children.Add(appText);
        grid.Children.Add(row2);

        grid.MouseEnter += (_, _) =>
        {
            if (_mouseArmed && _session && _sel != index && index < _items.Count) { _sel = index; UpdateSelection(true); }
        };
        grid.MouseLeftButtonUp += (_, ev) =>
        {
            ev.Handled = true;
            if (!_session || index >= _items.Count) return;
            _sel = index;
            Commit();
        };
        grid.MouseDown += (_, ev) =>
        {
            if (ev.ChangedButton != MouseButton.Middle || !_session || index >= _items.Count) return;
            ev.Handled = true;
            _sel = index;
            CloseSelected();
        };

        Canvas.SetLeft(grid, rc.X); Canvas.SetTop(grid, rc.Y);
        _canvas.Children.Add(grid);
        return new Card { E = e, Rect = rc, Title = titleText, App = appText, Live = live, FullTitle = title };
    }

    private static FrameworkElement IconElement(Entry e, double size, double opacity)
    {
        ImageSource? img = null;
        int px = (int)Math.Ceiling(size * 2);
        try { img = IconPacks.Find(null, e.Process, null, e.Exe, px); } catch { }
        if (img == null && !string.IsNullOrEmpty(e.Exe))
        {
            try { img = ShellIcons.ForFile(e.Exe, px <= 48 ? 48 : 96); } catch { }
        }
        FrameworkElement el = img != null
            ? new Image { Source = img, Width = size, Height = size, Stretch = Stretch.Uniform }
            : Kit.Icon(Icons.Window, size * 0.9, "OnSurfaceVariant");
        if (el is Image im) RenderOptions.SetBitmapScalingMode(im, BitmapScalingMode.HighQuality);
        el.HorizontalAlignment = HorizontalAlignment.Center;
        el.VerticalAlignment = VerticalAlignment.Center;
        el.Opacity = opacity;
        return el;
    }

    private static Border? Badge(ManagedWindow? w)
    {
        var ws = w?.Workspace;
        if (ws == null) return null;
        var (glyph, label) = WorkspaceLabel(ws);
        bool here = ws.IsVisible;
        if (w!.Game) glyph = Icons.Game;
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var ic = Kit.Icon(glyph, 12, here ? "OnPrimary" : "OnSurfaceVariant");
        ic.Margin = new Thickness(0, 0, 4, 0);
        ic.VerticalAlignment = VerticalAlignment.Center;
        sp.Children.Add(ic);
        var t = Kit.Text(label, 11, here ? "OnPrimary" : "OnSurfaceVariant", FontWeights.SemiBold);
        t.VerticalAlignment = VerticalAlignment.Center;
        sp.Children.Add(t);
        var b = new Pill { Child = sp, Padding = new Thickness(8, 1, 9, 1), Height = 20, VerticalAlignment = VerticalAlignment.Center };
        b.SetResourceReference(Border.BackgroundProperty, here ? "Primary" : "SurfaceHighest");
        return b;
    }

    private static (string Glyph, string Label) WorkspaceLabel(Workspace ws)
    {
        if (!ws.IsSpecial) return (Icons.Desktop, $"Bureau {ws.Id}");
        string s = ws.Special!;
        return s.ToLowerInvariant() switch
        {
            "music" or "spotify" => (Icons.Music, "Spotify"),
            "chat" or "discord" => (Icons.Forum, "Discord"),
            "term" or "terminal" => (Icons.Terminal, "Terminal"),
            "magic" or "scratchpad" => (Icons.Sparkle, "Magique"),
            _ => (Icons.Layers, s.Length > 0 ? char.ToUpperInvariant(s[0]) + s[1..] : s),
        };
    }

    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase);

    private static string AppName(Entry e, string title)
    {
        if (e.Process.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase) && title.Length > 0) return title;
        if (string.IsNullOrEmpty(e.Exe)) return e.Process;
        if (Names.TryGetValue(e.Exe, out var n)) return n;
        string? d = null;
        try
        {
            var fv = FileVersionInfo.GetVersionInfo(e.Exe);
            d = fv.FileDescription?.Trim();
            if (string.IsNullOrWhiteSpace(d) || d.Length > 40) d = fv.ProductName?.Trim();
        }
        catch { }
        if (string.IsNullOrWhiteSpace(d) || d.Length > 40) d = e.Process;
        if (Names.Count > 300) Names.Clear();
        return Names[e.Exe] = d!;
    }

    private void UpdateSelection(bool animate)
    {
        if (!_shown || _cards.Count == 0) return;
        _sel = Math.Clamp(_sel, 0, _cards.Count - 1);
        var c = _cards[_sel];
        if (animate && Motion.Scale > 0)
        {
            var dur = Motion.Ms(260);
            _highlight.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(c.Rect.X, dur) { EasingFunction = Motion.EmphasizedDecel });
            _highlight.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(c.Rect.Y, dur) { EasingFunction = Motion.EmphasizedDecel });
        }
        else
        {
            _highlight.BeginAnimation(Canvas.LeftProperty, null);
            _highlight.BeginAnimation(Canvas.TopProperty, null);
            Canvas.SetLeft(_highlight, c.Rect.X);
            Canvas.SetTop(_highlight, c.Rect.Y);
        }
        for (int i = 0; i < _cards.Count; i++)
        {
            bool on = i == _sel;
            _cards[i].Title.SetResourceReference(TextBlock.ForegroundProperty, on ? "OnPrimaryContainer" : "OnSurface");
            _cards[i].App.SetResourceReference(TextBlock.ForegroundProperty, on ? "OnPrimaryContainer" : "OnSurfaceVariant");
        }
        _footer.Text = c.FullTitle;
    }

    // ------------------------------------------------------------------ apercus DWM

    private void ShowPreviews()
    {
        if (!_shown) return;
        int used = 0;
        double s = _scale;
        for (int i = 0; i < _cards.Count; i++)
        {
            var c = _cards[i];
            if (!c.Live || !IsLive(c.E.Handle)) continue;
            if (used >= _pool.Count) _pool.Add(new PreviewHost());
            var host = _pool[used];
            int l = _pxLeft + (int)Math.Round((M + Pad + c.Rect.X + BoxX) * s);
            int t = _pxTop + (int)Math.Round((M + Pad + c.Rect.Y + BoxY) * s);
            var box = new Native.RECT(l, t, l + (int)Math.Round(BoxW * s), t + (int)Math.Round(BoxH * s));
            if (host.Attach(c.E.Handle, box, (int)Math.Round(10 * s))) used++;
        }
        if (used == 0) return;
        _fadeStart = DateTime.UtcNow;
        if (Motion.Scale <= 0) { foreach (var h in _pool) h.SetOpacity(255); return; }
        _fade.Start();
    }

    private void FadeStep()
    {
        double t = (DateTime.UtcNow - _fadeStart).TotalMilliseconds / Math.Max(1, 160 * Motion.Scale);
        byte a = (byte)Math.Round(255 * Motion.EmphasizedDecel.Ease(Math.Min(1, t)));
        foreach (var h in _pool) h.SetOpacity(a);
        if (t >= 1) _fade.Stop();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_keys.Switcher != null) _keys.Switcher = null;
        _keys.SwitcherAllowed = null;
        _keys.EndSwitcher();
        _wm.Changed -= OnWmChanged;
        _mru.Dispose();
        _delay.Stop(); _altWatch.Stop(); _fade.Stop();
        foreach (var h in _pool) h.Dispose();
        _pool.Clear();
        try { Close(); } catch { }
    }

    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);

    /// <summary>
    /// Petite fenetre opaque (non layered) qui porte une miniature DWM : les miniatures ne s'affichent pas
    /// dans une fenetre WPF transparente. Placee au-dessus de la carte ; les clics passent a la carte dessous.
    /// </summary>
    private sealed class PreviewHost : IDisposable
    {
        private readonly HwndSource _src;
        private IntPtr _thumb;
        private DWM_THUMBNAIL_PROPERTIES _props;

        public PreviewHost()
        {
            var p = new HwndSourceParameters("WenexaShell apercu")
            {
                WindowStyle = unchecked((int)0x80000000), // WS_POPUP
                ExtendedWindowStyle = (int)(Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST),
                PositionX = -32000, PositionY = -32000, Width = 1, Height = 1,
                UsesPerPixelOpacity = false,
                HwndSourceHook = WndProc,
            };
            _src = new HwndSource(p);
            var bg = new Border();
            bg.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh");
            _src.RootVisual = bg;
        }

        private IntPtr Hwnd => _src.Handle;

        private static IntPtr WndProc(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            switch (msg)
            {
                case 0x0084: handled = true; return new IntPtr(-1); // WM_NCHITTEST -> HTTRANSPARENT : le clic va a la carte
                case 0x0021: handled = true; return new IntPtr(3);  // WM_MOUSEACTIVATE -> MA_NOACTIVATE
            }
            return IntPtr.Zero;
        }

        /// <summary>Affiche l'apercu de <paramref name="source"/> centre dans <paramref name="box"/> (pixels physiques).</summary>
        public bool Attach(IntPtr source, Native.RECT box, int radius)
        {
            Detach();
            if (box.Width <= 0 || box.Height <= 0) return false;
            if (DwmRegisterThumbnail(Hwnd, source, out _thumb) != 0 || _thumb == IntPtr.Zero) { _thumb = IntPtr.Zero; return false; }

            // partie visible de la fenetre (sans les bordures invisibles de Windows 10/11)
            Native.GetWindowRect(source, out var wr);
            var vr = Native.VisibleRect(source);
            var rs = new Native.RECT(vr.Left - wr.Left, vr.Top - wr.Top, vr.Right - wr.Left, vr.Bottom - wr.Top);
            if (rs.Width <= 0 || rs.Height <= 0 || rs.Left < 0 || rs.Top < 0) rs = new Native.RECT(0, 0, wr.Width, wr.Height);
            if (rs.Width <= 0 || rs.Height <= 0) { Detach(); return false; }

            double k = Math.Min(1.0, Math.Min(box.Width / (double)rs.Width, box.Height / (double)rs.Height));
            int w = Math.Max(1, (int)Math.Round(rs.Width * k)), h = Math.Max(1, (int)Math.Round(rs.Height * k));
            int x = box.Left + (box.Width - w) / 2, y = box.Top + (box.Height - h) / 2;

            _props = new DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = TNP_RECTDESTINATION | TNP_RECTSOURCE | TNP_OPACITY | TNP_VISIBLE | TNP_SOURCECLIENTAREAONLY,
                rcDestination = new Native.RECT(0, 0, w, h),
                rcSource = rs,
                opacity = 0,
                fVisible = 1,
                fSourceClientAreaOnly = 0,
            };
            DwmUpdateThumbnailProperties(_thumb, ref _props);
            if (radius > 0) SetWindowRgn(Hwnd, CreateRoundRectRgn(0, 0, w + 1, h + 1, radius * 2, radius * 2), false);
            Native.SetWindowPos(Hwnd, Native.HWND_TOPMOST, x, y, w, h, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
            return true;
        }

        public void SetOpacity(byte a)
        {
            if (_thumb == IntPtr.Zero) return;
            _props.opacity = a;
            _props.dwFlags = TNP_OPACITY;
            DwmUpdateThumbnailProperties(_thumb, ref _props);
        }

        public void Detach()
        {
            if (_thumb != IntPtr.Zero) { DwmUnregisterThumbnail(_thumb); _thumb = IntPtr.Zero; }
            if (Native.IsWindowVisible(Hwnd)) Native.ShowWindow(Hwnd, Native.SW_HIDE);
        }

        public void Dispose()
        {
            Detach();
            try { _src.Dispose(); } catch { }
        }

        private const uint TNP_RECTDESTINATION = 0x1, TNP_RECTSOURCE = 0x2, TNP_OPACITY = 0x4, TNP_VISIBLE = 0x8, TNP_SOURCECLIENTAREAONLY = 0x10;

        [StructLayout(LayoutKind.Sequential)]
        private struct DWM_THUMBNAIL_PROPERTIES
        {
            public uint dwFlags;
            public Native.RECT rcDestination;
            public Native.RECT rcSource;
            public byte opacity;
            public int fVisible;
            public int fSourceClientAreaOnly;
        }

        [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);
        [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(IntPtr thumb);
        [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref DWM_THUMBNAIL_PROPERTIES props);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateRoundRectRgn(int l, int t, int r, int b, int w, int h);
        [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr h, IntPtr rgn, bool redraw);
    }
}
