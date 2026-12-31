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

    protected override Size PanelSize => new(940, 510);

    public DashboardWindow(ShellHost host) : base("top")
    {
        _host = host;
        Title = "WenexaShell tableau de bord";
        _timer.Tick += (_, _) => Tick();
        foreach (var p in new[] { _mProgress, _cpu, _ram, _disk }) p.Style = (Style)Application.Current.FindResource("Bar");
        _ram.SetResourceReference(ForegroundProperty, "Secondary");
        _disk.SetResourceReference(ForegroundProperty, "Tertiary");
        Body.Child = Build();
        Body.Padding = new Thickness(12, 8, 12, 12);
        _host.Media.Changed += () => { if (IsOpen) UpdateMedia(); };
    }

    private UIElement Build()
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
    protected override void OnClosing() { _timer.Stop(); _viz.Stop(); }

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
        _mProgress.Value = m.Length.TotalSeconds > 0 ? Math.Clamp(m.Position.TotalSeconds / m.Length.TotalSeconds, 0, 1) : 0;
    }

    private static string Speed(double kbps) => kbps >= 1024 ? $"{kbps / 1024:0.0} Mo/s" : $"{kbps:0} Ko/s";

    private void UpdateMedia()
    {
        var m = _host.Media;
        _mTitle.Text = m.HasMedia ? m.Title : "Rien en lecture";
        _mArtist.Text = m.HasMedia ? m.Artist : "Lance de la musique (Spotify, YouTube...)";
        _cover.Source = m.Cover;
        _playIcon.Text = m.Playing ? Icons.Pause : Icons.Play;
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
