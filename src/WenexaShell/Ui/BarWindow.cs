using System.Windows;
using System.Windows.Controls;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WenexaShell.Core;
using WenexaShell.Services;
using WenexaShell.Wm;

namespace WenexaShell.Ui;

/// <summary>
/// La barre : logo, bureaux, favoris, fenetre active, visualiseur, etat (son, reseau, batterie), horloge, alimentation.
/// </summary>
public sealed class BarWindow : ShellWindow
{
    private readonly ShellHost _host;
    private MonitorState _mon;
    private bool _vertical;
    private readonly StackPanel _workspaces = new();
    private readonly List<(Pill Box, TextBlock? Num)> _wsItems = new();
    private readonly TextBlock _specialIcon = Kit.Icon(Icons.Layers, 16, "Tertiary");
    private readonly StackPanel _favorites = new();
    private readonly List<(string AppId, Pill Dot)> _favDots = new();
    private readonly Image _activeIcon = new() { Width = 22, Height = 22 };
    private readonly TextBlock _activeTitle = Kit.Text("", 13, "OnSurfaceVariant");
    private readonly TextBlock _clockA = Kit.Text("", 15, "Primary", FontWeights.SemiBold);
    private readonly TextBlock _clockB = Kit.Text("", 15, "Primary", FontWeights.SemiBold);
    private readonly TextBlock _volIcon = Kit.Icon(Icons.VolumeUp, 19);
    private readonly TextBlock _netIcon = Kit.Icon(Icons.Wifi, 19);
    private readonly TextBlock _batIcon = Kit.Icon(Icons.Battery, 19);
    private readonly StackPanel _activeBox = new();
    private Visualizer? _viz;
    private Button? _batButton, _coffee, _volButton;

    public BarWindow(ShellHost host, MonitorState mon)
    {
        _host = host;
        _mon = mon;
        Title = "WenexaShell barre";
        SetResourceReference(BackgroundProperty, "Surface");
        KeepAwake.Changed += UpdateStatus;
        Closed += (_, _) => { KeepAwake.Changed -= UpdateStatus; _viz?.Stop(); };
        Build();
    }

    private Thickness Along(double a, double b) => _vertical ? new Thickness(0, a, 0, b) : new Thickness(a, 0, b, 0);

    private static void Detach(UIElement e) { if (e is FrameworkElement { Parent: Panel p }) p.Children.Remove(e); }

    private void Build()
    {
        var cfg = App.Config;
        _vertical = ShellLayout.Vertical(cfg);
        var orient = _vertical ? Orientation.Vertical : Orientation.Horizontal;
        _viz?.Stop();

        // --- logo : clic = lanceur, clic droit = parametres
        var logo = Kit.Ghost(Kit.Icon(Icons.Sparkle, 22, "Primary"), () => _host.Command("launcher.toggle"), "Lanceur  ·  clic droit : paramètres", 7);
        logo.MouseRightButtonUp += (_, e) => { _host.Command("settings.open"); e.Handled = true; };

        // --- bureaux
        _workspaces.Orientation = orient;
        _workspaces.Children.Clear();
        _wsItems.Clear();
        bool numbers = cfg.Bar.WorkspaceStyle.Equals("numbers", StringComparison.OrdinalIgnoreCase);
        for (int i = 1; i <= cfg.Bar.Workspaces; i++)
        {
            int id = i;
            TextBlock? num = null;
            var box = new Pill { Margin = numbers ? new Thickness(1) : Along(3, 3) };
            if (numbers)
            {
                num = Kit.Text(i.ToString(), 12, "OnSurfaceVariant", FontWeights.SemiBold);
                num.HorizontalAlignment = HorizontalAlignment.Center;
                num.VerticalAlignment = VerticalAlignment.Center;
                num.TextTrimming = TextTrimming.None;
                box.Child = num;
                box.Width = box.Height = 24;
            }
            var hit = new Border { Background = Brushes.Transparent, Padding = new Thickness(numbers ? 1 : 5), Child = box, Cursor = Cursors.Hand, ToolTip = $"Bureau {id}" };
            hit.MouseLeftButtonUp += (_, _) => _host.Command($"workspace.go {id}");
            _wsItems.Add((box, num));
            _workspaces.Children.Add(hit);
        }
        Detach(_specialIcon);
        _specialIcon.Margin = Along(4, 2);
        _workspaces.Children.Add(_specialIcon);
        // capsule active qui glisse et s'etire d'un bureau a l'autre (comme Caelestia)
        var wsLayer = new Grid();
        _wsIndicator.SetResourceReference(Border.BackgroundProperty, "Primary");
        _wsIndicator.HorizontalAlignment = HorizontalAlignment.Left;
        _wsIndicator.VerticalAlignment = VerticalAlignment.Top;
        _wsIndicator.IsHitTestVisible = false;
        _wsIndicator.RenderTransform = _wsMove;
        _wsIndicator.Visibility = numbers ? Visibility.Collapsed : Visibility.Visible;
        _wsIndicatorOn = !numbers;
        _wsLead = _wsTrail = double.NaN;
        wsLayer.Children.Add(_workspaces);
        wsLayer.Children.Add(_wsIndicator);
        _workspaces.LayoutUpdated += (_, _) => { if (_wsIndicatorOn && double.IsNaN(_wsLead)) MoveWsIndicator(false); };
        var wsPill = new Pill { Padding = _vertical ? new Thickness(2, 6, 2, 6) : new Thickness(6, 2, 6, 2), Child = wsLayer, Margin = new Thickness(4) };
        wsPill.SetResourceReference(Border.BackgroundProperty, "SurfaceContainer");
        wsPill.MouseWheel += (_, e) => _host.Command(e.Delta < 0 ? "workspace.next" : "workspace.prev");

        // --- favoris
        _favorites.Orientation = orient;
        _favorites.Margin = Along(6, 0);
        BuildFavorites();

        // --- fenetre active
        _activeBox.Orientation = orient;
        _activeBox.Children.Clear();
        _activeBox.Margin = new Thickness(6);
        _activeBox.Children.Add(_activeIcon);
        _activeTitle.Margin = _vertical ? new Thickness(0, 8, 0, 0) : new Thickness(8, 0, 0, 0);
        _activeTitle.VerticalAlignment = VerticalAlignment.Center;
        if (_vertical)
        {
            _activeTitle.LayoutTransform = new RotateTransform(90);
            _activeTitle.Width = 300;
            _activeTitle.MaxWidth = double.PositiveInfinity;
            _activeTitle.TextAlignment = TextAlignment.Center;
        }
        else { _activeTitle.LayoutTransform = null; _activeTitle.Width = double.NaN; _activeTitle.MaxWidth = 420; }
        _activeBox.Children.Add(_activeTitle);
        _activeBox.Visibility = cfg.Bar.ShowActiveWindow ? Visibility.Visible : Visibility.Collapsed;

        // --- visualiseur (quand de la musique joue)
        _viz = new Visualizer(6) { Width = 28, Height = 22, Margin = new Thickness(4, 6, 4, 6), Visibility = Visibility.Collapsed };

        // --- rester eveille
        _coffee = Kit.Ghost(Kit.Icon(Icons.Coffee, 19, "Tertiary"), () => KeepAwake.Set(false), "Le PC reste allumé  ·  clic : arrêter", 5);
        _coffee.Visibility = Visibility.Collapsed;

        // --- etat
        var status = new StackPanel { Orientation = orient };
        Detach(_volIcon); Detach(_netIcon); Detach(_batIcon);
        _volButton = Kit.Ghost(_volIcon, () => _host.Command("audio.popup"), "Son  ·  molette : volume  ·  clic droit : muet", 5);
        _volButton.MouseWheel += (_, e) => _host.Command(e.Delta > 0 ? "volume up" : "volume down");
        _volButton.MouseRightButtonUp += (_, e) => { _host.Command("volume mute"); e.Handled = true; };
        status.Children.Add(_volButton);
        status.Children.Add(Kit.Ghost(_netIcon, () => Launch.Run("ms-settings:network"), "Réseau", 5));
        _batButton = Kit.Ghost(_batIcon, () => Launch.Run("ms-settings:batterysaver"), "Batterie", 5);
        status.Children.Add(_batButton);
        var statusPill = new Pill { Padding = _vertical ? new Thickness(2, 4, 2, 4) : new Thickness(4, 2, 4, 2), Child = status, Margin = new Thickness(4) };
        statusPill.SetResourceReference(Border.BackgroundProperty, "SurfaceContainer");

        // --- horloge
        var clock = new StackPanel { Orientation = orient, Margin = new Thickness(4, 8, 4, 8), Cursor = Cursors.Hand, Background = Brushes.Transparent };
        _clockA.HorizontalAlignment = _clockB.HorizontalAlignment = HorizontalAlignment.Center;
        _clockA.TextTrimming = _clockB.TextTrimming = TextTrimming.None;
        Detach(_clockA); Detach(_clockB);
        clock.Children.Add(_clockA);
        if (!_vertical) clock.Children.Add(Kit.Text(":", 15, "Primary", FontWeights.SemiBold));
        clock.Children.Add(_clockB);
        clock.MouseLeftButtonUp += (_, _) => _host.Command("dashboard.toggle");
        clock.ToolTip = "Tableau de bord (Win+N)";

        var power = Kit.Ghost(Kit.Icon(Icons.Power, 21, "Error"), () => _host.Command("session.toggle"), "Alimentation (Win+Échap)", 7);

        // --- assemblage : debut / milieu / fin
        var start = new StackPanel { Orientation = orient, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        start.Children.Add(logo);
        start.Children.Add(wsPill);
        start.Children.Add(_favorites);
        var end = new StackPanel { Orientation = orient, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        end.Children.Add(_viz);
        end.Children.Add(_coffee);
        end.Children.Add(statusPill);
        end.Children.Add(clock);
        end.Children.Add(power);

        var grid = new Grid { Margin = _vertical ? new Thickness(0, 8, 0, 8) : new Thickness(8, 0, 8, 0) };
        if (_vertical)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(_activeBox, 1); Grid.SetRow(end, 2); Grid.SetColumn(_activeBox, 0); Grid.SetColumn(end, 0);
        }
        else
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(_activeBox, 1); Grid.SetColumn(end, 2); Grid.SetRow(_activeBox, 0); Grid.SetRow(end, 0);
        }
        _activeBox.HorizontalAlignment = HorizontalAlignment.Center;
        _activeBox.VerticalAlignment = VerticalAlignment.Center;
        _activeBox.ClipToBounds = true;
        grid.Children.Add(start);
        grid.Children.Add(_activeBox);
        grid.Children.Add(end);
        Content = grid;
    }

    /// <summary>Favoris : clic = ouvrir ou retrouver la fenetre, clic molette = nouvelle fenetre, clic droit = retirer.</summary>
    public void BuildFavorites()
    {
        _favorites.Children.Clear();
        _favDots.Clear();
        var cfg = App.Config;
        _favorites.Visibility = cfg.Bar.ShowFavorites && cfg.Launcher.Favorites.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var id in cfg.Launcher.Favorites)
        {
            var app = _host.Apps.Find(id);
            if (app == null) continue;
            var img = new Image { Width = 24, Height = 24, Source = IconPacks.Find(app.Name, null, app.AppId, AppIndex.ExePath(app.AppId)) ?? ShellIcons.ForApp(app.AppId, 32) };
            var dot = new Pill { Width = 4, Height = 4, Visibility = Visibility.Hidden };
            dot.SetResourceReference(Border.BackgroundProperty, "Primary");
            var stack = new StackPanel { Orientation = _vertical ? Orientation.Horizontal : Orientation.Vertical };
            if (_vertical)
            {
                // le point a gauche de l'icone, cote bord d'ecran
                dot.VerticalAlignment = VerticalAlignment.Center;
                dot.Margin = new Thickness(0, 0, 3, 0);
                stack.Children.Add(dot);
                stack.Children.Add(img);
                stack.Margin = new Thickness(-7, 0, 0, 0);
            }
            else
            {
                dot.HorizontalAlignment = HorizontalAlignment.Center;
                dot.Margin = new Thickness(0, 3, 0, 0);
                stack.Children.Add(img);
                stack.Children.Add(dot);
            }
            string appId = app.AppId;
            var b = Kit.Ghost(stack, () => _host.Command("favorite.open " + appId), app.Name + "  ·  clic molette : nouvelle fenêtre  ·  clic droit : retirer", 5);
            b.PreviewMouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { _host.Command("favorite.new " + appId); e.Handled = true; } };
            b.MouseRightButtonUp += (_, e) => { _host.Command("favorite.toggle " + appId); e.Handled = true; };
            b.Margin = Along(1, 1);
            _favorites.Children.Add(b);
            _favDots.Add((appId, dot));
        }
        UpdateFavorites();
    }

    public void UpdateFavorites()
    {
        if (_favDots.Count == 0) return;
        var running = _host.RunningWindows();
        foreach (var (id, dot) in _favDots)
        {
            var app = _host.Apps.Find(id);
            bool on = app != null && running.Any(r => AppIndex.Matches(app, r.Process, r.Exe));
            dot.Visibility = on ? Visibility.Visible : Visibility.Hidden;
        }
    }

    public void Layout(MonitorState mon)
    {
        _mon = mon;
        if (_vertical != ShellLayout.Vertical(App.Config)) Build();
        var (bar, _) = ShellLayout.Compute(App.Config, mon.Bounds, mon.Scale);
        RegisterAppBar(bar);
        PlacePx(bar);
        UpdateWorkspaces();
        UpdateClock();
        UpdateStatus();
    }

    public void Rebuild() { Build(); Layout(_mon); }

    /// <summary>Rectangle de la barre (pixels), pour placer les menus a cote.</summary>
    public Native.RECT BarRect => _barRect;

    /// <summary>Centre du bouton du son en pixels d'ecran.</summary>
    public Point? VolumeButtonScreen => _volButton is { IsVisible: true } b ? b.PointToScreen(new Point(b.ActualWidth / 2, b.ActualHeight / 2)) : null;

    // --- Barre d'application : Windows reserve la place de la barre (les fenetres agrandies s'arretent a cote).
    private static readonly uint AppBarMsg = Native.RegisterWindowMessage("WenexaShellAppBar");
    private bool _appBar;
    private Native.RECT _barRect;

    private void RegisterAppBar(Native.RECT bar)
    {
        _barRect = bar;
        var d = new Native.APPBARDATA { cbSize = Marshal.SizeOf<Native.APPBARDATA>(), hWnd = Handle, uCallbackMessage = AppBarMsg };
        if (!_appBar)
        {
            HwndSource.FromHwnd(Handle)?.AddHook(WndProc);
            Native.SHAppBarMessage(Native.ABM_NEW, ref d);
            _appBar = true;
        }
        d.uEdge = App.Config.Bar.Position.ToLowerInvariant() switch { "top" => 1u, "right" => 2u, "bottom" => 3u, _ => 0u };
        d.rc = bar;
        Native.SHAppBarMessage(Native.ABM_SETPOS, ref d);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == (int)AppBarMsg && (uint)w == Native.ABN_POSCHANGED && _appBar) RegisterAppBar(_barRect);
        return IntPtr.Zero;
    }

    public void RemoveAppBar()
    {
        if (!_appBar) return;
        var d = new Native.APPBARDATA { cbSize = Marshal.SizeOf<Native.APPBARDATA>(), hWnd = Handle };
        Native.SHAppBarMessage(Native.ABM_REMOVE, ref d);
        _appBar = false;
    }

    protected override void OnClosed(EventArgs e)
    {
        RemoveAppBar();
        base.OnClosed(e);
    }

    private readonly Border _wsIndicator = new() { CornerRadius = new CornerRadius(5) };
    private readonly TranslateTransform _wsMove = new();
    private bool _wsIndicatorOn;
    private double _wsLead = double.NaN, _wsTrail = double.NaN;
    private int _wsShown;

    /// <summary>Le bord avant de la capsule part vite, le bord arriere suit : la capsule s'etire puis se resserre.</summary>
    private void MoveWsIndicator(bool animate)
    {
        int activeId = _mon.Active?.Id ?? 1;
        if (activeId < 1 || activeId > _wsItems.Count) return;
        var box = _wsItems[activeId - 1].Box;
        if (box.ActualWidth <= 0 || _wsIndicator.Parent is not Grid layer) return;
        Point p;
        try { p = box.TranslatePoint(new Point(0, 0), layer); } catch { return; }
        const double len = 26, thick = 10;
        double start = _vertical ? p.Y : p.X;
        // la boite active grandit pendant l'animation : on vise sa taille finale centree sur son centre
        double centre = start + (_vertical ? box.ActualHeight : box.ActualWidth) / 2;
        double a = centre - len / 2, b = centre + len / 2;
        double cross = (_vertical ? p.X + box.ActualWidth / 2 : p.Y + box.ActualHeight / 2) - thick / 2;
        if (_vertical) { _wsIndicator.Width = thick; _wsMove.X = cross; } else { _wsIndicator.Height = thick; _wsMove.Y = cross; }
        if (!animate || double.IsNaN(_wsLead) || Motion.Scale <= 0)
        {
            _wsLead = a; _wsTrail = b;
            ApplyWs(a, b);
            return;
        }
        double fromA = _wsLead, fromB = _wsTrail;
        bool forward = a > fromA;
        _wsLead = a; _wsTrail = b;
        var t0 = DateTime.Now;
        double fast = 260 * Motion.Scale, slow = 460 * Motion.Scale;
        int token = ++_wsShown;
        void Step(object? s, EventArgs e)
        {
            if (token != _wsShown) { CompositionTarget.Rendering -= Step; return; }
            double ms = (DateTime.Now - t0).TotalMilliseconds;
            double tf = Math.Min(1, ms / fast), ts = Math.Min(1, ms / slow);
            double ef = Motion.EmphasizedDecel.Ease(tf), es = Motion.EmphasizedDecel.Ease(ts);
            // en avancant, le bord droit mene ; en reculant, le bord gauche mene
            double ca = fromA + (a - fromA) * (forward ? es : ef);
            double cb = fromB + (b - fromB) * (forward ? ef : es);
            ApplyWs(ca, cb);
            if (ts >= 1) CompositionTarget.Rendering -= Step;
        }
        CompositionTarget.Rendering += Step;
    }

    private void ApplyWs(double a, double b)
    {
        if (_vertical) { _wsMove.Y = a; _wsIndicator.Height = Math.Max(10, b - a); }
        else { _wsMove.X = a; _wsIndicator.Width = Math.Max(10, b - a); }
    }

    public void UpdateWorkspaces()
    {
        var wm = _host.Wm;
        int activeId = _mon.Active?.Id ?? 1;
        for (int i = 0; i < _wsItems.Count; i++)
        {
            var (box, num) = _wsItems[i];
            bool isActive = activeId == i + 1;
            bool occupied = wm?.Workspaces[i].Windows.Count > 0;
            if (num != null)
            {
                if (isActive) box.SetResourceReference(Border.BackgroundProperty, "Primary");
                else if (occupied) box.SetResourceReference(Border.BackgroundProperty, "SurfaceHighest");
                else box.Background = Brushes.Transparent;
                num.SetResourceReference(TextBlock.ForegroundProperty, isActive ? "OnPrimary" : occupied ? "OnSurface" : "Outline");
                continue;
            }
            double len = isActive ? 26 : occupied ? 10 : 8;
            double thick = isActive || occupied ? 10 : 8;
            // la couleur de l'actif vient de la capsule qui glisse par-dessus
            box.SetResourceReference(Border.BackgroundProperty, occupied || isActive ? "OnSurfaceVariant" : "SurfaceHighest");
            var prop = _vertical ? HeightProperty : WidthProperty;
            if (_vertical) box.Width = thick; else box.Height = thick;
            if (_wsIndicatorOn)
            {
                // taille posee tout de suite : c'est la capsule qui fait le mouvement
                box.BeginAnimation(prop, null);
                box.SetValue(prop, len);
            }
            else
            {
                double cur = _vertical ? box.Height : box.Width;
                double from = double.IsNaN(cur) ? len : cur;
                box.BeginAnimation(prop, new DoubleAnimation(from, len, Kit.Ms(220)) { EasingFunction = Kit.EaseOut });
            }
        }

        if (_wsIndicatorOn) Dispatcher.BeginInvoke(() => MoveWsIndicator(true), System.Windows.Threading.DispatcherPriority.Loaded);

        string? special = _mon.Special?.Special;
        _specialIcon.Visibility = special != null ? Visibility.Visible : Visibility.Collapsed;
        if (special != null)
        {
            _specialIcon.Text = special switch { "music" => Icons.Music, "chat" => Icons.Forum, "term" => Icons.Terminal, _ => Icons.Layers };
            _specialIcon.ToolTip = "Bureau spécial ouvert : " + special;
        }

        var f = wm?.Focused;
        if (f != null && f.Workspace?.Monitor == _mon)
        {
            _activeTitle.Text = f.Title;
            _activeIcon.Source = IconPacks.Find(null, f.Process, null, f.ExePath) ?? (f.ExePath != null ? ShellIcons.ForFile(f.ExePath, 32) : null);
            _activeBox.ToolTip = f.Title;
        }
        else if (wm == null || _mon.Active?.Windows.Count == 0)
        {
            _activeTitle.Text = wm == null ? "" : "Bureau " + activeId;
            _activeIcon.Source = null;
        }
        UpdateFavorites();
    }

    public void UpdateClock()
    {
        var now = DateTime.Now;
        bool h24 = App.Config.Bar.Clock24h;
        _clockA.Text = h24 ? now.ToString("HH") : now.ToString("hh");
        _clockB.Text = now.ToString("mm");
    }

    public void UpdateStatus()
    {
        var audio = _host.Audio;
        if (audio != null)
        {
            float v = audio.Volume;
            _volIcon.Text = audio.Muted || v <= 0.001 ? Icons.VolumeOff : v < 0.34 ? Icons.VolumeMute : v < 0.67 ? Icons.VolumeDown : Icons.VolumeUp;
        }
        var (connected, wifi) = SystemStats.Network();
        _netIcon.Text = !connected ? Icons.WifiOff : wifi ? Icons.Wifi : Icons.Lan;
        var bat = SystemStats.Battery();
        if (bat is { } b) _batIcon.Text = b.Charging ? Icons.BatteryCharging : Icons.Battery;
        if (_batButton != null) _batButton.Visibility = bat != null ? Visibility.Visible : Visibility.Collapsed; // cache sur un PC fixe
        if (_coffee != null) _coffee.Visibility = KeepAwake.On ? Visibility.Visible : Visibility.Collapsed;

        // visualiseur : seulement pendant la lecture
        bool play = App.Config.Bar.ShowVisualizer && _host.Media.Playing && IsVisible;
        if (_viz != null)
        {
            _viz.Visibility = play ? Visibility.Visible : Visibility.Collapsed;
            if (play) _viz.Start(); else _viz.Stop();
        }
    }
}
