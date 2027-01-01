using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using WenexaShell.Core;
using WenexaShell.Services;
using WenexaShell.Wm;

namespace WenexaShell.Ui;

/// <summary>
/// Barre d'informations du haut, dessinee dans le cadre : musique, date et meteo, performances, acces aux reglages rapides.
/// </summary>
public sealed class TopBarWindow : ShellWindow
{
    // petite pochette ronde a la place de la note quand il y en a une
    private readonly Image _miniCover = new() { Width = 20, Height = 20, Stretch = System.Windows.Media.Stretch.UniformToFill, Margin = new Thickness(0, 0, 4, 0),
        Clip = new System.Windows.Media.EllipseGeometry(new Point(10, 10), 10, 10), Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
    private TextBlock? _musicIcon;
    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
    private readonly ShellHost _host;
    private MonitorState _mon;
    private readonly SystemStats _stats = new();

    private readonly TextBlock _media = Kit.Text("", 13, "OnSurface", FontWeights.Medium);
    private readonly TextBlock _play = Kit.Icon(Icons.Play, 18, "Primary");
    private readonly StackPanel _mediaBox = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly Visualizer _viz = new(5) { Width = 22, Height = 16, Margin = new Thickness(8, 0, 0, 0) };
    private readonly TextBlock _date = Kit.Text("", 13, "OnSurface", FontWeights.Medium);
    private readonly TextBlock _wIcon = Kit.Icon(Icons.Cloud, 17, "Tertiary");
    private readonly TextBlock _wTemp = Kit.Text("", 13, "OnSurface");
    private readonly TextBlock _cpu = Kit.Text("", 12, "OnSurfaceVariant"), _ram = Kit.Text("", 12, "OnSurfaceVariant"), _net = Kit.Text("", 12, "OnSurfaceVariant");
    private readonly StackPanel _statsBox = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _weatherBox = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
    private int _tick;

    public TopBarWindow(ShellHost host, MonitorState mon)
    {
        _host = host;
        _mon = mon;
        Title = "WenexaShell barre du haut";
        // presque transparent : le cadre dessine le fond, mais la souris est captee partout
        Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        Content = Build();
        _host.Media.Changed += OnMedia;
        KeepAwake.Changed += Tick;
        Closed += (_, _) => { _host.Media.Changed -= OnMedia; KeepAwake.Changed -= Tick; _viz.Stop(); };
    }

    private void OnMedia() => Dispatcher.BeginInvoke(UpdateMedia);

    private static StackPanel Row(params UIElement[] items)
    {
        var s = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var i in items) { if (i is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Center; s.Children.Add(i); }
        return s;
    }

    private UIElement Build()
    {
        var cfg = App.Config.TopBar;

        // gauche : musique
        _media.MaxWidth = 380;
        var prev = Kit.Ghost(Kit.Icon(Icons.Prev, 18, "OnSurfaceVariant"), () => _host.Media.Previous(), "Morceau précédent", 3);
        var play = Kit.Ghost(_play, () => _host.Media.PlayPause(), "Lecture / pause", 3);
        var next = Kit.Ghost(Kit.Icon(Icons.Next, 18, "OnSurfaceVariant"), () => _host.Media.Next(), "Morceau suivant", 3);
        var music = Kit.Icon(Icons.Music, 17, "Primary");
        music.Margin = new Thickness(4, 0, 8, 0);
        var title = new Border { Child = _media, Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = "Ouvrir le lecteur (bureau musique)" };
        title.MouseLeftButtonUp += (_, _) => _host.Command("special.toggle music");
        _mediaBox.Children.Add(music);
        _musicIcon = music;
        _mediaBox.Children.Insert(_mediaBox.Children.IndexOf(music) + 1, _miniCover);
        _mediaBox.Children.Add(title);
        _mediaBox.Children.Add(_viz);
        // molette sur la musique : volume de l'appli qui joue (pas le volume general)
        _mediaBox.Background = System.Windows.Media.Brushes.Transparent;
        _mediaBox.ToolTip = "Molette : volume de l'appli qui joue";
        _mediaBox.MouseWheel += (_, e) =>
        {
            var src = _host.Media.Source; if (src.Length == 0) return;
            float step = e.Delta > 0 ? 0.05f : -0.05f;
            Task.Run(() => { if (AppVolume.Get(src) is { } v) AppVolume.Set(src, v.Volume + step); else Application.Current.Dispatcher.BeginInvoke(() => _host.Audio?.Change(step)); });
            e.Handled = true;
        };
        _mediaBox.Children.Add(new Border { Width = 8 });
        _mediaBox.Children.Add(prev);
        _mediaBox.Children.Add(play);
        _mediaBox.Children.Add(next);
        _mediaBox.Visibility = cfg.ShowMedia ? Visibility.Visible : Visibility.Collapsed;

        // centre : date et meteo, clic = tableau de bord
        _weatherBox.Children.Add(_wIcon);
        _wTemp.Margin = new Thickness(5, 0, 0, 0);
        _weatherBox.Children.Add(_wTemp);
        _weatherBox.Visibility = Visibility.Collapsed;
        var center = new Border
        {
            Child = Row(_date, _weatherBox), Background = Brushes.Transparent, Cursor = Cursors.Hand,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Tableau de bord (Win+N)",
        };
        center.MouseLeftButtonUp += (_, _) => _host.Command("dashboard.toggle");

        // droite : performances + reglages rapides
        void Stat(string glyph, TextBlock t, string tip)
        {
            var ic = Kit.Icon(glyph, 15, "Primary");
            ic.Margin = new Thickness(12, 0, 4, 0);
            var r = Row(ic, t);
            r.ToolTip = tip;
            _statsBox.Children.Add(r);
        }
        Stat(Icons.Cpu, _cpu, "Processeur");
        Stat(Icons.Memory, _ram, "Mémoire");
        Stat(Icons.South, _net, "Réseau (réception)");
        _statsBox.Visibility = cfg.ShowStats ? Visibility.Visible : Visibility.Collapsed;
        var panel = Kit.Ghost(Kit.Icon(Icons.Tune, 18, "Primary"), () => _host.Command("controlcenter.toggle"), "Réglages rapides (souris sur le bord droit)", 4);
        panel.Margin = new Thickness(10, 0, 0, 0);
        var right = Row(_statsBox, panel);
        right.HorizontalAlignment = HorizontalAlignment.Right;

        var grid = new Grid { Margin = new Thickness(14, 0, 10, 0) };
        _mediaBox.HorizontalAlignment = HorizontalAlignment.Left;
        grid.Children.Add(_mediaBox);
        grid.Children.Add(center);
        grid.Children.Add(right);
        grid.MouseWheel += (_, e) => _host.Command(e.Delta > 0 ? "volume up" : "volume down");
        return grid;
    }

    public void Layout(MonitorState mon)
    {
        _mon = mon;
        if (ShellLayout.TopBar(App.Config, mon.Bounds, mon.Scale) is not { } r) { Hide(); return; }
        RegisterAppBar(r);
        PlacePx(r);
        Tick();
        UpdateMedia();
    }

    public void Tick()
    {
        var now = DateTime.Now;
        string d = now.ToString("dddd d MMMM", Fr);
        _date.Text = char.ToUpper(d[0], Fr) + d[1..] + "   " + now.ToString(App.Config.Bar.Clock24h ? "HH:mm" : "hh:mm tt", Fr);
        if (!IsVisible) return;

        if (App.Config.TopBar.ShowStats)
        {
            _stats.Refresh();
            _cpu.Text = $"{_stats.Cpu * 100:0} %";
            _ram.Text = $"{_stats.Memory * 100:0} %";
            _net.Text = _stats.DownKbps >= 1024 ? $"{_stats.DownKbps / 1024:0.0} Mo/s" : $"{_stats.DownKbps:0} ko/s";
        }

        if (App.Config.TopBar.ShowWeather && _tick++ % 60 == 0) _ = RefreshWeather();
        var m = _host.Media;
        if (m.Playing && App.Config.Bar.ShowVisualizer) _viz.Start(); else _viz.Stop();
    }

    private async Task RefreshWeather()
    {
        var w = _host.Weather;
        bool ok = await w.RefreshAsync(App.Config.Dashboard.WeatherLocation);
        if (!ok || w.Temperature is not { } t) { _weatherBox.Visibility = Visibility.Collapsed; return; }
        var (icon, text) = WeatherService.Describe(w.Code);
        _wIcon.Text = icon;
        _wTemp.Text = $"{Math.Round(t)}°";
        _weatherBox.ToolTip = $"{text} à {w.Place}";
        _weatherBox.Visibility = Visibility.Visible;
    }

    private void UpdateMedia()
    {
        var m = _host.Media;
        bool has = m.HasMedia;
        _media.Text = has ? (m.Artist.Length > 0 ? $"{m.Title}  ·  {m.Artist}" : m.Title) : "Rien en lecture";
        _media.SetResourceReference(TextBlock.ForegroundProperty, has ? "OnSurface" : "OnSurfaceVariant");
        _play.Text = m.Playing ? Icons.Pause : Icons.Play;
        _viz.Visibility = m.Playing && App.Config.Bar.ShowVisualizer ? Visibility.Visible : Visibility.Collapsed;
        bool cov = has && m.Cover != null;
        _miniCover.Source = m.Cover;
        _miniCover.Visibility = cov ? Visibility.Visible : Visibility.Collapsed;
        if (_musicIcon != null) _musicIcon.Visibility = cov ? Visibility.Collapsed : Visibility.Visible;
        if (m.Playing && App.Config.Bar.ShowVisualizer && IsVisible) _viz.Start(); else _viz.Stop();
    }

    // --- reservation de la place (les fenetres agrandies s'arretent dessous)
    private static readonly uint AppBarMsg = Native.RegisterWindowMessage("WenexaShellTopBar");
    private bool _appBar;
    private Native.RECT _rect;

    private void RegisterAppBar(Native.RECT r)
    {
        _rect = r;
        var d = new Native.APPBARDATA { cbSize = Marshal.SizeOf<Native.APPBARDATA>(), hWnd = Handle, uCallbackMessage = AppBarMsg };
        if (!_appBar)
        {
            HwndSource.FromHwnd(Handle)?.AddHook(WndProc);
            Native.SHAppBarMessage(Native.ABM_NEW, ref d);
            _appBar = true;
        }
        d.uEdge = 1; // haut
        d.rc = r;
        Native.SHAppBarMessage(Native.ABM_SETPOS, ref d);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == (int)AppBarMsg && (uint)w == Native.ABN_POSCHANGED && _appBar) RegisterAppBar(_rect);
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
}

/// <summary>
/// Reglages rapides qui sortent du bord droit (comme le panneau de Caelestia) :
/// volume, micro, sortie audio, interrupteurs, musique, performances.
/// </summary>
public sealed class ControlCenterWindow : PanelWindow
{
    private readonly ShellHost _host;
    private readonly SystemStats _stats = new();
    private readonly System.Windows.Threading.DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Track _vol = new(14), _mic = new(14);
    private readonly TextBlock _volIcon = Kit.Icon(Icons.VolumeUp, 22, "Primary"), _micIcon = Kit.Icon(Icons.Mic, 22, "Primary");
    private readonly TextBlock _volText = Kit.Text("", 12, "OnSurfaceVariant"), _micText = Kit.Text("", 12, "OnSurfaceVariant");
    private readonly StackPanel _outputs = new();
    private readonly TextBlock _output = Kit.Text("", 12, "OnSurfaceVariant");
    private bool _outputsOpen;
    private readonly System.Windows.Controls.Primitives.UniformGrid _tiles = new() { Columns = 2 };
    private readonly Image _cover = new() { Width = 54, Height = 54, Stretch = Stretch.UniformToFill };
    private readonly TextBlock _mTitle = Kit.Text("", 14, "OnSurface", FontWeights.Medium), _mArtist = Kit.Text("", 12, "OnSurfaceVariant");
    private readonly TextBlock _play = Kit.Icon(Icons.Play, 22, "OnPrimary");
    private readonly ProgressBar _cpu = new(), _ram = new();
    private readonly TextBlock _cpuText = Kit.Text("", 12, "OnSurfaceVariant"), _ramText = Kit.Text("", 12, "OnSurfaceVariant");
    private bool _updating;

    /// <summary>Ouvert par la souris contre le bord : se referme quand elle s'eloigne.</summary>
    public bool OpenedByHover { get; set; }

    protected override Size PanelSize => new(380, 660);

    public ControlCenterWindow(ShellHost host) : base("right")
    {
        _host = host;
        Title = "WenexaShell réglages rapides";
        foreach (var p in new[] { _cpu, _ram }) p.Style = (Style)Application.Current.FindResource("Bar");
        _ram.SetResourceReference(ForegroundProperty, "Secondary");
        Body.Child = Build();
        Body.Padding = new Thickness(18, 16, 16, 16);
        _timer.Tick += (_, _) => Tick();
        _vol.ValueChanged += v => { if (!_updating && _host.Audio is { } a) a.Change((float)v - a.Volume); UpdateVolume(); };
        _mic.ValueChanged += v => { if (!_updating) Microphone.Volume = (float)v; UpdateVolume(); };
        _host.Media.Changed += () => Dispatcher.BeginInvoke(() => { if (IsOpen) UpdateMedia(); });
    }

    private static TextBlock Heading(string text)
    {
        var t = Kit.Text(text, 12, "Primary", FontWeights.SemiBold);
        t.Margin = new Thickness(2, 14, 0, 6);
        return t;
    }

    private UIElement Build()
    {
        var stack = new StackPanel();

        // en-tete
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
        var gear = Kit.Ghost(Kit.Icon(Icons.Settings, 20), () => { Close(false); _host.Command("settings.open"); }, "Paramètres de WenexaShell", 6);
        var power = Kit.Ghost(Kit.Icon(Icons.Power, 20, "Error"), () => { Close(false); _host.Command("session.toggle"); }, "Alimentation", 6);
        DockPanel.SetDock(power, Dock.Right); DockPanel.SetDock(gear, Dock.Right);
        head.Children.Add(power); head.Children.Add(gear);
        var title = Kit.Text("Réglages rapides", 18, "OnSurface", FontWeights.Medium);
        title.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(title);
        stack.Children.Add(head);

        // son
        stack.Children.Add(Heading("Son"));
        stack.Children.Add(SliderRow(_volIcon, _vol, _volText, () => { _host.Audio?.ToggleMute(); UpdateVolume(); }));
        var outRow = new DockPanel { Margin = new Thickness(36, 2, 0, 0), Cursor = Cursors.Hand, Background = Brushes.Transparent };
        var chevron = Kit.Icon(Icons.Down, 18, "OnSurfaceVariant");
        DockPanel.SetDock(chevron, Dock.Right);
        outRow.Children.Add(chevron);
        outRow.Children.Add(_output);
        outRow.MouseLeftButtonUp += (_, _) => { _outputsOpen = !_outputsOpen; chevron.Text = _outputsOpen ? Icons.Up : Icons.Down; UpdateOutputs(); };
        stack.Children.Add(outRow);
        stack.Children.Add(_outputs);
        if (Microphone.Present)
        {
            var mic = SliderRow(_micIcon, _mic, _micText, () => { Microphone.Muted = !Microphone.Muted; UpdateVolume(); });
            mic.Margin = new Thickness(0, 10, 0, 0);
            stack.Children.Add(mic);
        }

        // interrupteurs
        stack.Children.Add(Heading("Raccourcis"));
        stack.Children.Add(_tiles);

        // musique
        stack.Children.Add(Heading("Musique"));
        var coverBox = new Border { Child = _cover, CornerRadius = new CornerRadius(12), Width = 54, Height = 54, ClipToBounds = true };
        coverBox.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh");
        coverBox.Clip = new RectangleGeometry(new Rect(0, 0, 54, 54), 12, 12);
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0) };
        texts.Children.Add(_mTitle);
        texts.Children.Add(_mArtist);
        var playBtn = Kit.Ghost(_play, () => _host.Media.PlayPause(), "Lecture / pause", 7);
        playBtn.SetResourceReference(BackgroundProperty, "Primary");
        var controls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        controls.Children.Add(Kit.Ghost(Kit.Icon(Icons.Prev, 22), () => _host.Media.Previous(), "Précédent", 5));
        controls.Children.Add(playBtn);
        controls.Children.Add(Kit.Ghost(Kit.Icon(Icons.Next, 22), () => _host.Media.Next(), "Suivant", 5));
        var media = new DockPanel();
        DockPanel.SetDock(coverBox, Dock.Left); DockPanel.SetDock(controls, Dock.Right);
        media.Children.Add(coverBox); media.Children.Add(controls); media.Children.Add(texts);
        stack.Children.Add(Kit.Card(media, 18, 12).Also(c => c.Margin = new Thickness(0)));

        // performances
        stack.Children.Add(Heading("Système"));
        stack.Children.Add(StatRow(Icons.Cpu, "Processeur", _cpu, _cpuText));
        stack.Children.Add(StatRow(Icons.Memory, "Mémoire", _ram, _ramText));
        return stack;
    }

    private static DockPanel SliderRow(TextBlock icon, Track track, TextBlock value, Action toggle)
    {
        var row = new DockPanel();
        var b = Kit.Ghost(icon, toggle, "Couper / remettre", 4);
        b.Margin = new Thickness(0, 0, 6, 0);
        DockPanel.SetDock(b, Dock.Left);
        value.Width = 40;
        value.TextAlignment = TextAlignment.Right;
        value.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(value, Dock.Right);
        row.Children.Add(b); row.Children.Add(value); row.Children.Add(track);
        track.VerticalAlignment = VerticalAlignment.Center;
        return row;
    }

    private static UIElement StatRow(string glyph, string label, ProgressBar bar, TextBlock value)
    {
        var top = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
        var ic = Kit.Icon(glyph, 16, "OnSurfaceVariant");
        ic.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(ic, Dock.Left); DockPanel.SetDock(value, Dock.Right);
        top.Children.Add(ic); top.Children.Add(value); top.Children.Add(Kit.Text(label, 13));
        var s = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
        s.Children.Add(top);
        s.Children.Add(bar);
        return s;
    }

    private void BuildTiles()
    {
        _tiles.Children.Clear();
        var (connected, wifi) = SystemStats.Network();
        bool dark = App.Config.Appearance.Mode.Equals("dark", StringComparison.OrdinalIgnoreCase);
        Tile(!connected ? Icons.WifiOff : wifi ? Icons.Wifi : Icons.Lan, wifi ? "Wi-Fi" : "Réseau", connected ? "Connecté" : "Hors ligne", connected,
            () => Launch.Run(wifi ? "ms-settings:network-wifi" : "ms-settings:network"));
        Tile(Icons.Bluetooth, "Bluetooth", "Appareils", false, () => Launch.Run("ms-settings:bluetooth"));
        Tile(Icons.Coffee, "Rester éveillé", KeepAwake.On ? "Activé" : "Désactivé", KeepAwake.On, () => { KeepAwake.Toggle(); BuildTiles(); }, keepOpen: true);
        Tile(dark ? Icons.Night : Icons.Light, dark ? "Mode sombre" : "Mode clair", "Thème", dark, () => _host.Command(dark ? "scheme.mode light" : "scheme.mode dark"), keepOpen: true);
        Tile(Icons.Wallpaper, "Fond d'écran", "Choisir", false, () => _host.Command("launcher.open >fond "));
        Tile(Icons.Screenshot, "Capture", "Zone de l'écran", false, () => Launch.Run("ms-screenclip:"));
        Tile(Icons.Terminal, "Terminal", "Déroulant", false, () => _host.Command("special.toggle term"));
        if (_host.Notifications is { } nf)
        {
            int n = nf.History.Count;
            Tile(nf.DoNotDisturb ? Icons.BellOff : Icons.Bell, "Notifications", nf.DoNotDisturb ? "Ne pas déranger" : n == 0 ? "Aucune" : $"{n} en attente",
                nf.DoNotDisturb, () => _host.Command("notifications.toggle"));
        }
        else Tile(Icons.Bell, "Notifications", "Centre de Windows", false, () => Launch.Run("ms-actioncenter:"));
        if (Taskbar.Hidden) Tile(Icons.Dock, "Barre Windows", "Zone de notification", false, () => Taskbar.Peek(12));
    }

    private void Tile(string glyph, string title, string sub, bool on, Action act, bool keepOpen = false)
    {
        var ic = Kit.Icon(glyph, 22, on ? "OnPrimary" : "Primary");
        ic.Margin = new Thickness(0, 0, 10, 0);
        ic.VerticalAlignment = VerticalAlignment.Center;
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(Kit.Text(title, 13, on ? "OnPrimary" : "OnSurface", FontWeights.Medium));
        texts.Children.Add(Kit.Text(sub, 11, on ? "OnPrimary" : "OnSurfaceVariant"));
        var row = new DockPanel();
        DockPanel.SetDock(ic, Dock.Left);
        row.Children.Add(ic); row.Children.Add(texts);
        var b = new Pill { Child = row, Height = 54, Padding = new Thickness(16, 0, 12, 0), Margin = new Thickness(_tiles.Children.Count % 2 == 0 ? 0 : 4, 0, _tiles.Children.Count % 2 == 0 ? 4 : 0, 8), Cursor = Cursors.Hand };
        b.SetResourceReference(Border.BackgroundProperty, on ? "Primary" : "SurfaceContainer");
        if (!on)
        {
            b.MouseEnter += (_, _) => b.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh");
            b.MouseLeave += (_, _) => b.SetResourceReference(Border.BackgroundProperty, "SurfaceContainer");
        }
        b.MouseLeftButtonUp += (_, _) => { if (!keepOpen) Close(false); act(); };
        _tiles.Children.Add(b);
    }

    private void UpdateVolume()
    {
        _updating = true;
        var a = _host.Audio;
        float v = a?.Volume ?? 0;
        bool muted = a?.Muted ?? false;
        _vol.Value = v;
        _volIcon.Text = muted || v <= 0.001 ? Icons.VolumeOff : v < 0.5 ? Icons.VolumeDown : Icons.VolumeUp;
        _volText.Text = muted ? "muet" : $"{Math.Round(v * 100)} %";
        float m = Microphone.Volume;
        bool mm = Microphone.Muted;
        _mic.Value = m;
        _micIcon.Text = mm ? "\ue02b" : Icons.Mic;
        _micText.Text = mm ? "muet" : $"{Math.Round(m * 100)} %";
        _updating = false;
    }

    private void UpdateOutputs()
    {
        var devices = AudioDevices.Outputs();
        _output.Text = "Sortie : " + (devices.FirstOrDefault(d => d.IsDefault)?.Name ?? "aucune");
        _outputs.Children.Clear();
        if (!_outputsOpen) return;
        foreach (var d in devices)
        {
            var t = Kit.Text(d.Name, 12, d.IsDefault ? "OnPrimaryContainer" : "OnSurface");
            var box = new Border { Child = t, Padding = new Thickness(12, 7, 12, 7), CornerRadius = new CornerRadius(10), Margin = new Thickness(36, 3, 0, 0), Cursor = Cursors.Hand };
            if (d.IsDefault) box.SetResourceReference(Border.BackgroundProperty, "PrimaryContainer");
            else
            {
                box.Background = Brushes.Transparent;
                box.MouseEnter += (_, _) => box.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh");
                box.MouseLeave += (_, _) => box.Background = Brushes.Transparent;
            }
            string id = d.Id;
            box.MouseLeftButtonUp += (_, _) => { AudioDevices.SetDefault(id); Dispatcher.BeginInvoke(() => { UpdateOutputs(); UpdateVolume(); }); };
            _outputs.Children.Add(box);
        }
    }

    private void UpdateMedia()
    {
        var m = _host.Media;
        _mTitle.Text = m.HasMedia ? m.Title : "Rien en lecture";
        _mArtist.Text = m.HasMedia ? m.Artist : "Lance Spotify ou une vidéo";
        _cover.Source = m.Cover;
        _play.Text = m.Playing ? Icons.Pause : Icons.Play;
    }

    private void Tick()
    {
        _stats.Refresh();
        _cpu.Value = _stats.Cpu;
        _ram.Value = _stats.Memory;
        _cpuText.Text = $"{_stats.Cpu * 100:0} %";
        _ramText.Text = $"{_stats.MemoryUsedGb:0.0} / {_stats.MemoryTotalGb:0} Go";
        if (!_vol.IsMouseCaptured && !_mic.IsMouseCaptured) UpdateVolume();
    }

    protected override void OnOpening()
    {
        BuildTiles();
        UpdateVolume();
        UpdateOutputs();
        UpdateMedia();
        Tick();
    }

    protected override void OnOpened() => _timer.Start();
    protected override void OnClosing() { _timer.Stop(); OpenedByHover = false; }
}
