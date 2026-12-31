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

/// <summary>La barre : logo, bureaux, fenetre active, horloge, etat (son, reseau, batterie), alimentation.</summary>
public sealed class BarWindow : ShellWindow
{
    private readonly ShellHost _host;
    private MonitorState _mon;
    private bool _vertical;
    private readonly StackPanel _workspaces = new();
    private readonly List<Border> _wsDots = new();
    private readonly Image _activeIcon = new() { Width = 22, Height = 22 };
    private readonly TextBlock _activeTitle = Kit.Text("", 13, "OnSurfaceVariant");
    private readonly TextBlock _clockA = Kit.Text("", 15, "Primary", FontWeights.SemiBold);
    private readonly TextBlock _clockB = Kit.Text("", 15, "Primary", FontWeights.SemiBold);
    private readonly TextBlock _volIcon = Kit.Icon(Icons.VolumeUp, 19);
    private readonly TextBlock _netIcon = Kit.Icon(Icons.Wifi, 19);
    private readonly TextBlock _batIcon = Kit.Icon(Icons.Battery, 19);
    private readonly FrameworkElement _activeBox;
    private Button? _batButton;

    public BarWindow(ShellHost host, MonitorState mon)
    {
        _host = host;
        _mon = mon;
        Title = "WenexaShell barre";
        SetResourceReference(BackgroundProperty, "Surface");
        _activeBox = new StackPanel();
        Build();
    }

    private void Build()
    {
        var cfg = App.Config;
        _vertical = ShellLayout.Vertical(cfg);
        var orient = _vertical ? Orientation.Vertical : Orientation.Horizontal;

        // --- logo
        var logo = Kit.Ghost(Kit.Icon(Icons.Sparkle, 22, "Primary"), () => _host.Command("launcher.toggle"), "Lanceur (touche Windows)", 7);

        // --- bureaux
        _workspaces.Orientation = orient;
        _workspaces.Children.Clear();
        _wsDots.Clear();
        for (int i = 1; i <= cfg.Bar.Workspaces; i++)
        {
            int id = i;
            var dot = new Border { CornerRadius = new CornerRadius(999), Margin = _vertical ? new Thickness(0, 3, 0, 3) : new Thickness(3, 0, 3, 0) };
            var hit = new Border { Background = Brushes.Transparent, Padding = new Thickness(5), Child = dot, Cursor = Cursors.Hand, ToolTip = $"Bureau {id}" };
            hit.MouseLeftButtonUp += (_, _) => _host.Command($"workspace.go {id}");
            _wsDots.Add(dot);
            _workspaces.Children.Add(hit);
        }
        var wsPill = new Border { CornerRadius = new CornerRadius(999), Padding = new Thickness(2, 6, 2, 6), Child = _workspaces, Margin = new Thickness(4) };
        if (!_vertical) wsPill.Padding = new Thickness(6, 2, 6, 2);
        wsPill.SetResourceReference(Border.BackgroundProperty, "SurfaceContainer");
        wsPill.MouseWheel += (_, e) => _host.Command(e.Delta < 0 ? "workspace.next" : "workspace.prev");

        // --- fenetre active
        var active = (StackPanel)_activeBox;
        active.Orientation = orient;
        active.Children.Clear();
        active.Margin = new Thickness(6);
        active.Children.Add(_activeIcon);
        _activeTitle.Margin = _vertical ? new Thickness(0, 8, 0, 0) : new Thickness(8, 0, 0, 0);
        _activeTitle.VerticalAlignment = VerticalAlignment.Center;
        if (_vertical)
        {
            _activeTitle.LayoutTransform = new RotateTransform(90);
            _activeTitle.Width = 340;
            _activeTitle.TextAlignment = TextAlignment.Center;
        }
        else _activeTitle.MaxWidth = 420;
        active.Children.Add(_activeTitle);
        active.Visibility = cfg.Bar.ShowActiveWindow ? Visibility.Visible : Visibility.Collapsed;

        // --- etat
        var status = new StackPanel { Orientation = orient };
        var vol = Kit.Ghost(_volIcon, () => _host.Command("volume mute"), "Molette : volume  ·  clic : muet", 5);
        vol.MouseWheel += (_, e) => _host.Command(e.Delta > 0 ? "volume up" : "volume down");
        status.Children.Add(vol);
        status.Children.Add(Kit.Ghost(_netIcon, () => Launch.Run("ms-settings:network"), "Réseau", 5));
        var bat = Kit.Ghost(_batIcon, () => Launch.Run("ms-settings:batterysaver"), "Batterie", 5);
        status.Children.Add(bat);
        _batButton = bat;
        var statusPill = new Border { CornerRadius = new CornerRadius(999), Padding = new Thickness(2, 4, 2, 4), Child = status, Margin = new Thickness(4) };
        statusPill.SetResourceReference(Border.BackgroundProperty, "SurfaceContainer");

        // --- horloge
        var clock = new StackPanel { Orientation = orient, Margin = new Thickness(4, 8, 4, 8), Cursor = Cursors.Hand, Background = Brushes.Transparent };
        _clockA.HorizontalAlignment = _clockB.HorizontalAlignment = HorizontalAlignment.Center;
        _clockA.TextTrimming = _clockB.TextTrimming = TextTrimming.None;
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
        var end = new StackPanel { Orientation = orient, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        end.Children.Add(statusPill);
        end.Children.Add(clock);
        end.Children.Add(power);

        var grid = new Grid { Margin = _vertical ? new Thickness(0, 8, 0, 8) : new Thickness(8, 0, 8, 0) };
        if (_vertical)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(_activeBox, 1); Grid.SetRow(end, 2);
            _activeBox.VerticalAlignment = VerticalAlignment.Center;
            _activeBox.HorizontalAlignment = HorizontalAlignment.Center;
        }
        else
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(_activeBox, 1); Grid.SetColumn(end, 2);
            _activeBox.HorizontalAlignment = HorizontalAlignment.Center;
            _activeBox.VerticalAlignment = VerticalAlignment.Center;
        }
        grid.Children.Add(start);
        grid.Children.Add(_activeBox);
        grid.Children.Add(end);
        Content = grid;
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

    public void UpdateWorkspaces()
    {
        var wm = _host.Wm;
        int activeId = _mon.Active?.Id ?? 1;
        for (int i = 0; i < _wsDots.Count; i++)
        {
            var dot = _wsDots[i];
            bool isActive = activeId == i + 1;
            bool occupied = wm?.Workspaces[i].Windows.Count > 0;
            double len = isActive ? 26 : occupied ? 10 : 8;
            double thick = isActive || occupied ? 10 : 8;
            var key = isActive ? "Primary" : occupied ? "OnSurfaceVariant" : "SurfaceHighest";
            dot.SetResourceReference(Border.BackgroundProperty, key);
            var prop = _vertical ? HeightProperty : WidthProperty;
            if (_vertical) dot.Width = thick; else dot.Height = thick;
            double from = double.IsNaN(_vertical ? dot.Height : dot.Width) ? len : (_vertical ? dot.Height : dot.Width);
            dot.BeginAnimation(prop, new DoubleAnimation(from, len, Kit.Ms(220)) { EasingFunction = Kit.EaseOut });
        }

        var f = wm?.Focused;
        if (f != null && f.Workspace?.Monitor == _mon)
        {
            _activeTitle.Text = f.Title;
            _activeIcon.Source = f.ExePath != null ? ShellIcons.ForFile(f.ExePath, 32) : null;
            _activeBox.ToolTip = f.Title;
        }
        else if (wm == null || _mon.Active?.Windows.Count == 0)
        {
            _activeTitle.Text = wm == null ? "" : "Bureau " + activeId;
            _activeIcon.Source = null;
        }
    }

    public void UpdateClock()
    {
        var now = DateTime.Now;
        bool h24 = App.Config.Bar.Clock24h;
        _clockA.Text = h24 ? now.ToString("HH") : now.ToString("hh");
        _clockB.Text = now.ToString("mm");
        ToolTip = null;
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
    }
}
