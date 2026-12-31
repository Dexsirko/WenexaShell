using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using WenexaShell.Core;
using WenexaShell.Services;

namespace WenexaShell.Ui;

/// <summary>Tableau de bord (Win+N) : profil, heure, météo, calendrier, musique, performances.</summary>
public sealed class DashboardWindow : PanelWindow
{
    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
    private readonly ShellHost _host;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly SystemStats _stats = new();

    private readonly TextBlock _uptime = Kit.Text("", 13, "OnSurfaceVariant");
    private readonly TextBlock _time = Kit.Text("", 54, "Primary", FontWeights.Medium);
    private readonly TextBlock _date = Kit.Text("", 15, "OnSurfaceVariant");
    private readonly TextBlock _wIcon = Kit.Icon(Icons.Cloud, 46, "Tertiary");
    private readonly TextBlock _wTemp = Kit.Text("", 30, "OnSurface", FontWeights.Medium);
    private readonly TextBlock _wDesc = Kit.Text("", 13, "OnSurfaceVariant");
    private readonly TextBlock _calTitle = Kit.Text("", 15, "OnSurface", FontWeights.Medium);
    private readonly UniformGrid _cal = new() { Columns = 7 };
    private readonly Image _cover = new() { Width = 96, Height = 96, Stretch = Stretch.UniformToFill };
    private readonly TextBlock _mTitle = Kit.Text("Rien en lecture", 15, "OnSurface", FontWeights.Medium);
    private readonly TextBlock _mArtist = Kit.Text("", 13, "OnSurfaceVariant");
    private readonly TextBlock _playIcon = Kit.Icon(Icons.Play, 26, "OnPrimary");
    private readonly ProgressBar _mProgress = new();
    private readonly ProgressBar _cpu = new(), _ram = new(), _disk = new();
    private readonly TextBlock _cpuText = Kit.Text("", 12, "OnSurfaceVariant"), _ramText = Kit.Text("", 12, "OnSurfaceVariant"),
        _diskText = Kit.Text("", 12, "OnSurfaceVariant"), _netText = Kit.Text("", 12, "OnSurfaceVariant");
    private int _calOffset;
    private readonly Visualizer _viz = new(24) { Height = 34, Margin = new Thickness(0, 12, 0, 0) };

    protected override Size PanelSize => new(1000, 520);

    // onglets facon Caelestia : Tableau de bord, Media, Performances, Meteo
    private static readonly (string Glyph, string Label)[] Tabs =
        [(Icons.Dashboard, "Tableau de bord"), (Icons.Music, "Média"), (Icons.Speed, "Performances"), (Icons.Cloud, "Météo")];
    private readonly Grid _pages = new() { Height = 420, ClipToBounds = true };
    private readonly List<(TextBlock Icon, TextBlock Label)> _tabHeads = new();
    private readonly Border _indicator = new() { Height = 3, Width = 64, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom };
    private readonly TranslateTransform _indicatorMove = new();
    private int _tab;

    // page Media
    private readonly Image _bigCover = new() { Stretch = Stretch.UniformToFill };
    private readonly RadialVisualizer _radial = new(72) { Width = 330, Height = 330, Inner = 220 };
    private readonly Ring _coverRing = new() { Width = 236, Height = 236, Thickness = 5, Sweep = 360 };
    private readonly TextBlock _bTitle = Kit.Text("", 26, "OnSurface", FontWeights.SemiBold);
    private readonly TextBlock _bArtist = Kit.Text("", 16, "Primary", FontWeights.Medium);
    private readonly TextBlock _bAlbum = Kit.Text("", 13, "OnSurfaceVariant");
    private readonly TextBlock _bSource = Kit.Text("", 12, "Outline");
    private readonly TextBlock _bPos = Kit.Text("0:00", 12, "OnSurfaceVariant"), _bLen = Kit.Text("0:00", 12, "OnSurfaceVariant");
    private readonly Track _seek = new(8) { Margin = new Thickness(10, 0, 10, 0) };
    private readonly TextBlock _bPlay = Kit.Icon(Icons.Play, 34, "OnPrimary");
    private readonly RotateTransform _spin = new();
    private bool _seeking;

    // page Performances
    private readonly Ring _gCpu = new() { Width = 150, Height = 150, Thickness = 12 }, _gRam = new() { Width = 150, Height = 150, Thickness = 12, BrushKey = "Secondary" },
        _gDisk = new() { Width = 150, Height = 150, Thickness = 12, BrushKey = "Tertiary" };
    private readonly TextBlock _gCpuT = Kit.Text("", 28, "OnSurface", FontWeights.SemiBold), _gRamT = Kit.Text("", 28, "OnSurface", FontWeights.SemiBold),
        _gDiskT = Kit.Text("", 28, "OnSurface", FontWeights.SemiBold);
    private readonly TextBlock _gRamSub = Kit.Text("", 12, "OnSurfaceVariant"), _gDiskSub = Kit.Text("", 12, "OnSurfaceVariant"), _gCpuSub = Kit.Text("", 12, "OnSurfaceVariant");
    private readonly TextBlock _pDown = Kit.Text("", 22, "OnSurface", FontWeights.SemiBold), _pUp = Kit.Text("", 22, "OnSurface", FontWeights.SemiBold);
    private readonly Visualizer _netViz = new(1);

    // page Meteo
    private readonly TextBlock _wBigIcon = Kit.Icon(Icons.Cloud, 120, "Primary");
    private readonly TextBlock _wBigTemp = Kit.Text("", 72, "OnSurface", FontWeights.Light);
    private readonly TextBlock _wBigDesc = Kit.Text("", 18, "OnSurfaceVariant");
    private readonly TextBlock _wPlace = Kit.Text("", 14, "Outline");
    private readonly StackPanel _wDetails = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 24, 0, 0) };

    public DashboardWindow(ShellHost host) : base("top")
    {
        _host = host;
        Title = "WenexaShell tableau de bord";
        _timer.Tick += (_, _) => Tick();
        foreach (var p in new[] { _mProgress, _cpu, _ram, _disk }) p.Style = (Style)Application.Current.FindResource("Bar");
        _ram.SetResourceReference(ForegroundProperty, "Secondary");
        _disk.SetResourceReference(ForegroundProperty, "Tertiary");
        Body.Child = BuildTabs();
        Body.Padding = new Thickness(12, 6, 12, 12);
        _host.Media.Changed += () => { if (IsOpen) UpdateMedia(); };
        // molette sur les onglets = changer d'onglet (comme Caelestia)
        _seek.ValueChanged += v => { _seeking = true; _bPos.Text = Fmt(_host.Media.Length * v); _seekTimer.Stop(); _seekTimer.Start(); };
        _seekTimer.Tick += (_, _) => { _seekTimer.Stop(); _host.Media.Seek(_host.Media.Length * _seek.Value); _seeking = false; };
    }

    private readonly DispatcherTimer _seekTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };

    private UIElement BuildTabs()
    {
        var heads = new Grid { Height = 54, Margin = new Thickness(0, 0, 0, 10) };
        for (int i = 0; i < Tabs.Length; i++)
        {
            heads.ColumnDefinitions.Add(new ColumnDefinition());
            var ic = Kit.Icon(Tabs[i].Glyph, 22, "OnSurfaceVariant");
            var lb = Kit.Text(Tabs[i].Label, 12, "OnSurfaceVariant", FontWeights.Medium);
            ic.HorizontalAlignment = lb.HorizontalAlignment = HorizontalAlignment.Center;
            var st = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            st.Children.Add(ic); st.Children.Add(lb);
            var hit = new Border { Child = st, Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand, CornerRadius = new CornerRadius(14), Margin = new Thickness(4, 0, 4, 4) };
            hit.MouseEnter += (_, _) => hit.SetResourceReference(Border.BackgroundProperty, "SurfaceContainer");
            hit.MouseLeave += (_, _) => hit.Background = Brushes.Transparent;
            int k = i;
            hit.MouseLeftButtonDown += (_, e) => { e.Handled = true; ShowTab(k); };
            Grid.SetColumn(hit, i);
            heads.Children.Add(hit);
            _tabHeads.Add((ic, lb));
        }
        _indicator.SetResourceReference(Border.BackgroundProperty, "Primary");
        _indicator.RenderTransform = _indicatorMove;
        Grid.SetColumnSpan(_indicator, Tabs.Length);
        heads.Children.Add(_indicator);
        var sep = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom, Opacity = 0.6 };
        sep.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh");
        Grid.SetColumnSpan(sep, Tabs.Length);
        heads.Children.Insert(0, sep);
        heads.SizeChanged += (_, _) => MoveIndicator(false);

        foreach (var page in new[] { Build(), BuildMedia(), BuildPerformance(), BuildWeather() })
        {
            page.Visibility = Visibility.Collapsed;
            page.RenderTransform = new TranslateTransform();
            _pages.Children.Add(page);
        }
        _pages.Children[0].Visibility = Visibility.Visible;
        var dock = new DockPanel();
        DockPanel.SetDock(heads, Dock.Top);
        dock.Children.Add(heads);
        dock.Children.Add(_pages);
        dock.PreviewMouseWheel += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && IsInside(d, heads)) { ShowTab(Math.Clamp(_tab + (e.Delta < 0 ? 1 : -1), 0, Tabs.Length - 1)); e.Handled = true; }
        };
        UpdateTabHeads();
        return dock;
    }

    private static bool IsInside(DependencyObject d, DependencyObject parent)
    {
        for (var x = d; x != null; x = VisualTreeHelper.GetParent(x)) if (x == parent) return true;
        return false;
    }

    public void ShowTab(int i)
    {
        if (i == _tab || i < 0 || i >= Tabs.Length) return;
        var oldPage = (FrameworkElement)_pages.Children[_tab];
        var newPage = (FrameworkElement)_pages.Children[i];
        int dir = i > _tab ? 1 : -1;
        _tab = i;
        UpdateTabHeads();
        MoveIndicator(true);
        var dur = Motion.Ms(380);
        var outA = new System.Windows.Media.Animation.DoubleAnimation(1, 0, Motion.Ms(140));
        outA.Completed += (_, _) => { if (_pages.Children.IndexOf(oldPage) != _tab) oldPage.Visibility = Visibility.Collapsed; };
        oldPage.BeginAnimation(OpacityProperty, outA);
        newPage.Visibility = Visibility.Visible;
        newPage.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, dur) { EasingFunction = Motion.EmphasizedDecel });
        ((TranslateTransform)newPage.RenderTransform).BeginAnimation(TranslateTransform.XProperty,
            new System.Windows.Media.Animation.DoubleAnimation(60 * dir, 0, dur) { EasingFunction = Motion.EmphasizedDecel });
        UpdateMedia();
        Tick();
        if (_tab == 3) _ = UpdateWeatherAsync();
    }

    private void UpdateTabHeads()
    {
        for (int i = 0; i < _tabHeads.Count; i++)
        {
            bool on = i == _tab;
            _tabHeads[i].Icon.SetResourceReference(TextBlock.ForegroundProperty, on ? "Primary" : "OnSurfaceVariant");
            _tabHeads[i].Label.SetResourceReference(TextBlock.ForegroundProperty, on ? "Primary" : "OnSurfaceVariant");
        }
    }

    private void MoveIndicator(bool animate)
    {
        if (_indicator.Parent is not Grid g || g.ActualWidth <= 0) return;
        double col = g.ActualWidth / Tabs.Length;
        double x = col * _tab + (col - _indicator.Width) / 2;
        if (!animate) { _indicatorMove.BeginAnimation(TranslateTransform.XProperty, null); _indicatorMove.X = x; return; }
        _indicatorMove.BeginAnimation(TranslateTransform.XProperty, new System.Windows.Media.Animation.DoubleAnimation(x, Motion.Ms(420)) { EasingFunction = Motion.EmphasizedDecel });
    }

    private static string Fmt(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    /// <summary>Lecteur facon Caelestia : pochette ronde qui tourne, visualiseur en cercle, progression autour.</summary>
    private FrameworkElement BuildMedia()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(400) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var coverDisc = new Border { Width = 210, Height = 210, CornerRadius = new CornerRadius(105), ClipToBounds = true, Child = _bigCover };
        coverDisc.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh");
        coverDisc.Clip = new EllipseGeometry(new Point(105, 105), 105, 105);
        coverDisc.RenderTransformOrigin = new Point(0.5, 0.5);
        coverDisc.RenderTransform = _spin;
        var stage = new Grid { Width = 340, Height = 340, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        stage.Children.Add(_radial);
        _coverRing.HorizontalAlignment = HorizontalAlignment.Center; _coverRing.VerticalAlignment = VerticalAlignment.Center;
        stage.Children.Add(_coverRing);
        stage.Children.Add(coverDisc);
        grid.Children.Add(stage);

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 30, 0) };
        _bTitle.TextWrapping = TextWrapping.Wrap; _bTitle.MaxHeight = 72;
        info.Children.Add(_bSource);
        info.Children.Add(_bTitle);
        _bArtist.Margin = new Thickness(0, 6, 0, 0);
        info.Children.Add(_bArtist);
        info.Children.Add(_bAlbum);
        var seekRow = new DockPanel { Margin = new Thickness(0, 28, 0, 0) };
        DockPanel.SetDock(_bPos, Dock.Left); DockPanel.SetDock(_bLen, Dock.Right);
        _bPos.VerticalAlignment = _bLen.VerticalAlignment = _seek.VerticalAlignment = VerticalAlignment.Center;
        seekRow.Children.Add(_bPos); seekRow.Children.Add(_bLen); seekRow.Children.Add(_seek);
        info.Children.Add(seekRow);

        var controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 22, 0, 0) };
        Border Round(UIElement child, double w, double h, string bg)
        {
            var b = new Border { Width = w, Height = h, CornerRadius = new CornerRadius(h / 2), Child = child };
            b.SetResourceReference(Border.BackgroundProperty, bg);
            if (child is FrameworkElement fe) { fe.HorizontalAlignment = HorizontalAlignment.Center; fe.VerticalAlignment = VerticalAlignment.Center; }
            return b;
        }
        var prev = Kit.Ghost(Round(Kit.Icon(Icons.Prev, 26, "OnSurface"), 64, 52, "SurfaceContainer"), () => _host.Media.Previous(), "Précédent", 0);
        var play = Kit.Ghost(Round(_bPlay, 96, 60, "Primary"), () => _host.Media.PlayPause(), "Lecture / pause", 0);
        var next = Kit.Ghost(Round(Kit.Icon(Icons.Next, 26, "OnSurface"), 64, 52, "SurfaceContainer"), () => _host.Media.Next(), "Suivant", 0);
        play.Margin = new Thickness(12, 0, 12, 0);
        controls.Children.Add(prev); controls.Children.Add(play); controls.Children.Add(next);
        info.Children.Add(controls);
        var open = Buttons.Filled(Icons.OpenNew, "Ouvrir le lecteur", () => { Close(animated: true); _host.Command("special.toggle music"); }, primary: false);
        open.HorizontalAlignment = HorizontalAlignment.Center;
        open.Margin = new Thickness(0, 18, 0, 0);
        info.Children.Add(open);
        Grid.SetColumn(info, 1);
        grid.Children.Add(info);
        return grid;
    }

    private FrameworkElement Gauge(Ring ring, TextBlock value, string glyph, string name, TextBlock sub, string brush)
    {
        var center = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var ic = Kit.Icon(glyph, 22, brush); ic.HorizontalAlignment = HorizontalAlignment.Center;
        value.HorizontalAlignment = HorizontalAlignment.Center;
        center.Children.Add(ic); center.Children.Add(value);
        var g = new Grid { Width = 150, Height = 150, HorizontalAlignment = HorizontalAlignment.Center };
        g.Children.Add(ring); g.Children.Add(center);
        var st = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        st.Children.Add(g);
        var n = Kit.Text(name, 15, "OnSurface", FontWeights.Medium); n.HorizontalAlignment = HorizontalAlignment.Center; n.Margin = new Thickness(0, 10, 0, 2);
        sub.HorizontalAlignment = HorizontalAlignment.Center;
        st.Children.Add(n); st.Children.Add(sub);
        return Kit.Card(st, padding: 18);
    }

    private FrameworkElement BuildPerformance()
    {
        var grid = new Grid();
        for (int i = 0; i < 3; i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Place(grid, Gauge(_gCpu, _gCpuT, Icons.Cpu, "Processeur", _gCpuSub, "Primary"), 0, 0);
        Place(grid, Gauge(_gRam, _gRamT, Icons.Memory, "Mémoire", _gRamSub, "Secondary"), 1, 0);
        Place(grid, Gauge(_gDisk, _gDiskT, Icons.Storage, "Disque", _gDiskSub, "Tertiary"), 2, 0);
        var net = new Grid();
        net.ColumnDefinitions.Add(new ColumnDefinition()); net.ColumnDefinitions.Add(new ColumnDefinition());
        FrameworkElement Speed(string glyph, string label, TextBlock value, string brush)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            var ic = Kit.Icon(glyph, 30, brush); ic.VerticalAlignment = VerticalAlignment.Center;
            var t = new StackPanel { Margin = new Thickness(12, 0, 0, 0) };
            t.Children.Add(Kit.Text(label, 12, "OnSurfaceVariant")); t.Children.Add(value);
            row.Children.Add(ic); row.Children.Add(t);
            return row;
        }
        var d = Speed(Icons.ArrowDown, "Réception", _pDown, "Primary");
        var u = Speed(Icons.ArrowUp, "Envoi", _pUp, "Secondary");
        Grid.SetColumn(u, 1);
        net.Children.Add(d); net.Children.Add(u);
        var card = Kit.Card(net, padding: 18);
        Grid.SetRow(card, 1); Grid.SetColumnSpan(card, 3);
        grid.Children.Add(card);
        return grid;
    }

    private FrameworkElement BuildWeather()
    {
        var st = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        _wBigIcon.VerticalAlignment = VerticalAlignment.Center;
        var t = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24, 0, 0, 0) };
        _wBigTemp.TextTrimming = TextTrimming.None;
        t.Children.Add(_wBigTemp); t.Children.Add(_wBigDesc); t.Children.Add(_wPlace);
        row.Children.Add(_wBigIcon); row.Children.Add(t);
        st.Children.Add(row);
        st.Children.Add(_wDetails);
        return st;
    }

    private UIElement WeatherChip(string glyph, string label, string value)
    {
        var s = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        var ic = Kit.Icon(glyph, 22, "Primary"); ic.HorizontalAlignment = HorizontalAlignment.Center;
        var v = Kit.Text(value, 18, "OnSurface", FontWeights.Medium); v.HorizontalAlignment = HorizontalAlignment.Center;
        var l = Kit.Text(label, 12, "OnSurfaceVariant"); l.HorizontalAlignment = HorizontalAlignment.Center;
        s.Children.Add(ic); s.Children.Add(v); s.Children.Add(l);
        var card = Kit.Card(s, padding: 14);
        card.Width = 130; card.Margin = new Thickness(6, 0, 6, 0);
        return card;
    }

    private FrameworkElement Build()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // profil
        var avatar = new Border { Width = 64, Height = 64, CornerRadius = new CornerRadius(32), Cursor = System.Windows.Input.Cursors.Hand, ToolTip = "Paramètres de WenexaShell" };
        avatar.SetResourceReference(Border.BackgroundProperty, "PrimaryContainer");
        if (ProfilePicture() is { } pic)
        {
            avatar.Child = new Image { Source = pic, Stretch = Stretch.UniformToFill };
            avatar.Clip = new EllipseGeometry(new Point(32, 32), 32, 32);
        }
        else avatar.Child = Kit.Icon(Icons.Person, 38, "OnPrimaryContainer");
        avatar.MouseLeftButtonUp += (_, _) => { Close(animated: false); _host.Command("settings.open"); };
        var who = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        who.Children.Add(Kit.Text(Environment.UserName, 18, "OnSurface", FontWeights.Medium));
        who.Children.Add(Kit.Text(Environment.MachineName, 12, "OnSurfaceVariant"));
        who.Children.Add(_uptime);
        var profile = new StackPanel { Orientation = Orientation.Horizontal };
        profile.Children.Add(avatar);
        profile.Children.Add(who);
        Place(grid, Kit.Card(profile), 0, 0);

        // heure
        var clock = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _time.HorizontalAlignment = _date.HorizontalAlignment = HorizontalAlignment.Center;
        _time.TextTrimming = TextTrimming.None;
        clock.Children.Add(_time);
        clock.Children.Add(_date);
        Place(grid, Kit.Card(clock, padding: 10), 1, 0);

        // météo
        var weather = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        weather.Children.Add(_wIcon);
        var wt = new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        wt.Children.Add(_wTemp);
        wt.Children.Add(_wDesc);
        weather.Children.Add(wt);
        Place(grid, Kit.Card(weather), 2, 0);

        // calendrier
        var calHead = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var prev = Kit.Ghost(Kit.Icon(Icons.Left, 20), () => { _calOffset--; UpdateCalendar(); }, "Mois précédent", 3);
        var next = Kit.Ghost(Kit.Icon(Icons.Right, 20), () => { _calOffset++; UpdateCalendar(); }, "Mois suivant", 3);
        DockPanel.SetDock(prev, Dock.Left); DockPanel.SetDock(next, Dock.Right);
        _calTitle.HorizontalAlignment = HorizontalAlignment.Center;
        _calTitle.VerticalAlignment = VerticalAlignment.Center;
        calHead.Children.Add(prev); calHead.Children.Add(next); calHead.Children.Add(_calTitle);
        var cal = new DockPanel();
        DockPanel.SetDock(calHead, Dock.Top);
        cal.Children.Add(calHead);
        cal.Children.Add(_cal);
        Place(grid, Kit.Card(cal, padding: 12), 0, 1);

        // musique
        var coverBox = new Border { Width = 96, Height = 96, CornerRadius = new CornerRadius(16), ClipToBounds = true, Child = _cover };
        coverBox.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh");
        coverBox.Clip = new RectangleGeometry(new Rect(0, 0, 96, 96), 16, 16);
        var mText = new StackPanel { Margin = new Thickness(14, 4, 0, 0) };
        mText.Children.Add(_mTitle);
        mText.Children.Add(_mArtist);
        var top = new DockPanel();
        DockPanel.SetDock(coverBox, Dock.Left);
        top.Children.Add(coverBox);
        top.Children.Add(mText);
        var playBg = new Border { Width = 52, Height = 52, CornerRadius = new CornerRadius(26), Child = _playIcon };
        playBg.SetResourceReference(Border.BackgroundProperty, "Primary");
        var controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
        controls.Children.Add(Kit.Ghost(Kit.Icon(Icons.Prev, 28), () => _host.Media.Previous(), "Précédent"));
        var play = Kit.Ghost(playBg, () => _host.Media.PlayPause(), "Lecture / pause", 2);
        play.Margin = new Thickness(14, 0, 14, 0);
        controls.Children.Add(play);
        controls.Children.Add(Kit.Ghost(Kit.Icon(Icons.Next, 28), () => _host.Media.Next(), "Suivant"));
        _mProgress.Margin = new Thickness(0, 14, 0, 0);
        _mProgress.Height = 6;
        var media = new StackPanel();
        media.Children.Add(top);
        media.Children.Add(_mProgress);
        media.Children.Add(controls);
        media.Children.Add(_viz);
        Place(grid, Kit.Card(media), 1, 1);

        // performances
        var perf = new StackPanel();
        void Row(string glyph, string name, ProgressBar bar, TextBlock txt, string brush)
        {
            var head = new DockPanel { Margin = new Thickness(0, 6, 0, 4) };
            var ic = Kit.Icon(glyph, 18, brush);
            DockPanel.SetDock(ic, Dock.Left);
            var label = Kit.Text(name, 13, "OnSurface", FontWeights.Medium);
            label.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(txt, Dock.Right);
            head.Children.Add(ic); head.Children.Add(txt); head.Children.Add(label);
            perf.Children.Add(head);
            perf.Children.Add(bar);
        }
        Row(Icons.Cpu, "Processeur", _cpu, _cpuText, "Primary");
        Row(Icons.Memory, "Mémoire", _ram, _ramText, "Secondary");
        Row(Icons.Storage, "Disque", _disk, _diskText, "Tertiary");
        var net = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        net.Children.Add(Kit.Icon(Icons.Speed, 18, "OnSurfaceVariant"));
        _netText.Margin = new Thickness(8, 0, 0, 0);
        net.Children.Add(_netText);
        perf.Children.Add(net);
        Place(grid, Kit.Card(perf), 2, 1);
        return grid;
    }

    private static void Place(Grid g, UIElement e, int col, int row)
    {
        Grid.SetColumn(e, col); Grid.SetRow(e, row);
        g.Children.Add(e);
    }

    protected override void OnOpening()
    {
        _calOffset = 0;
        UpdateCalendar();
        Tick();
        _ = UpdateWeatherAsync();
    }

    protected override void OnOpened() { _timer.Start(); UpdateMedia(); }
    protected override void OnClosing() { _timer.Stop(); _viz.Stop(); _radial.Stop(); _spin.BeginAnimation(RotateTransform.AngleProperty, null); }

    /// <summary>profile.png a cote de la configuration, sinon la photo du compte Windows.</summary>
    private static ImageSource? ProfilePicture()
    {
        try
        {
            var custom = System.IO.Path.Combine(Paths.ConfigDir, "profile.png");
            string? path = System.IO.File.Exists(custom) ? custom : null;
            if (path == null)
            {
                var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\AccountPicture\Users\{sid}");
                foreach (var name in new[] { "Image192", "Image240", "Image448", "Image96" })
                    if (key?.GetValue(name) is string p && System.IO.File.Exists(p)) { path = p; break; }
            }
            if (path == null) return null;
            var img = new System.Windows.Media.Imaging.BitmapImage();
            img.BeginInit();
            img.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            img.DecodePixelWidth = 128;
            img.UriSource = new Uri(path);
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch { return null; }
    }

    private void Tick()
    {
        var now = DateTime.Now;
        _time.Text = now.ToString(App.Config.Bar.Clock24h ? "HH:mm" : "hh:mm tt", Fr);
        var d = now.ToString("dddd d MMMM yyyy", Fr);
        _date.Text = char.ToUpper(d[0]) + d[1..];
        var up = SystemStats.Uptime;
        _uptime.Text = up.TotalHours >= 24 ? $"Allumé depuis {(int)up.TotalDays} j {up.Hours} h" : $"Allumé depuis {(int)up.TotalHours} h {up.Minutes:00}";

        _stats.Refresh();
        _cpu.Value = _stats.Cpu; _cpuText.Text = $"{_stats.Cpu:P0}";
        _ram.Value = _stats.Memory; _ramText.Text = $"{_stats.MemoryUsedGb:0.0} / {_stats.MemoryTotalGb:0} Go";
        _disk.Value = _stats.Disk; _diskText.Text = $"{_stats.DiskFreeGb:0} Go libres";
        _netText.Text = $"↓ {Speed(_stats.DownKbps)}    ↑ {Speed(_stats.UpKbps)}";

        var m = _host.Media;
        double frac = m.Length.TotalSeconds > 0 ? Math.Clamp(m.Position.TotalSeconds / m.Length.TotalSeconds, 0, 1) : 0;
        _mProgress.Value = frac;
        _coverRing.Value = frac;
        if (!_seeking)
        {
            _seek.Value = frac;
            _bPos.Text = Fmt(m.Position);
        }
        _bLen.Text = Fmt(m.Length);

        _gCpu.Value = _stats.Cpu; _gCpuT.Text = $"{_stats.Cpu * 100:0}%"; _gCpuSub.Text = $"{Environment.ProcessorCount} cœurs logiques";
        _gRam.Value = _stats.Memory; _gRamT.Text = $"{_stats.Memory * 100:0}%"; _gRamSub.Text = $"{_stats.MemoryUsedGb:0.0} / {_stats.MemoryTotalGb:0} Go";
        _gDisk.Value = _stats.Disk; _gDiskT.Text = $"{_stats.Disk * 100:0}%"; _gDiskSub.Text = $"{_stats.DiskFreeGb:0} Go libres";
        _pDown.Text = Speed(_stats.DownKbps); _pUp.Text = Speed(_stats.UpKbps);
    }

    private static string Speed(double kbps) => kbps >= 1024 ? $"{kbps / 1024:0.0} Mo/s" : $"{kbps:0} Ko/s";

    private void UpdateMedia()
    {
        var m = _host.Media;
        _mTitle.Text = m.HasMedia ? m.Title : "Rien en lecture";
        _mArtist.Text = m.HasMedia ? m.Artist : "Lance de la musique (Spotify, YouTube...)";
        _cover.Source = m.Cover;
        _playIcon.Text = m.Playing ? Icons.Pause : Icons.Play;
        _bPlay.Text = m.Playing ? Icons.Pause : Icons.Play;
        _bigCover.Source = m.Cover;
        _bTitle.Text = m.HasMedia ? m.Title : "Rien en lecture";
        _bArtist.Text = m.HasMedia ? m.Artist : "Lance quelque chose pour le voir ici !";
        _bAlbum.Text = m.HasMedia ? m.Album : "";
        _bSource.Text = m.HasMedia ? (m.Source.Contains("spotify", StringComparison.OrdinalIgnoreCase) ? "SPOTIFY" : m.Source.Split('!', '.', '_').FirstOrDefault(x => x.Length > 2)?.ToUpperInvariant() ?? "") : "";
        // la pochette tourne doucement pendant la lecture, comme un disque
        if (IsOpen && _tab == 1 && m.Playing)
        {
            _radial.Start();
            if (_spin.HasAnimatedProperties == false)
                _spin.BeginAnimation(RotateTransform.AngleProperty, new System.Windows.Media.Animation.DoubleAnimation(_spin.Angle, _spin.Angle + 360, TimeSpan.FromSeconds(24)) { RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever });
        }
        else
        {
            _radial.Stop();
            double a = _spin.Angle % 360;
            _spin.BeginAnimation(RotateTransform.AngleProperty, null);
            _spin.Angle = a;
        }
        if (IsOpen && m.Playing && App.Config.Dashboard.ShowVisualizer) _viz.Start(); else _viz.Stop();
        _viz.Visibility = App.Config.Dashboard.ShowVisualizer ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task UpdateWeatherAsync()
    {
        string city = App.Config.Dashboard.WeatherLocation;
        if (string.IsNullOrWhiteSpace(city))
        {
            _wIcon.Text = Icons.Sunny;
            _wTemp.Text = "Météo";
            _wDesc.Text = "Ajoute ta ville dans\nles paramètres (Météo)";
            return;
        }
        var w = _host.Weather;
        if (w.Temperature == null) { _wTemp.Text = "…"; _wDesc.Text = city; }
        if (await w.RefreshAsync(city) && w.Temperature is double t)
        {
            var (icon, text) = WeatherService.Describe(w.Code);
            _wIcon.Text = icon;
            _wTemp.Text = $"{t:0}°";
            _wDesc.Text = $"{text} · {w.Place}\n{w.Min:0}° / {w.Max:0}° · {w.Humidity} %";
            _wBigIcon.Text = icon; _wBigTemp.Text = $"{t:0}°"; _wBigDesc.Text = text; _wPlace.Text = w.Place;
            _wDetails.Children.Clear();
            _wDetails.Children.Add(WeatherChip(Icons.South, "Minimum", $"{w.Min:0}°"));
            _wDetails.Children.Add(WeatherChip(Icons.North, "Maximum", $"{w.Max:0}°"));
            _wDetails.Children.Add(WeatherChip(Icons.Water, "Humidité", $"{w.Humidity} %"));
        }
        else { _wTemp.Text = "—"; _wDesc.Text = "Météo indisponible"; }
    }

    private void UpdateCalendar()
    {
        var today = DateTime.Today;
        var first = new DateTime(today.Year, today.Month, 1).AddMonths(_calOffset);
        var title = first.ToString("MMMM yyyy", Fr);
        _calTitle.Text = char.ToUpper(title[0]) + title[1..];
        _cal.Children.Clear();
        foreach (var dn in new[] { "L", "M", "M", "J", "V", "S", "D" })
        {
            var t = Kit.Text(dn, 12, "Outline", FontWeights.Medium);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            _cal.Children.Add(t);
        }
        int shift = ((int)first.DayOfWeek + 6) % 7; // lundi en premier
        for (int i = 0; i < shift; i++) _cal.Children.Add(new Border());
        int days = DateTime.DaysInMonth(first.Year, first.Month);
        for (int d = 1; d <= days; d++)
        {
            bool isToday = first.Year == today.Year && first.Month == today.Month && d == today.Day;
            var t = Kit.Text(d.ToString(), 13, isToday ? "OnPrimary" : "OnSurface", isToday ? FontWeights.SemiBold : FontWeights.Normal);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            t.VerticalAlignment = VerticalAlignment.Center;
            var b = new Border { Child = t, Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Margin = new Thickness(1) };
            if (isToday) b.SetResourceReference(Border.BackgroundProperty, "Primary");
            _cal.Children.Add(b);
        }
    }
}
