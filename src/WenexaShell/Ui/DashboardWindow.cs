using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using WenexaShell.Core;
using WenexaShell.Services;

namespace WenexaShell.Ui;

/// <summary>Tableau de bord (Win+N) : profil, heure, météo, calendrier, musique, performances.</summary>
public sealed class DashboardWindow : PanelWindow
{
    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
    // glyphes Material Icons Round absents de Core/Icons.cs
    private const string GlyphGpu = "\ue338", GlyphNetwork = "\ue8d5", GlyphDiskIo = "\ue623", GlyphChart = "\ue6e1",
        GlyphHour = "\ue8b5", GlyphWeek = "\ue935", GlyphAlbum = "\ue019";

    private readonly ShellHost _host;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly PerfSampler _perf = new();

    private readonly TextBlock _uptime = Kit.Text("", 13, "OnSurfaceVariant");
    private readonly TextBlock _time = Kit.Text("", 54, "Primary", FontWeights.Medium);
    private readonly TextBlock _date = Kit.Text("", 15, "OnSurfaceVariant");
    private readonly TextBlock _wIcon = Kit.Icon(Icons.Cloud, 46, "Tertiary");
    private readonly TextBlock _wTemp = Kit.Text("", 30, "OnSurface", FontWeights.Medium);
    private readonly TextBlock _wDesc = Kit.Text("", 13, "OnSurfaceVariant");
    private readonly TextBlock _calTitle = Kit.Text("", 15, "OnSurface", FontWeights.Medium);
    private readonly UniformGrid _cal = new() { Columns = 7 };
    private readonly Image _cover = new() { Width = 96, Height = 96, Stretch = Stretch.UniformToFill };
    private readonly TextBlock _coverNote = Kit.Icon(Icons.Music, 46, "OnSurfaceVariant");
    private readonly Image _coverApp = new() { Width = 22, Height = 22 };
    private readonly Border _coverAppBadge = new() { Width = 30, Height = 30, CornerRadius = new CornerRadius(15), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 3, 3) };
    private readonly TextBlock _mTitle = Kit.Text("Rien en lecture", 15, "OnSurface", FontWeights.Medium);
    private readonly TextBlock _mArtist = Kit.Text("", 13, "OnSurfaceVariant");
    private readonly TextBlock _playIcon = Kit.Icon(Icons.Play, 26, "OnPrimary");
    private readonly ProgressBar _mProgress = new();
    private readonly ProgressBar _cpu = new(), _ram = new(), _disk = new();
    private readonly TextBlock _cpuText = Kit.Text("", 12, "OnSurfaceVariant"), _ramText = Kit.Text("", 12, "OnSurfaceVariant"),
        _diskText = Kit.Text("", 12, "OnSurfaceVariant"), _netText = Kit.Text("", 12, "OnSurfaceVariant");
    private int _calOffset;
    private readonly Visualizer _viz = new(24) { Height = 34, Margin = new Thickness(0, 12, 0, 0) };

    protected override Size PanelSize => new(1100, 600);

    // onglets facon Caelestia : Tableau de bord, Media, Performances, Meteo
    private static readonly (string Glyph, string Label)[] Tabs =
        [(Icons.Dashboard, "Tableau de bord"), (Icons.Music, "Média"), (Icons.Speed, "Performances"), (Icons.Cloud, "Météo")];
    private readonly Grid _pages = new() { Height = 500, ClipToBounds = true };
    private readonly List<(TextBlock Icon, TextBlock Label)> _tabHeads = new();
    private readonly Border _indicator = new() { Height = 3, Width = 64, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom };
    private readonly TranslateTransform _indicatorMove = new();
    private int _tab;

    // page Media
    private readonly Image _bigCover = new() { Stretch = Stretch.UniformToFill };
    private readonly TextBlock _bigNote = Kit.Icon(Icons.Music, 96, "OnSurfaceVariant");
    private readonly Image _bigApp = new() { Width = 26, Height = 26 };
    // badge pose sur l'anneau, en bas a droite (45°), avec une bordure couleur du fond qui coupe l'anneau
    private readonly Border _bigAppBadge = new() { Width = 46, Height = 46, CornerRadius = new CornerRadius(23), BorderThickness = new Thickness(4), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(166, 166, 0, 0) };
    private readonly RadialVisualizer _radial = new(96) { Width = 340, Height = 340, Inner = 244 };
    // progression du morceau : anneau fin colle a la pochette, qui part du haut
    private readonly Ring _coverRing = new() { Width = 236, Height = 236, Thickness = 4, Sweep = 360, StartAngle = -90, TrackKey = "SurfaceHighest" };
    private readonly TextBlock _bTitle = Kit.Text("", 26, "OnSurface", FontWeights.SemiBold);
    private readonly TextBlock _bArtist = Kit.Text("", 16, "Primary", FontWeights.Medium);
    private readonly TextBlock _bAlbum = Kit.Text("", 13, "OnSurfaceVariant");
    private readonly TextBlock _bSource = Kit.Text("", 12, "Outline");
    private readonly TextBlock _bPos = Kit.Text("0:00", 12, "OnSurfaceVariant"), _bLen = Kit.Text("0:00", 12, "OnSurfaceVariant");
    private readonly Track _seek = new(8) { Margin = new Thickness(10, 0, 10, 0) };
    // volume de l'appli qui joue (melangeur de Windows), comme le lecteur de Caelestia
    private readonly Track _appVol = new(10) { Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _appVolIcon = Kit.Icon(Icons.VolumeUp, 20, "Primary");
    private readonly TextBlock _appVolText = Kit.Text("", 12, "OnSurfaceVariant");
    private FrameworkElement? _appVolRow;
    private bool _appVolBusy, _appVolDragging, _appVolMaster;
    private readonly DispatcherTimer _appVolCommit = new() { Interval = TimeSpan.FromMilliseconds(60) };
    private readonly TextBlock _bPlay = Kit.Icon(Icons.Play, 34, "OnPrimary");
    private readonly RotateTransform _spin = new();
    private bool _seeking;

    // page Performances : jauges rondes + graphiques des 60 dernieres secondes
    private readonly Ring _gCpu = Gauge("Primary"), _gGpu = Gauge("Tertiary"), _gRam = Gauge("Secondary"), _gDisk = Gauge("Primary");
    private readonly TextBlock _gCpuT = Big(), _gGpuT = Big(), _gRamT = Big(), _gDiskT = Big();
    private readonly TextBlock _gCpuA = Line(), _gCpuB = Line(true), _gGpuA = Line(), _gGpuB = Line(true),
        _gRamA = Line(), _gRamB = Line(true), _gDiskA = Line(), _gDiskB = Line(true);
    private readonly LiveChart _cCpu = new(60, "Primary"), _cGpu = new(60, "Tertiary", "Secondary"), _cRam = new(60, "Secondary"),
        _cNet = new(60, "Primary", "Secondary") { FixedMax = null, MinAutoMax = 64, Binary = true },
        _cDisk = new(60, "Tertiary", "Primary") { FixedMax = null, MinAutoMax = 1024, Binary = true };
    private readonly TextBlock _vCpu = Value("Primary"), _vGpu = Value("Tertiary"), _vGpuMem = Value("Secondary"), _vRam = Value("Secondary"),
        _vDown = Value("Primary"), _vUp = Value("Secondary"), _vRead = Value("Tertiary"), _vWrite = Value("Primary");
    private readonly TextBlock _sCpu = Sub(), _sGpu = Sub(), _sRam = Sub(), _sNet = Sub(), _sDisk = Sub();

    // page Meteo
    private readonly Grid _wContent = new();
    private readonly Border _wMessage = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _wMsgIcon = Kit.Icon(Icons.Cloud, 64, "Primary"), _wMsgTitle = Kit.Text("", 20, "OnSurface", FontWeights.Medium), _wMsgText = Kit.Text("", 13, "OnSurfaceVariant");
    private readonly TextBlock _wBigIcon = Kit.Icon(Icons.Cloud, 92, "Primary");
    private readonly TextBlock _wBigTemp = Kit.Text("", 62, "OnSurface", FontWeights.Light);
    private readonly TextBlock _wBigDesc = Kit.Text("", 16, "OnSurface", FontWeights.Medium);
    private readonly TextBlock _wFeels = Kit.Text("", 13, "OnSurfaceVariant"), _wMinMax = Kit.Text("", 13, "OnSurfaceVariant");
    private readonly TextBlock _wPlace = Kit.Text("", 13, "OnSurfaceVariant", FontWeights.Medium), _wUpdated = Kit.Text("", 11, "Outline");
    private readonly List<(TextBlock Icon, TextBlock Value, TextBlock Sub)> _wTiles = new();
    private readonly RotateTransform _windArrow = new();
    private readonly HourlyStrip _hourly = new();
    private readonly ScrollViewer _hourlyScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly UniformGrid _daily = new() { Columns = 1 };
    private bool _weatherBusy;

    public DashboardWindow(ShellHost host) : base("top")
    {
        _host = host;
        Title = "WenexaShell tableau de bord";
        _timer.Tick += (_, _) => Tick();
        foreach (var p in new[] { _mProgress, _cpu, _ram, _disk }) p.Style = (Style)Application.Current.FindResource("Bar");
        _ram.SetResourceReference(ForegroundProperty, "Secondary");
        _disk.SetResourceReference(ForegroundProperty, "Tertiary");
        _cNet.ScaleLabel = Speed;
        _cDisk.ScaleLabel = Speed;
        Body.Child = BuildTabs();
        Body.Padding = new Thickness(12, 6, 12, 12);
        _host.Media.Changed += () => { if (IsOpen) UpdateMedia(); };
        _host.Weather.Updated += () => { if (IsOpen) UpdateWeatherUi(); };
        _seek.ValueChanged += v => { _seeking = true; _bPos.Text = Fmt(_host.Media.Length * v); _seekTimer.Stop(); _seekTimer.Start(); };
        _seekTimer.Tick += (_, _) => { _seekTimer.Stop(); _host.Media.Seek(_host.Media.Length * _seek.Value); _seeking = false; };
        // historique leger en continu (processeur, memoire, reseau, disque) ; la carte graphique seulement tableau de bord ouvert
        _perf.Sampled += OnSample;
        _perf.Start();
    }

    private readonly DispatcherTimer _seekTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };

    private static Ring Gauge(string brush) => new() { Width = 92, Height = 92, Thickness = 9, BrushKey = brush };
    private static TextBlock Big() { var t = Kit.Text("–", 20, "OnSurface", FontWeights.SemiBold); t.TextTrimming = TextTrimming.None; return t; }
    private static TextBlock Line(bool faint = false) => Kit.Text("", 12, faint ? "Outline" : "OnSurfaceVariant");
    private static TextBlock Value(string brush) { var t = Kit.Text("–", 15, brush, FontWeights.SemiBold); t.TextTrimming = TextTrimming.None; return t; }
    private static TextBlock Sub() => Kit.Text("", 11.5, "Outline");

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
        // molette sur les onglets = changer d'onglet (comme Caelestia)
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
        var outA = new DoubleAnimation(1, 0, Motion.Ms(140));
        outA.Completed += (_, _) => { if (_pages.Children.IndexOf(oldPage) != _tab) oldPage.Visibility = Visibility.Collapsed; };
        oldPage.BeginAnimation(OpacityProperty, outA);
        newPage.Visibility = Visibility.Visible;
        newPage.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = Motion.EmphasizedDecel });
        ((TranslateTransform)newPage.RenderTransform).BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(60 * dir, 0, dur) { EasingFunction = Motion.EmphasizedDecel });
        UpdateMedia();
        Tick();
        if (_perf.Last is { } s) ShowSample(s);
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
        _indicatorMove.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(x, Motion.Ms(420)) { EasingFunction = Motion.EmphasizedDecel });
    }

    private static string Fmt(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    // ------------------------------------------------------------------ Media

    /// <summary>Lecteur facon Caelestia : pochette ronde qui tourne, visualiseur en cercle, progression autour.</summary>
    private FrameworkElement BuildMedia()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(420) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // disque : note de musique tant qu'il n'y a pas de pochette
        _bigNote.HorizontalAlignment = HorizontalAlignment.Center; _bigNote.VerticalAlignment = VerticalAlignment.Center;
        var discContent = new Grid();
        discContent.Children.Add(_bigNote);
        discContent.Children.Add(_bigCover);
        var coverDisc = new Border { Width = 220, Height = 220, CornerRadius = new CornerRadius(110), ClipToBounds = true, Child = discContent };
        coverDisc.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh");
        coverDisc.Clip = new EllipseGeometry(new Point(110, 110), 110, 110);
        // ombre douce sous la pochette (sur un disque separe : le disque qui tourne est decoupe)
        var shadow = new Border { Width = 220, Height = 220, CornerRadius = new CornerRadius(110), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 36, ShadowDepth = 6, Direction = 270, Opacity = 0.55, Color = Colors.Black } };
        shadow.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh");
        coverDisc.RenderTransformOrigin = new Point(0.5, 0.5);
        coverDisc.RenderTransform = _spin;
        var stage = new Grid { Width = 340, Height = 340, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        stage.Children.Add(_radial);
        _coverRing.HorizontalAlignment = HorizontalAlignment.Center; _coverRing.VerticalAlignment = VerticalAlignment.Center;
        stage.Children.Add(_coverRing);
        stage.Children.Add(shadow);
        coverDisc.HorizontalAlignment = HorizontalAlignment.Center; coverDisc.VerticalAlignment = VerticalAlignment.Center;
        stage.Children.Add(coverDisc);
        // icone de l'appli qui joue, en badge (ne tourne pas)
        _bigApp.HorizontalAlignment = HorizontalAlignment.Center; _bigApp.VerticalAlignment = VerticalAlignment.Center;
        _bigAppBadge.Child = _bigApp;
        _bigAppBadge.SetResourceReference(Border.BackgroundProperty, "SurfaceContainer");
        _bigAppBadge.SetResourceReference(Border.BorderBrushProperty, "Surface");
        _bigAppBadge.Visibility = Visibility.Collapsed;
        stage.Children.Add(_bigAppBadge);
        grid.Children.Add(stage);

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 40, 0) };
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
        // curseur de volume de l'appli
        var volRow = new DockPanel { Width = 340, Margin = new Thickness(0, 20, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed };
        var muteBtn = Kit.Ghost(_appVolIcon, () =>
        {
            if (_appVolMaster) { _host.Audio?.ToggleMute(); RefreshAppVolume(); return; }
            var src = _host.Media.Source;
            Task.Run(() => AppVolume.ToggleMute(src)).ContinueWith(_ => Dispatcher.BeginInvoke(RefreshAppVolume));
        }, "Couper / remettre le son", 4);
        DockPanel.SetDock(muteBtn, Dock.Left);
        _appVolText.Width = 38; _appVolText.TextAlignment = TextAlignment.Right; _appVolText.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(_appVolText, Dock.Right);
        volRow.Children.Add(muteBtn); volRow.Children.Add(_appVolText); volRow.Children.Add(_appVol);

        _appVolRow = volRow;
        _appVol.ValueChanged += v =>
        {
            if (_appVolBusy) return;
            _appVolDragging = true;
            _appVolText.Text = $"{Math.Round(v * 100)} %";
            _appVolIcon.Text = v <= 0.001 ? Icons.VolumeOff : v < 0.5 ? Icons.VolumeDown : Icons.VolumeUp;
            _appVolCommit.Stop(); _appVolCommit.Start();
        };
        _appVolCommit.Tick += (_, _) =>
        {
            _appVolCommit.Stop();
            float val = (float)_appVol.Value;
            if (_appVolMaster && _host.Audio is { } a) { a.Change(val - a.Volume); _appVolDragging = false; return; }
            var src = _host.Media.Source;
            Task.Run(() => AppVolume.Set(src, val)).ContinueWith(_ => Dispatcher.BeginInvoke(() => _appVolDragging = false));
        };
        info.Children.Add(volRow);
        var open = Buttons.Filled(Icons.OpenNew, "Ouvrir le lecteur", () => { Close(animated: true); _host.Command("special.toggle music"); }, primary: false);
        open.HorizontalAlignment = HorizontalAlignment.Center;
        open.Margin = new Thickness(0, 18, 0, 0);
        info.Children.Add(open);
        Grid.SetColumn(info, 1);
        grid.Children.Add(info);
        return grid;
    }

    // ------------------------------------------------------------------ Performances

    /// <summary>Carte avec jauge ronde : valeur au centre, nom et deux lignes de details a droite.</summary>
    private static FrameworkElement GaugeCard(Ring ring, TextBlock value, string glyph, string brush, string name, TextBlock a, TextBlock b)
    {
        var g = new Grid { Width = 92, Height = 92 };
        value.HorizontalAlignment = HorizontalAlignment.Center; value.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(ring); g.Children.Add(value);
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        var ic = Kit.Icon(glyph, 18, brush); ic.VerticalAlignment = VerticalAlignment.Center;
        var n = Kit.Text(name, 15, "OnSurface", FontWeights.Medium); n.Margin = new Thickness(6, 0, 0, 0); n.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(ic); head.Children.Add(n);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        text.Children.Add(head); text.Children.Add(a); text.Children.Add(b);
        b.Margin = new Thickness(0, 2, 0, 0);
        var dock = new DockPanel();
        DockPanel.SetDock(g, Dock.Left);
        dock.Children.Add(g); dock.Children.Add(text);
        return Kit.Card(dock, padding: 12);
    }

    /// <summary>Carte avec graphique : titre, valeurs actuelles (couleur de chaque courbe), resume et graphe.</summary>
    private static FrameworkElement ChartCard(string glyph, string brush, string title, LiveChart chart, TextBlock sub, params (string Legend, TextBlock Value)[] values)
    {
        var head = new DockPanel();
        var ic = Kit.Icon(glyph, 18, brush); ic.VerticalAlignment = VerticalAlignment.Center;
        var t = Kit.Text(title, 14, "OnSurface", FontWeights.Medium); t.Margin = new Thickness(8, 0, 0, 0); t.VerticalAlignment = VerticalAlignment.Center;
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var (legend, v) in values)
        {
            if (legend.Length > 0)
            {
                var l = Kit.Text(legend, 11.5, "OnSurfaceVariant"); l.VerticalAlignment = VerticalAlignment.Bottom; l.Margin = new Thickness(12, 0, 4, 1);
                right.Children.Add(l);
            }
            else v.Margin = new Thickness(12, 0, 0, 0);
            v.VerticalAlignment = VerticalAlignment.Center;
            right.Children.Add(v);
        }
        DockPanel.SetDock(ic, Dock.Left); DockPanel.SetDock(right, Dock.Right);
        head.Children.Add(ic); head.Children.Add(right); head.Children.Add(t);
        sub.Margin = new Thickness(0, 2, 0, 6);
        var dock = new DockPanel();
        DockPanel.SetDock(head, Dock.Top); DockPanel.SetDock(sub, Dock.Top);
        dock.Children.Add(head); dock.Children.Add(sub);
        // le graphe deborde dans le rembourrage de la carte pour aller jusqu'aux bords (comme Caelestia)
        var chartHost = new Border { Child = chart, Margin = new Thickness(-14, 0, -14, -14), ClipToBounds = true, CornerRadius = new CornerRadius(0, 0, 18, 18) };
        chartHost.SizeChanged += (_, e) => chartHost.Clip = new RectangleGeometry(new Rect(0, -40, e.NewSize.Width, e.NewSize.Height + 40), 18, 18);
        dock.Children.Add(chartHost);
        return Kit.Card(dock, padding: 14);
    }

    private FrameworkElement BuildPerformance()
    {
        var grid = new Grid();
        for (int i = 0; i < 3; i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var gauges = new UniformGrid { Columns = 4, Rows = 1 };
        gauges.Children.Add(GaugeCard(_gCpu, _gCpuT, Icons.Cpu, "Primary", "Processeur", _gCpuA, _gCpuB));
        gauges.Children.Add(GaugeCard(_gGpu, _gGpuT, GlyphGpu, "Tertiary", "GPU", _gGpuA, _gGpuB));
        gauges.Children.Add(GaugeCard(_gRam, _gRamT, Icons.Memory, "Secondary", "Mémoire", _gRamA, _gRamB));
        gauges.Children.Add(GaugeCard(_gDisk, _gDiskT, Icons.Storage, "Primary", "Stockage", _gDiskA, _gDiskB));
        Grid.SetColumnSpan(gauges, 3);
        grid.Children.Add(gauges);
        _gCpuA.Text = HardwareInfo.CpuShortName;
        _gGpuA.Text = HardwareInfo.GpuShortName;
        _gCpuA.ToolTip = HardwareInfo.CpuName; _gGpuA.ToolTip = HardwareInfo.GpuName;

        Place(grid, ChartCard(Icons.Cpu, "Primary", "Processeur", _cCpu, _sCpu, ("", _vCpu)), 0, 1);
        Place(grid, ChartCard(GlyphGpu, "Tertiary", "Carte graphique", _cGpu, _sGpu, ("Calcul", _vGpu), ("Vidéo", _vGpuMem)), 1, 1);
        Place(grid, ChartCard(Icons.Memory, "Secondary", "Mémoire", _cRam, _sRam, ("", _vRam)), 2, 1);
        var net = ChartCard(GlyphNetwork, "Primary", "Réseau", _cNet, _sNet, ("Réception", _vDown), ("Envoi", _vUp));
        Place(grid, net, 0, 2);
        Grid.SetColumnSpan(net, 2);
        Place(grid, ChartCard(GlyphDiskIo, "Tertiary", "Disque", _cDisk, _sDisk, ("Lecture", _vRead), ("Écriture", _vWrite)), 2, 2);
        return grid;
    }

    private void OnSample(PerfSample s)
    {
        // les graphiques gardent l'historique meme ferme (dessin seulement quand ils sont visibles)
        _cCpu.Push(s.Cpu);
        _cRam.Push(s.Memory);
        _cNet.Push(s.DownKbps, s.UpKbps);
        _cDisk.Push((s.DiskReadBps ?? 0) / 1024, (s.DiskWriteBps ?? 0) / 1024);
        if (s.Gpu is double gpu)
            _cGpu.Push(gpu, s.GpuMemUsedGb is double u && s.GpuMemTotalGb is double t && t > 0 ? u / t : 0);
        if (IsOpen) ShowSample(s);
    }

    private void ShowSample(PerfSample s)
    {
        // premier onglet
        _cpu.Value = s.Cpu; _cpuText.Text = $"{s.Cpu:P0}";
        _ram.Value = s.Memory; _ramText.Text = $"{s.MemUsedGb:0.0} / {s.MemTotalGb:0} Go";
        _disk.Value = s.DiskUsed; _diskText.Text = $"{s.DiskFreeGb:0} Go libres";
        _netText.Text = $"↓ {Speed(s.DownKbps)}    ↑ {Speed(s.UpKbps)}";
        if (_tab != 2) return;

        string Pct(double v) => $"{v * 100:0} %";
        _gCpu.Value = s.Cpu; _gCpuT.Text = Pct(s.Cpu);
        _gCpuB.Text = string.Join(" · ", new[]
        {
            s.CpuGhz is double ghz && ghz > 0.1 ? $"{ghz.ToString("0.00", Fr)} GHz" : null,
            $"{Environment.ProcessorCount} threads",
        }.Where(x => x != null));
        _gCpuB.ToolTip = s.Processes > 0 ? $"{s.Processes} processus" : null;
        _gRam.Value = s.Memory; _gRamT.Text = Pct(s.Memory);
        _gRamA.Text = $"{s.MemUsedGb.ToString("0.0", Fr)} / {s.MemTotalGb:0} Go utilisés";
        _gRamB.Text = $"{(s.MemTotalGb - s.MemUsedGb).ToString("0.0", Fr)} Go disponibles";
        double diskTotal = s.DiskUsed < 1 ? s.DiskFreeGb / (1 - s.DiskUsed) : 0;
        _gDisk.Value = s.DiskUsed; _gDiskT.Text = Pct(s.DiskUsed);
        _gDiskA.Text = diskTotal > 0 ? $"{Size(s.DiskFreeGb)} libres / {Size(diskTotal)}" : $"{Size(s.DiskFreeGb)} libres";
        _gDiskB.Text = s.DiskActive is double act ? $"Activité {act * 100:0} % · {SystemDrive}" : SystemDrive;
        if (s.Gpu is double gpu)
        {
            _gGpu.Value = gpu; _gGpuT.Text = Pct(gpu);
            _gGpuB.Text = s.GpuMemUsedGb is double used
                ? s.GpuMemTotalGb is double tot ? $"VRAM {used.ToString("0.0", Fr)} / {tot:0} Go" : $"VRAM {used.ToString("0.0", Fr)} Go"
                : "VRAM indisponible";
            _vGpu.Text = Pct(gpu);
            _vGpuMem.Text = s.GpuMemUsedGb is double u ? $"{u.ToString("0.0", Fr)} Go" : "–";
        }
        else if (_cGpu.Count == 0) { _gGpuT.Text = "…"; _gGpuB.Text = "Mesure en cours…"; }

        _vCpu.Text = Pct(s.Cpu);
        _vRam.Text = $"{s.MemUsedGb.ToString("0.0", Fr)} Go";
        _vDown.Text = Speed(s.DownKbps); _vUp.Text = Speed(s.UpKbps);
        _vRead.Text = Speed((s.DiskReadBps ?? 0) / 1024); _vWrite.Text = Speed((s.DiskWriteBps ?? 0) / 1024);

        string Window(LiveChart c) => c.Count >= 60 ? "60 s" : $"{Math.Max(1, c.Count)} s";
        var (cpuAvg, cpuPeak) = _cCpu.Stats();
        _sCpu.Text = $"Moyenne {Pct(cpuAvg)} · pic {Pct(cpuPeak)} sur {Window(_cCpu)}";
        var (gpuAvg, gpuPeak) = _cGpu.Stats();
        _sGpu.Text = _cGpu.Count > 0 ? $"Moyenne {Pct(gpuAvg)} · pic {Pct(gpuPeak)} sur {Window(_cGpu)}" : "Compteurs de la carte graphique…";
        var (ramAvg, ramPeak) = _cRam.Stats();
        _sRam.Text = $"Moyenne {Pct(ramAvg)} · pic {Pct(ramPeak)} sur {Window(_cRam)}";
        var (_, downPeak) = _cNet.Stats(0); var (_, upPeak) = _cNet.Stats(1);
        _sNet.Text = $"Pic sur {Window(_cNet)} : ↓ {Speed(downPeak)} · ↑ {Speed(upPeak)}";
        var (_, readPeak) = _cDisk.Stats(0); var (_, writePeak) = _cDisk.Stats(1);
        _sDisk.Text = $"Pic : lecture {Speed(readPeak)} · écriture {Speed(writePeak)}";
    }

    private static readonly string SystemDrive = (System.IO.Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\").TrimEnd('\\');
    private static string Size(double gb) => gb >= 1000 ? $"{(gb / 1024).ToString("0.#", Fr)} To" : $"{gb:0} Go";

    // ------------------------------------------------------------------ Meteo

    private FrameworkElement BuildWeather()
    {
        var grid = _wContent;
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(350) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // conditions actuelles
        var top = new StackPanel { Orientation = Orientation.Horizontal };
        _wBigIcon.VerticalAlignment = VerticalAlignment.Center;
        _wBigTemp.TextTrimming = TextTrimming.None;
        _wBigTemp.VerticalAlignment = VerticalAlignment.Center;
        _wBigTemp.Margin = new Thickness(10, 0, 0, 0);
        top.Children.Add(_wBigIcon); top.Children.Add(_wBigTemp);
        var cur = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        cur.Children.Add(top);
        _wBigDesc.Margin = new Thickness(2, 4, 0, 0);
        _wFeels.Margin = new Thickness(2, 6, 0, 0);
        _wMinMax.Margin = new Thickness(2, 2, 0, 0);
        foreach (var t in new[] { _wBigDesc, _wFeels, _wMinMax }) { DockPanel.SetDock(t, Dock.Top); cur.Children.Add(t); }
        var place = new DockPanel { VerticalAlignment = VerticalAlignment.Bottom };
        var pin = Kit.Icon(WeatherText.Location, 16, "Primary"); pin.VerticalAlignment = VerticalAlignment.Center;
        var refresh = Kit.Ghost(Kit.Icon(Icons.Refresh, 18, "OnSurfaceVariant"), () => _ = UpdateWeatherAsync(force: true), "Actualiser la météo", 4);
        var names = new StackPanel { Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(_wPlace); names.Children.Add(_wUpdated);
        DockPanel.SetDock(pin, Dock.Left); DockPanel.SetDock(refresh, Dock.Right);
        place.Children.Add(pin); place.Children.Add(refresh); place.Children.Add(names);
        cur.Children.Add(place);
        Place(grid, Kit.Card(cur, padding: 16), 0, 0);

        // details
        var tiles = new UniformGrid { Columns = 2, Rows = 3 };
        foreach (var (glyph, label) in new[] { (WeatherText.Navigation, "Vent"), (WeatherText.Drop, "Humidité"), (WeatherText.Pressure, "Pression"),
                     (WeatherText.Uv, "Indice UV"), (WeatherText.Visibility, "Visibilité"), (WeatherText.Twilight, "Soleil") })
            tiles.Children.Add(Tile(glyph, label));
        _wTiles[0].Icon.RenderTransformOrigin = new Point(0.5, 0.5);
        _wTiles[0].Icon.RenderTransform = _windArrow;
        Place(grid, tiles, 1, 0);

        // heure par heure
        _hourlyScroll.Content = _hourly;
        SmoothScroll.Horizontal(_hourlyScroll);
        var hHead = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var hIc = Kit.Icon(GlyphHour, 18, "Primary"); hIc.VerticalAlignment = VerticalAlignment.Center;
        var hT = Kit.Text("Prochaines 24 heures", 14, "OnSurface", FontWeights.Medium); hT.Margin = new Thickness(8, 0, 0, 0); hT.VerticalAlignment = VerticalAlignment.Center;
        var arrows = new StackPanel { Orientation = Orientation.Horizontal };
        arrows.Children.Add(Kit.Ghost(Kit.Icon(Icons.Left, 20, "OnSurfaceVariant"), () => SmoothScroll.By(_hourlyScroll, -_hourlyScroll.ViewportWidth * 0.8), "Plus tôt", 2));
        arrows.Children.Add(Kit.Ghost(Kit.Icon(Icons.Right, 20, "OnSurfaceVariant"), () => SmoothScroll.By(_hourlyScroll, _hourlyScroll.ViewportWidth * 0.8), "Plus tard", 2));
        DockPanel.SetDock(hIc, Dock.Left); DockPanel.SetDock(arrows, Dock.Right);
        hHead.Children.Add(hIc); hHead.Children.Add(arrows); hHead.Children.Add(hT);
        var hourly = new DockPanel();
        DockPanel.SetDock(hHead, Dock.Top);
        hourly.Children.Add(hHead);
        hourly.Children.Add(_hourlyScroll);
        var hourlyCard = Kit.Card(hourly, padding: 14);
        hourlyCard.Padding = new Thickness(14, 10, 14, 10);
        Place(grid, hourlyCard, 0, 1);
        Grid.SetColumnSpan(hourlyCard, 2);

        // 7 jours
        var dHead = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        var dIc = Kit.Icon(GlyphWeek, 18, "Primary"); dIc.VerticalAlignment = VerticalAlignment.Center;
        var dT = Kit.Text("Prévisions sur 7 jours", 14, "OnSurface", FontWeights.Medium); dT.Margin = new Thickness(8, 0, 0, 0); dT.VerticalAlignment = VerticalAlignment.Center;
        dHead.Children.Add(dIc); dHead.Children.Add(dT);
        var daily = new DockPanel();
        DockPanel.SetDock(dHead, Dock.Top);
        daily.Children.Add(dHead);
        daily.Children.Add(_daily);
        var dailyCard = Kit.Card(daily, padding: 14);
        Place(grid, dailyCard, 2, 0);
        Grid.SetRowSpan(dailyCard, 2);

        // message (pas de ville, chargement, erreur)
        var msg = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var t in new FrameworkElement[] { _wMsgIcon, _wMsgTitle, _wMsgText }) { t.HorizontalAlignment = HorizontalAlignment.Center; msg.Children.Add(t); }
        _wMsgTitle.Margin = new Thickness(0, 8, 0, 4);
        _wMsgText.TextAlignment = TextAlignment.Center; _wMsgText.TextWrapping = TextWrapping.Wrap; _wMsgText.MaxWidth = 420;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(Buttons.Filled(Icons.Refresh, "Réessayer", () => _ = UpdateWeatherAsync(force: true)));
        buttons.Children.Add(Buttons.Filled(Icons.Settings, "Paramètres", () => { Close(animated: false); _host.Command("settings.open"); }, primary: false));
        msg.Children.Add(buttons);
        _wMessage.Child = Kit.Card(msg, padding: 28);

        var page = new Grid();
        page.Children.Add(_wContent);
        page.Children.Add(_wMessage);
        return page;
    }

    private Border Tile(string glyph, string label)
    {
        var round = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(19), VerticalAlignment = VerticalAlignment.Center };
        round.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh");
        var ic = Kit.Icon(glyph, 20, "Primary");
        ic.HorizontalAlignment = HorizontalAlignment.Center; ic.VerticalAlignment = VerticalAlignment.Center;
        round.Child = ic;
        var value = Kit.Text("–", 17, "OnSurface", FontWeights.Medium);
        var sub = Kit.Text("", 11.5, "Outline");
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        text.Children.Add(Kit.Text(label, 11.5, "OnSurfaceVariant"));
        text.Children.Add(value);
        text.Children.Add(sub);
        var dock = new DockPanel();
        DockPanel.SetDock(round, Dock.Left);
        dock.Children.Add(round); dock.Children.Add(text);
        _wTiles.Add((ic, value, sub));
        return Kit.Card(dock, padding: 12);
    }

    private void ShowWeatherMessage(string glyph, string title, string text)
    {
        _wMsgIcon.Text = glyph; _wMsgTitle.Text = title; _wMsgText.Text = text;
        _wMessage.Visibility = Visibility.Visible;
        _wContent.Visibility = Visibility.Hidden;
    }

    private static string Cap(string s) => s.Length > 0 ? char.ToUpper(s[0], Fr) + s[1..] : s;
    private static string Deg(double? v) => v is double d ? $"{Math.Round(d):0}°" : "–";

    /// <summary>Remplit la page Meteo et la carte du premier onglet avec les dernieres donnees.</summary>
    private void UpdateWeatherUi()
    {
        var w = _host.Weather;
        string city = App.Config.Dashboard.WeatherLocation;
        if (string.IsNullOrWhiteSpace(city))
        {
            _wIcon.Text = Icons.Sunny; _wTemp.Text = "Météo"; _wDesc.Text = "Ajoute ta ville dans\nles paramètres (Météo)";
            ShowWeatherMessage(WeatherText.Location, "Aucune ville choisie", "Indique ta ville (ou « auto ») dans les paramètres, section Météo, pour voir les prévisions ici.");
            return;
        }
        if (w.Temperature is not double t)
        {
            if (_weatherBusy) { _wTemp.Text = "…"; _wDesc.Text = city; ShowWeatherMessage(Icons.Cloud, "Chargement de la météo…", city.Equals("auto", StringComparison.OrdinalIgnoreCase) ? "Recherche de ta position…" : city); }
            else { _wTemp.Text = "—"; _wDesc.Text = "Météo indisponible"; ShowWeatherMessage(Icons.Cloud, "Météo indisponible", "Impossible de joindre Open-Meteo. Vérifie ta connexion ou le nom de la ville."); }
            return;
        }
        _wMessage.Visibility = Visibility.Collapsed;
        _wContent.Visibility = Visibility.Visible;

        var (icon, text) = WeatherService.Describe(w.Code, w.IsDay);
        // premier onglet
        _wIcon.Text = icon;
        _wTemp.Text = $"{t:0}°";
        _wDesc.Text = $"{text} · {w.Place}\n{Deg(w.Min)} / {Deg(w.Max)} · {w.Humidity} %";

        // conditions actuelles
        _wBigIcon.Text = icon;
        _wBigTemp.Text = $"{Math.Round(t):0}°";
        _wBigDesc.Text = text;
        _wFeels.Text = w.Feels is double f ? $"Ressenti {Math.Round(f):0}°" + (w.CloudCover is int cc ? $" · nuages {cc} %" : "") : "";
        _wMinMax.Text = $"Min. {Deg(w.Min)} · max. {Deg(w.Max)}" + (w.Daily.Count > 0 && w.Daily[0].RainChance > 0 ? $" · pluie {w.Daily[0].RainChance} %" : "");
        _wPlace.Text = w.Place;
        _wUpdated.Text = w.UpdatedAt is DateTime up ? $"Mis à jour à {up.ToString("HH:mm", Fr)} · Open-Meteo" : "Open-Meteo";

        // details
        void SetTile(int i, string value, string sub) { _wTiles[i].Value.Text = value; _wTiles[i].Sub.Text = sub; }
        if (w.WindKmh is double wind)
        {
            string dir = w.WindDirection is double wd ? WeatherText.Direction(wd) : "";
            SetTile(0, $"{Math.Round(wind):0} km/h {(w.WindDirection is double wd2 ? WeatherText.Direction(wd2, true) : "")}".TrimEnd(),
                w.GustKmh is double g ? $"Rafales {Math.Round(g):0} km/h" : WeatherText.WindLevel(wind));
            _wTiles[0].Value.ToolTip = dir.Length > 0 ? $"{WeatherText.WindLevel(wind)} venant du {dir.ToLower(Fr)}".Replace("du est", "de l'est").Replace("du ouest", "de l'ouest") : null;
            // la fleche indique ou va le vent
            _windArrow.Angle = (w.WindDirection ?? 0) + 180;
        }
        else SetTile(0, "–", "");
        SetTile(1, $"{w.Humidity} %", w.DewPoint is double dp ? $"Point de rosée {Math.Round(dp):0}°" : "");
        SetTile(2, w.PressureHpa is double p ? $"{Math.Round(p):0} hPa" : "–", "Au niveau de la mer");
        double? uvNow = w.Uv;
        double uvMax = w.Daily.Count > 0 ? w.Daily[0].UvMax : 0;
        SetTile(3, uvNow is double uv ? $"{Math.Round(uv):0} · {WeatherText.UvLevel(uv)}" : "–", $"Max. du jour : {Math.Round(uvMax):0}");
        SetTile(4, w.VisibilityKm is double vis ? (vis >= 10 ? $"{vis:0} km" : $"{vis.ToString("0.0", Fr)} km") : "–", w.VisibilityKm is double v2 ? WeatherText.VisibilityLevel(v2) : "");
        if (w.Sunrise is DateTime rise && w.Sunset is DateTime set)
        {
            var now = w.LocalNow;
            var len = set - rise;
            string sub = now < rise ? $"Lever dans {Dur(rise - now)}" : now < set ? $"Coucher dans {Dur(set - now)}" : $"Durée du jour {Dur(len)}";
            SetTile(5, $"{rise.ToString("HH:mm", Fr)} – {set.ToString("HH:mm", Fr)}", sub);
            _wTiles[5].Icon.Text = now >= rise && now < set ? Icons.Sunny : WeatherText.Twilight;
        }
        else SetTile(5, "–", "");

        // heure par heure
        _hourly.Hours = w.Hourly.Take(25).ToList();

        // 7 jours
        _daily.Children.Clear();
        var days = w.Daily.Take(7).ToList();
        if (days.Count > 0)
        {
            double lo = days.Min(d => d.Min), hi = days.Max(d => d.Max);
            var today = w.LocalNow.Date;
            foreach (var d in days)
                _daily.Children.Add(DayRow(d, lo, hi, d.Date == today ? t : null, today));
        }
    }

    private static string Dur(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00}" : $"{Math.Max(1, t.Minutes)} min";

    private static FrameworkElement DayRow(DayForecast d, double lo, double hi, double? current, DateTime today)
    {
        var g = new Grid { VerticalAlignment = VerticalAlignment.Center };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });

        bool isToday = d.Date == today;
        string name = isToday ? "Aujourd'hui" : d.Date == today.AddDays(1) ? "Demain" : Cap(d.Date.ToString("dddd", Fr));
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(Kit.Text(name, 13.5, isToday ? "Primary" : "OnSurface", FontWeights.Medium));
        names.Children.Add(Kit.Text(d.Date.ToString("d MMM", Fr), 11, "Outline"));
        g.Children.Add(names);

        var icons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var ic = Kit.Icon(WeatherText.Icon(d.Code), 24, isToday ? "Primary" : "OnSurface");
        ic.ToolTip = WeatherText.Text(d.Code);
        icons.Children.Add(ic);
        if (d.RainChance >= 10)
        {
            var r = Kit.Text($"{d.RainChance} %", 11, "Secondary", FontWeights.Medium);
            r.VerticalAlignment = VerticalAlignment.Center; r.Margin = new Thickness(4, 0, 0, 0); r.TextTrimming = TextTrimming.None;
            icons.Children.Add(r);
        }
        Grid.SetColumn(icons, 1);
        g.Children.Add(icons);

        var min = Kit.Text($"{Math.Round(d.Min):0}°", 13, "OnSurfaceVariant"); min.HorizontalAlignment = HorizontalAlignment.Right; min.VerticalAlignment = VerticalAlignment.Center;
        var max = Kit.Text($"{Math.Round(d.Max):0}°", 13, "OnSurface", FontWeights.Medium); max.HorizontalAlignment = HorizontalAlignment.Right; max.VerticalAlignment = VerticalAlignment.Center;
        var bar = new RangeBar { Low = lo, High = hi, Min = d.Min, Max = d.Max, Current = current, Margin = new Thickness(10, 0, 4, 0), Height = 8 };
        bar.ToolTip = $"{WeatherText.Text(d.Code)} · min. {Math.Round(d.Min):0}° · max. {Math.Round(d.Max):0}°" + (d.RainMm > 0.05 ? $" · {d.RainMm.ToString("0.#", Fr)} mm" : "");
        Grid.SetColumn(min, 2); Grid.SetColumn(bar, 3); Grid.SetColumn(max, 4);
        g.Children.Add(min); g.Children.Add(bar); g.Children.Add(max);
        return g;
    }

    // ------------------------------------------------------------------ Tableau de bord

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

        // météo (clic = onglet Meteo)
        var weather = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        weather.Children.Add(_wIcon);
        var wt = new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        wt.Children.Add(_wTemp);
        wt.Children.Add(_wDesc);
        weather.Children.Add(wt);
        var weatherCard = Kit.Card(weather);
        weatherCard.Cursor = System.Windows.Input.Cursors.Hand;
        weatherCard.ToolTip = "Prévisions détaillées";
        weatherCard.MouseLeftButtonUp += (_, _) => ShowTab(3);
        Place(grid, weatherCard, 2, 0);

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

        // musique : note de musique tant qu'il n'y a pas de pochette, icone de l'appli en badge
        _coverNote.HorizontalAlignment = HorizontalAlignment.Center; _coverNote.VerticalAlignment = VerticalAlignment.Center;
        var coverContent = new Grid();
        coverContent.Children.Add(_coverNote);
        coverContent.Children.Add(_cover);
        var coverBox = new Border { Width = 96, Height = 96, CornerRadius = new CornerRadius(16), ClipToBounds = true, Child = coverContent };
        coverBox.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh");
        coverBox.Clip = new RectangleGeometry(new Rect(0, 0, 96, 96), 16, 16);
        _coverApp.HorizontalAlignment = HorizontalAlignment.Center; _coverApp.VerticalAlignment = VerticalAlignment.Center;
        _coverAppBadge.Child = _coverApp;
        _coverAppBadge.SetResourceReference(Border.BackgroundProperty, "SurfaceContainer");
        _coverAppBadge.Visibility = Visibility.Collapsed;
        coverContent.Children.Add(_coverAppBadge);
        var mText = new StackPanel { Margin = new Thickness(14, 4, 0, 0) };
        mText.Children.Add(_mTitle);
        mText.Children.Add(_mArtist);
        var top = new DockPanel();
        DockPanel.SetDock(coverBox, Dock.Left);
        top.Children.Add(coverBox);
        top.Children.Add(mText);
        var playBg = new Border { Width = 52, Height = 52, CornerRadius = new CornerRadius(26), Child = _playIcon };
        _playIcon.HorizontalAlignment = HorizontalAlignment.Center; _playIcon.VerticalAlignment = VerticalAlignment.Center;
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

        // performances (clic = onglet Performances)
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
        var perfCard = Kit.Card(perf);
        perfCard.Cursor = System.Windows.Input.Cursors.Hand;
        perfCard.ToolTip = "Graphiques détaillés";
        perfCard.MouseLeftButtonUp += (_, _) => ShowTab(2);
        Place(grid, perfCard, 2, 1);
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
        // la carte graphique n'est mesuree que tableau de bord ouvert : on repart d'un graphe vide
        _cGpu.Clear();
        _perf.Detailed = true;
        Tick();
        if (_perf.Last is { } s) ShowSample(s);
        _ = UpdateWeatherAsync();
    }

    protected override void OnOpened() { _timer.Start(); UpdateMedia(); }
    protected override void OnClosing() { _timer.Stop(); _perf.Detailed = false; _viz.Stop(); _radial.Stop(); _spin.BeginAnimation(RotateTransform.AngleProperty, null); }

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
        if (now.Second % 2 == 0) RefreshAppVolume();
        _time.Text = now.ToString(App.Config.Bar.Clock24h ? "HH:mm" : "hh:mm tt", Fr);
        var d = now.ToString("dddd d MMMM yyyy", Fr);
        _date.Text = char.ToUpper(d[0]) + d[1..];
        var up = SystemStats.Uptime;
        _uptime.Text = up.TotalHours >= 24 ? $"Allumé depuis {(int)up.TotalDays} j {up.Hours} h" : $"Allumé depuis {(int)up.TotalHours} h {up.Minutes:00}";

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
    }

    private static string Speed(double kbps) => kbps switch
    {
        >= 1024 * 1024 => $"{(kbps / 1048576).ToString("0.0", Fr)} Go/s",
        >= 1024 => $"{(kbps / 1024).ToString(kbps >= 10240 ? "0" : "0.0", Fr)} Mo/s",
        _ => $"{kbps:0} Ko/s",
    };

    /// <summary>Relit le volume de l'appli qui joue (hors du fil d'interface) et met le curseur a jour.</summary>
    private void RefreshAppVolume()
    {
        if (_appVolRow == null || _appVolDragging) return;
        var m = _host.Media;
        if (!m.HasMedia || m.Source.Length == 0) { _appVolRow.Visibility = Visibility.Collapsed; return; }
        var src = m.Source;
        Task.Run(() => AppVolume.Get(src)).ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            if (_appVolDragging || _appVolRow == null) return;
            // l'appli n'a pas encore joue de son depuis son lancement : pas de session audio, on regle le volume general
            _appVolMaster = t.Result == null;
            float vol = t.Result?.Volume ?? _host.Audio?.Volume ?? 0;
            bool muted = t.Result?.Muted ?? _host.Audio?.Muted ?? false;
            _appVolRow.Visibility = Visibility.Visible;
            _appVolRow.ToolTip = _appVolMaster ? "Volume général (le volume de l'appli sera réglable dès qu'elle jouera du son)"
                                               : $"Volume de {(m.SourceName.Length > 0 ? m.SourceName : "l'appli")} (ne change pas le volume général)";
            _appVolBusy = true;
            _appVol.Value = vol;
            _appVolBusy = false;
            _appVolText.Text = muted ? "muet" : $"{Math.Round(vol * 100)} %";
            _appVolIcon.Text = muted || vol <= 0.001 ? Icons.VolumeOff : vol < 0.5 ? Icons.VolumeDown : Icons.VolumeUp;
        }));
    }

    private void UpdateMedia()
    {
        RefreshAppVolume();
        var m = _host.Media;
        _mTitle.Text = m.HasMedia ? m.Title : "Rien en lecture";
        _mArtist.Text = m.HasMedia ? m.Artist : "Lance de la musique (Spotify, YouTube...)";
        _cover.Source = m.Cover;
        _bigCover.Source = m.Cover;
        bool hasCover = m.Cover != null;
        _coverNote.Visibility = _bigNote.Visibility = hasCover ? Visibility.Collapsed : Visibility.Visible;
        _coverNote.Text = _bigNote.Text = m.HasMedia ? Icons.Music : GlyphAlbum;
        _coverNote.SetResourceReference(TextBlock.ForegroundProperty, m.HasMedia ? "Primary" : "OnSurfaceVariant");
        _bigNote.SetResourceReference(TextBlock.ForegroundProperty, m.HasMedia ? "Primary" : "OnSurfaceVariant");
        var appIcon = m.HasMedia ? m.SourceIcon : null;
        _coverApp.Source = _bigApp.Source = appIcon;
        _coverAppBadge.Visibility = _bigAppBadge.Visibility = appIcon != null ? Visibility.Visible : Visibility.Collapsed;
        _bigAppBadge.ToolTip = _coverAppBadge.ToolTip = m.SourceName.Length > 0 ? m.SourceName : null;

        _playIcon.Text = m.Playing ? Icons.Pause : Icons.Play;
        _bPlay.Text = m.Playing ? Icons.Pause : Icons.Play;
        _bTitle.Text = m.HasMedia ? m.Title : "Rien en lecture";
        _bArtist.Text = m.HasMedia ? m.Artist : "Lance quelque chose pour le voir ici !";
        _bAlbum.Text = m.HasMedia ? m.Album : "";
        _bSource.Text = m.HasMedia ? m.SourceName.ToUpper(Fr) : "";
        // la pochette tourne doucement pendant la lecture, comme un disque
        if (IsOpen && _tab == 1 && m.Playing)
        {
            _radial.Start();
            if (_spin.HasAnimatedProperties == false)
                _spin.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(_spin.Angle, _spin.Angle + 360, TimeSpan.FromSeconds(24)) { RepeatBehavior = RepeatBehavior.Forever });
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

    private async Task UpdateWeatherAsync(bool force = false)
    {
        string city = App.Config.Dashboard.WeatherLocation;
        if (string.IsNullOrWhiteSpace(city)) { UpdateWeatherUi(); return; }
        _weatherBusy = true;
        if (_host.Weather.Temperature == null) UpdateWeatherUi();
        try { await _host.Weather.RefreshAsync(city, force); }
        finally { _weatherBusy = false; }
        UpdateWeatherUi();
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
