using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using WenexaShell.Core;
using WenexaShell.Services;
using WenexaShell.Wm;

namespace WenexaShell.Ui;

/// <summary>
/// La barre : logo, bureaux (avec les icones de leurs fenetres), bureaux speciaux, favoris, applis ouvertes,
/// fenetre active, zone de notification, visualiseur, etat (son, reseau, batterie), horloge, alimentation.
/// </summary>
public sealed class BarWindow : ShellWindow
{
    // En attendant des options dans Config.cs (bar.showTray, bar.showOpenApps, bar.workspaceIcons) : actives.
    private static bool ShowTray => App.Config.Bar.ShowTray;
    private static bool ShowOpenApps => App.Config.Bar.ShowOpenApps;
    private static bool WorkspaceIcons => App.Config.Bar.WorkspaceIcons;
    private const int MaxOpenApps = 8;

    private readonly ShellHost _host;
    private MonitorState _mon;
    private bool _vertical;
    private readonly StackPanel _workspaces = new();
    private readonly List<WsCell> _cells = new();
    private readonly StackPanel _specials = new();
    private Pill? _specialsPill;
    private string _specialsKey = "";
    private readonly StackPanel _favorites = new();
    private readonly List<(AppEntry App, StackPanel Dots)> _favDots = new();
    private readonly StackPanel _openApps = new();
    private readonly Pill _openSep = new();
    private readonly Dictionary<string, OpenItem> _openItems = new();
    private Button? _openMore;
    private readonly Image _activeIcon = new() { Width = 22, Height = 22 };
    private readonly TextBlock _activeTitle = Kit.Text("", 13, "OnSurfaceVariant");
    private readonly TextBlock _clockA = Kit.Text("", 15, "Primary", FontWeights.SemiBold);
    private readonly TextBlock _clockB = Kit.Text("", 15, "Primary", FontWeights.SemiBold);
    private readonly TextBlock _volIcon = Kit.Icon(Icons.VolumeUp, 19);
    private readonly TextBlock _netIcon = Kit.Icon(Icons.Wifi, 19);
    private readonly TextBlock _batIcon = Kit.Icon(Icons.Battery, 19);
    private readonly StackPanel _activeBox = new();
    private Visualizer? _viz;
    private TrayStrip? _tray;
    private Button? _batButton, _coffee, _volButton;
    private BarMenu? _menu;
    private readonly DispatcherTimer _appsPoll = new() { Interval = TimeSpan.FromMilliseconds(1500) };

    public BarWindow(ShellHost host, MonitorState mon)
    {
        _host = host;
        _mon = mon;
        Title = "WenexaShell barre";
        SetResourceReference(BackgroundProperty, "Surface");
        KeepAwake.Changed += UpdateStatus;
        if (ShowTray) TrayHost.Start();
        // sans gestionnaire de fenetres, personne ne previent quand une fenetre s'ouvre : on regarde de temps en temps
        _appsPoll.Tick += (_, _) => { if (_host.Wm == null) { UpdateOpenApps(); UpdateFavorites(); } };
        _appsPoll.Start();
        Closed += (_, _) => { KeepAwake.Changed -= UpdateStatus; _viz?.Stop(); _tray?.Detach(); _appsPoll.Stop(); _menu?.Close(); };
        Build();
    }

    private Thickness Along(double a, double b) => _vertical ? new Thickness(0, a, 0, b) : new Thickness(a, 0, b, 0);

    private static void Detach(UIElement e) { if (e is FrameworkElement { Parent: Panel p }) p.Children.Remove(e); }

    private string Position => App.Config.Bar.Position.ToLowerInvariant();

    /// <summary>Info-bulle du cote interieur de la barre (pas sous le curseur, contre le bord de l'ecran).</summary>
    private T Tip<T>(T e, object? tip) where T : FrameworkElement
    {
        e.ToolTip = tip;
        ToolTipService.SetPlacement(e, Position switch { "right" => PlacementMode.Left, "top" => PlacementMode.Bottom, "bottom" => PlacementMode.Top, _ => PlacementMode.Right });
        ToolTipService.SetInitialShowDelay(e, 400);
        return e;
    }

    private void Build()
    {
        var cfg = App.Config;
        _vertical = ShellLayout.Vertical(cfg);
        var orient = _vertical ? Orientation.Vertical : Orientation.Horizontal;
        _viz?.Stop();
        _tray?.Detach();
        _tray = null;

        // --- logo : clic = lanceur, clic droit = parametres
        var logo = Kit.Ghost(Kit.Icon(Icons.Sparkle, 22, "Primary"), () => _host.Command("launcher.toggle"), null, 7);
        Tip(logo, "Lanceur  ·  clic droit : paramètres");
        logo.MouseRightButtonUp += (_, e) => { _host.Command("settings.open"); e.Handled = true; };

        // --- bureaux : une case par bureau, avec les icones des fenetres qui y sont ouvertes
        _workspaces.Orientation = orient;
        _workspaces.Children.Clear();
        _cells.Clear();
        bool numbers = cfg.Bar.WorkspaceStyle.Equals("numbers", StringComparison.OrdinalIgnoreCase);
        for (int i = 1; i <= cfg.Bar.Workspaces; i++)
        {
            var cell = new WsCell(i, _vertical, numbers);
            int id = i;
            cell.Root.MouseLeftButtonUp += (_, _) => _host.Command($"workspace.go {id}");
            cell.Root.SizeChanged += (_, _) => QueueIndicator();
            Tip(cell.Root, $"Bureau {id}");
            _cells.Add(cell);
            _workspaces.Children.Add(cell.Root);
        }
        // capsule active qui glisse et s'etire d'un bureau a l'autre (comme Caelestia), sous les icones
        var wsLayer = new Grid();
        Detach(_wsIndicator);
        _wsIndicator.SetResourceReference(Border.BackgroundProperty, "Primary");
        _wsIndicator.HorizontalAlignment = HorizontalAlignment.Left;
        _wsIndicator.VerticalAlignment = VerticalAlignment.Top;
        _wsIndicator.IsHitTestVisible = false;
        _wsIndicator.RenderTransform = _wsMove;
        _wsIndicator.CornerRadius = new CornerRadius(WsCell.Cross / 2);
        _wsLead = _wsTrail = double.NaN;
        wsLayer.Children.Add(_wsIndicator);
        wsLayer.Children.Add(_workspaces);
        _workspaces.LayoutUpdated += (_, _) => { if (double.IsNaN(_wsLead)) MoveWsIndicator(false); };
        var wsPill = new Pill { Padding = _vertical ? new Thickness(3, 4, 3, 4) : new Thickness(4, 3, 4, 3), Child = wsLayer, Margin = new Thickness(4) };
        wsPill.SetResourceReference(Border.BackgroundProperty, "SurfaceContainer");
        wsPill.MouseWheel += (_, e) => _host.Command(e.Delta < 0 ? "workspace.next" : "workspace.prev");

        // --- bureaux speciaux qui contiennent des fenetres (Spotify, Discord, terminal...)
        _specials.Orientation = orient;
        _specials.Children.Clear();
        _specialsKey = "";
        Detach(_specials);
        _specialsPill = new Pill { Padding = _vertical ? new Thickness(3, 3, 3, 3) : new Thickness(3, 3, 3, 3), Child = _specials, Margin = new Thickness(4), Visibility = Visibility.Collapsed };
        _specialsPill.SetResourceReference(Border.BackgroundProperty, "SurfaceContainer");

        // --- favoris, puis applis ouvertes qui ne sont pas en favoris
        _favorites.Orientation = orient;
        _favorites.Margin = Along(6, 0);
        _openApps.Orientation = orient;
        _openApps.Children.Clear();
        _openItems.Clear();
        _openMore = null;
        _openSep.Width = _vertical ? 18 : 2;
        _openSep.Height = _vertical ? 2 : 18;
        _openSep.Margin = Along(6, 6);
        _openSep.Opacity = 0.5;
        _openSep.HorizontalAlignment = HorizontalAlignment.Center;
        _openSep.VerticalAlignment = VerticalAlignment.Center;
        _openSep.SetResourceReference(Border.BackgroundProperty, "Outline");
        Detach(_openSep);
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

        // --- zone de notification (icones des applis en arriere-plan)
        if (ShowTray && TrayHost.Running) _tray = new TrayStrip(_vertical, cfg.Bar.Position) { Margin = Along(2, 2) };

        // --- visualiseur (quand de la musique joue)
        _viz = new Visualizer(6) { Width = 28, Height = 22, Margin = new Thickness(4, 6, 4, 6), Visibility = Visibility.Collapsed };

        // --- rester eveille
        _coffee = Kit.Ghost(Kit.Icon(Icons.Coffee, 19, "Tertiary"), () => KeepAwake.Set(false), null, 5);
        Tip(_coffee, "Le PC reste allumé  ·  clic : arrêter");
        _coffee.Visibility = Visibility.Collapsed;

        // --- etat
        var status = new StackPanel { Orientation = orient };
        Detach(_volIcon); Detach(_netIcon); Detach(_batIcon);
        _volButton = Tip(Kit.Ghost(_volIcon, () => _host.Command("audio.popup"), null, 5), "Son  ·  molette : volume  ·  clic droit : muet");
        _volButton.MouseWheel += (_, e) => _host.Command(e.Delta > 0 ? "volume up" : "volume down");
        _volButton.MouseRightButtonUp += (_, e) => { _host.Command("volume mute"); e.Handled = true; };
        status.Children.Add(_volButton);
        status.Children.Add(Tip(Kit.Ghost(_netIcon, () => Launch.Run("ms-settings:network"), null, 5), "Réseau"));
        _batButton = Tip(Kit.Ghost(_batIcon, () => Launch.Run("ms-settings:batterysaver"), null, 5), "Batterie");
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
        Tip(clock, "Tableau de bord (Win+N)");

        var power = Tip(Kit.Ghost(Kit.Icon(Icons.Power, 21, "Error"), () => _host.Command("session.toggle"), null, 7), "Alimentation (Win+Échap)");

        // --- assemblage : debut / milieu / fin
        var start = new StackPanel { Orientation = orient, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        start.Children.Add(logo);
        start.Children.Add(wsPill);
        start.Children.Add(_specialsPill);
        start.Children.Add(_favorites);
        start.Children.Add(_openSep);
        start.Children.Add(_openApps);
        var end = new StackPanel { Orientation = orient, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        if (_tray != null) end.Children.Add(_tray);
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

    // ------------------------------------------------------------------ favoris

    /// <summary>Favoris : clic = ouvrir ou retrouver la fenetre, clic molette = nouvelle fenetre, clic droit = retirer.</summary>
    public void BuildFavorites()
    {
        _favorites.Children.Clear();
        _favDots.Clear();
        // appele aussi quand le pack d'icones change : on oublie les icones des fenetres
        WindowApps.ClearIcons();
        foreach (var c in _cells) c.Key = "";
        foreach (var it in _openItems.Values) it.IconKey = "";
        _specialsKey = "";
        var cfg = App.Config;
        _favorites.Visibility = cfg.Bar.ShowFavorites && cfg.Launcher.Favorites.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var id in cfg.Launcher.Favorites)
        {
            var app = _host.Apps.Find(id);
            if (app == null) continue;
            var img = new Image { Width = 24, Height = 24, Source = IconPacks.Find(app.Name, null, app.AppId, AppIndex.ExePath(app.AppId)) ?? ShellIcons.ForApp(app.AppId, 32) };
            var dots = new StackPanel();
            var stack = AppStack(img, dots);
            string appId = app.AppId;
            var b = Kit.Ghost(stack, () => _host.Command("favorite.open " + appId), null, 5);
            Tip(b, app.Name + "  ·  clic molette : nouvelle fenêtre  ·  clic droit : retirer");
            b.PreviewMouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { _host.Command("favorite.new " + appId); e.Handled = true; } };
            b.MouseRightButtonUp += (_, e) => { _host.Command("favorite.toggle " + appId); e.Handled = true; };
            b.Margin = Along(1, 1);
            _favorites.Children.Add(b);
            _favDots.Add((app, dots));
        }
        UpdateFavorites();
        UpdateOpenApps();
    }

    /// <summary>Icone + points (a gauche en vertical, cote bord d'ecran ; dessous en horizontal).</summary>
    private FrameworkElement AppStack(Image img, StackPanel dots)
    {
        var stack = new StackPanel { Orientation = _vertical ? Orientation.Horizontal : Orientation.Vertical };
        dots.Orientation = _vertical ? Orientation.Vertical : Orientation.Horizontal;
        if (_vertical)
        {
            dots.VerticalAlignment = VerticalAlignment.Center;
            dots.Margin = new Thickness(0, 0, 3, 0);
            dots.Width = 4;
            stack.Children.Add(dots);
            stack.Children.Add(img);
            stack.Margin = new Thickness(-7, 0, 0, 0);
        }
        else
        {
            dots.HorizontalAlignment = HorizontalAlignment.Center;
            dots.Margin = new Thickness(0, 3, 0, 0);
            dots.Height = 4;
            stack.Children.Add(img);
            stack.Children.Add(dots);
        }
        return stack;
    }

    /// <summary>Un point par fenetre (3 au plus) ; l'appli active a des points colores et le premier s'allonge.</summary>
    private void RenderDots(StackPanel dots, int count, bool active)
    {
        int n = Math.Min(count, 3);
        string key = n + (active ? "a" : "");
        if (dots.Tag as string == key) return;
        dots.Tag = key;
        dots.Children.Clear();
        for (int i = 0; i < n; i++)
        {
            bool big = active && i == 0;
            var d = new Pill
            {
                Width = _vertical ? 4 : big ? 10 : 4, Height = _vertical ? big ? 10 : 4 : 4,
                Margin = _vertical ? new Thickness(0, i == 0 ? 0 : 2, 0, 0) : new Thickness(i == 0 ? 0 : 2, 0, 0, 0),
            };
            d.SetResourceReference(Border.BackgroundProperty, active ? "Primary" : "OnSurfaceVariant");
            if (!active) d.Opacity = 0.8;
            dots.Children.Add(d);
        }
        if (n > 0 && Motion.Scale > 0)
            dots.BeginAnimation(OpacityProperty, new DoubleAnimation(0.3, 1, Motion.Ms(240)) { EasingFunction = Motion.EmphasizedDecel });
    }

    private static bool FavMatches(AppEntry app, AppWindow w)
    {
        if (w.AppUserModelId is { Length: > 0 } id && id.Equals(app.AppId, StringComparison.OrdinalIgnoreCase)) return true;
        // l'Explorateur de fichiers : AppId "Microsoft.Windows.Explorer", processus explorer
        if (w.Process.Equals("explorer", StringComparison.OrdinalIgnoreCase))
            return app.AppId.Contains("Explorer", StringComparison.OrdinalIgnoreCase) && !app.AppId.Contains("Internet", StringComparison.OrdinalIgnoreCase);
        return AppIndex.Matches(app, w.Process, w.ExePath);
    }

    private List<AppWindow>? _windows;
    private DateTime _windowsAt;

    /// <summary>Fenetres ouvertes, gardees un court instant (plusieurs mises a jour arrivent souvent ensemble).</summary>
    private List<AppWindow> Windows()
    {
        if (_windows != null && (DateTime.UtcNow - _windowsAt).TotalMilliseconds < 120) return _windows;
        _windowsAt = DateTime.UtcNow;
        try { return _windows = WindowApps.List(_host.Wm); }
        catch (Exception ex) { Log.Error("Barre : fenetres", ex); return _windows = new(); }
    }

    private IntPtr FocusedHandle => _host.Wm?.Focused?.Handle ?? Native.GetForegroundWindow();

    public void UpdateFavorites()
    {
        if (_favDots.Count == 0) return;
        var wins = Windows();
        var focus = FocusedHandle;
        foreach (var (app, dots) in _favDots)
        {
            var mine = wins.Where(w => FavMatches(app, w)).ToList();
            RenderDots(dots, mine.Count, mine.Any(w => w.Handle == focus));
        }
    }

    // ------------------------------------------------------------------ applis ouvertes

    private sealed class OpenItem
    {
        public required string Key;
        public required Button Button;
        public required Image Image;
        public required StackPanel Dots;
        public List<AppWindow> Windows = new();
        public string IconKey = "";
        public string Name = "";
    }

    private void UpdateOpenApps()
    {
        if (!ShowOpenApps) { _openApps.Visibility = _openSep.Visibility = Visibility.Collapsed; return; }
        var favs = _favDots.Select(f => f.App).ToList();
        var groups = new List<(string Key, List<AppWindow> Wins)>();
        var byKey = new Dictionary<string, List<AppWindow>>();
        foreach (var w in Windows())
        {
            if (favs.Any(a => FavMatches(a, w))) continue;
            if (!byKey.TryGetValue(w.GroupKey, out var list)) { byKey[w.GroupKey] = list = new(); groups.Add((w.GroupKey, list)); }
            list.Add(w);
        }
        // ordre stable : les applis deja la gardent leur place, les nouvelles arrivent au bout
        var order = _openItems.Keys.Where(byKey.ContainsKey).ToList();
        order.AddRange(groups.Select(g => g.Key).Where(k => !_openItems.ContainsKey(k)));
        var visible = order.Take(order.Count > MaxOpenApps ? MaxOpenApps - 1 : MaxOpenApps).ToList();
        var overflow = order.Skip(visible.Count).ToList();

        foreach (var key in _openItems.Keys.Where(k => !visible.Contains(k)).ToList())
        {
            BarAnim.Out(_openApps, _openItems[key].Button);
            _openItems.Remove(key);
        }
        var focus = FocusedHandle;
        int index = 0;
        foreach (var key in visible)
        {
            var wins = byKey[key].OrderBy(w => w.Handle.ToInt64()).ToList();
            if (!_openItems.TryGetValue(key, out var item))
            {
                item = CreateOpenItem(key);
                _openItems[key] = item;
                _openApps.Children.Insert(BarAnim.LiveIndex(_openApps, index), item.Button);
                BarAnim.In(item.Button);
            }
            item.Windows = wins;
            var first = wins[0];
            if (item.IconKey.Length == 0)
            {
                var src = WindowApps.Icon(first, 32);
                if (src != null) { item.Image.Source = src; item.IconKey = key; }
            }
            if (item.Name.Length == 0) item.Name = AppName(first);
            bool active = wins.Any(w => w.Handle == focus);
            RenderDots(item.Dots, wins.Count, active);
            string where = first.Managed?.Workspace is { } ws ? ws.IsSpecial ? $"bureau spécial « {ws.Special} »" : $"bureau {ws.Id}" : "";
            Tip(item.Button, wins.Count == 1
                ? $"{item.Name}{(where.Length > 0 ? "  ·  " + where : "")}\n{Shorten(first.Title, 60)}\nclic molette : fermer  ·  clic droit : menu"
                : $"{item.Name}  ·  {wins.Count} fenêtres\nclic : fenêtre suivante  ·  clic molette : fermer  ·  clic droit : menu");
            index++;
        }

        // "+N" : le reste dans un menu
        if (overflow.Count > 0)
        {
            if (_openMore == null)
            {
                var t = Kit.Text("", 12, "OnSurfaceVariant", FontWeights.SemiBold);
                t.TextTrimming = TextTrimming.None;
                _openMore = Kit.Ghost(t, () => OpenOverflow(), null, 6);
                _openMore.Margin = Along(1, 1);
                _openApps.Children.Add(_openMore);
                BarAnim.In(_openMore);
            }
            ((TextBlock)_openMore.Content).Text = "+" + overflow.Count;
            _openMore.Tag = overflow.Select(k => byKey[k]).ToList();
            Tip(_openMore, $"{overflow.Count} autres applis ouvertes");
            // toujours en dernier
            if (_openApps.Children.IndexOf(_openMore) != _openApps.Children.Count - 1) { _openApps.Children.Remove(_openMore); _openApps.Children.Add(_openMore); }
        }
        else if (_openMore != null) { BarAnim.Out(_openApps, _openMore); _openMore = null; }

        bool any = _openItems.Count > 0 || _openMore != null;
        _openApps.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        _openSep.Visibility = any && _favorites.Visibility == Visibility.Visible && _favDots.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string Shorten(string s, int n) => s.Length <= n ? s : s[..(n - 1)] + "…";

    private static readonly Dictionary<string, string> NameCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Nom lisible : l'appli du menu Demarrer, sinon la description de l'exe, sinon le processus.</summary>
    private string AppName(AppWindow w)
    {
        string key = w.GroupKey;
        if (NameCache.TryGetValue(key, out var n)) return n;
        n = "";
        try
        {
            var app = FindApp(w, exact: true);
            if (app != null) n = app.Name;
            else if (w.ExePath != null && FileVersionInfo.GetVersionInfo(w.ExePath).FileDescription is { Length: > 0 } d) n = d.Trim();
        }
        catch { }
        if (n.Length == 0) n = w.Process.Length > 0 ? char.ToUpper(w.Process[0]) + w.Process[1..] : "Application";
        NameCache[key] = n;
        return n;
    }

    /// <summary>L'appli du menu Demarrer d'une fenetre (pour l'epingler).</summary>
    private AppEntry? FindApp(AppWindow w, bool exact = false)
    {
        var apps = _host.Apps.Apps;
        if (w.AppUserModelId is { Length: > 0 } id && apps.FirstOrDefault(a => a.AppId.Equals(id, StringComparison.OrdinalIgnoreCase)) is { } byId) return byId;
        if (w.ExePath != null && apps.FirstOrDefault(a => a.AppId.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                && string.Equals(AppIndex.ExePath(a.AppId), w.ExePath, StringComparison.OrdinalIgnoreCase)) is { } byExe) return byExe;
        if (w.Process.Equals("explorer", StringComparison.OrdinalIgnoreCase))
            return apps.FirstOrDefault(a => a.AppId.Equals("Microsoft.Windows.Explorer", StringComparison.OrdinalIgnoreCase));
        if (exact) return null;
        return apps.FirstOrDefault(a => AppIndex.Matches(a, w.Process, w.ExePath));
    }

    private OpenItem CreateOpenItem(string key)
    {
        var img = new Image { Width = 24, Height = 24 };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        var dots = new StackPanel();
        var stack = AppStack(img, dots);
        OpenItem? self = null;
        var b = Kit.Ghost(stack, () => { if (self != null) Cycle(self); }, null, 5);
        b.Margin = Along(1, 1);
        b.PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle || self == null) return;
            if (Target(self) is { } w) CloseWindow(w);
            e.Handled = true;
        };
        b.MouseRightButtonUp += (_, e) => { if (self != null) OpenMenu(self, b); e.Handled = true; };
        self = new OpenItem { Key = key, Button = b, Image = img, Dots = dots };
        return self;
    }

    /// <summary>La fenetre visee par l'appli : celle qui a le focus si elle en fait partie, sinon la premiere.</summary>
    private AppWindow? Target(OpenItem item)
    {
        var focus = FocusedHandle;
        return item.Windows.FirstOrDefault(w => w.Handle == focus) ?? item.Windows.FirstOrDefault();
    }

    /// <summary>Clic : amene la fenetre (en changeant de bureau) ; plusieurs fenetres = la suivante a chaque clic.</summary>
    private void Cycle(OpenItem item)
    {
        var wins = item.Windows.Where(w => Native.IsWindow(w.Handle)).ToList();
        if (wins.Count == 0) return;
        int i = wins.FindIndex(w => w.Handle == FocusedHandle);
        Focus(wins[(i + 1) % wins.Count]);
    }

    private void Focus(AppWindow w)
    {
        var wm = _host.Wm;
        var managed = w.Managed ?? wm?.AllWindows.FirstOrDefault(m => m.Handle == w.Handle);
        if (wm != null && managed != null)
        {
            // bureau normal : GoTo(id, focus) ; bureau special : Activate l'affiche par-dessus le bureau courant
            if (managed.Workspace is { IsSpecial: false, IsVisible: false } ws) wm.GoTo(ws.Id, focus: managed);
            else wm.Activate(managed);
            return;
        }
        if (Native.IsIconic(w.Handle)) Native.ShowWindow(w.Handle, Native.SW_RESTORE);
        Native.ForceForeground(w.Handle);
    }

    private static void CloseWindow(AppWindow w) => Native.PostMessage(w.Handle, (uint)Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);

    private Point Anchor(FrameworkElement e) => e.PointToScreen(new Point(e.ActualWidth / 2, e.ActualHeight / 2));

    private BarMenu Menu() => _menu ??= new BarMenu();

    private void OpenMenu(OpenItem item, FrameworkElement anchor)
    {
        var wins = item.Windows.Where(w => Native.IsWindow(w.Handle)).ToList();
        if (wins.Count == 0) return;
        var first = wins[0];
        var items = new List<BarMenu.Item?> { new("", item.Name, () => Focus(Target(item) ?? first), item.Image.Source, Bold: true) };
        if (wins.Count > 1)
        {
            var focus = FocusedHandle;
            foreach (var w in wins)
            {
                var ww = w;
                string where = w.Managed?.Workspace is { } ws ? ws.IsSpecial ? ws.Special + " · " : ws.Id + " · " : "";
                items.Add(new(w.Handle == focus ? Icons.Check : Icons.Window, where + Shorten(w.Title, 48), () => Focus(ww)));
            }
        }
        items.Add(null);
        var app = FindApp(first);
        if (app != null) items.Add(new(Icons.Pin, "Épingler aux favoris", () => _host.Command("favorite.toggle " + app.AppId)));
        else items.Add(new(Icons.Pin, "Épingler aux favoris (absente du menu Démarrer)", null, Enabled: false));
        if (Target(item) is { } t) items.Add(new(Icons.Close, "Fermer la fenêtre", () => CloseWindow(t)));
        if (wins.Count > 1) items.Add(new(Icons.Delete, $"Fermer tout ({wins.Count})", () => { foreach (var w in wins) CloseWindow(w); }, Brush: "Error"));
        Menu().Open(items, _barRect, Anchor(anchor), Position, _mon.Scale);
    }

    private void OpenOverflow()
    {
        if (_openMore?.Tag is not List<List<AppWindow>> groups) return;
        var items = new List<BarMenu.Item?>();
        foreach (var g in groups)
        {
            foreach (var w in g)
            {
                var ww = w;
                items.Add(new("", $"{AppName(w)}  ·  {Shorten(w.Title, 40)}", () => Focus(ww), WindowApps.Icon(w, 32)));
            }
        }
        Menu().Open(items, _barRect, Anchor(_openMore), Position, _mon.Scale);
    }

    // ------------------------------------------------------------------ placement

    public void Layout(MonitorState mon)
    {
        _mon = mon;
        if (_vertical != ShellLayout.Vertical(App.Config)) Build();
        var (bar, _) = ShellLayout.Compute(App.Config, mon.Bounds, mon.Scale);
        RegisterAppBar(bar);
        PlacePx(bar);
        // ecran principal : les applis qui cherchent "la barre des taches" trouvent la notre
        if (mon.Bounds.Contains(0, 0)) TrayHost.SetBarRect(bar, App.Config.Bar.Position);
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

    // ------------------------------------------------------------------ bureaux

    /// <summary>Case d'un bureau : point (vide), numero, et icones des fenetres (3 au plus, puis "+N").</summary>
    private sealed class WsCell
    {
        public const double Cross = 26, Icon = 16, ActiveLength = 40;
        public readonly int Id;
        public readonly Grid Root = new() { Background = Brushes.Transparent, Cursor = Cursors.Hand };
        public readonly Pill Bg = new() { Opacity = 0 };
        public readonly StackPanel Content = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        public readonly Pill Dot = new() { Width = 8, Height = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        public readonly TextBlock? Num;
        public readonly bool Vertical;
        public string Key = "";
        public HashSet<string> Apps = new();
        public bool? BgOn;
        public double Length = double.NaN;

        public WsCell(int id, bool vertical, bool numbers)
        {
            Id = id;
            Vertical = vertical;
            Content.Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal;
            if (vertical) { Root.Width = Cross; Root.Margin = new Thickness(0, 1, 0, 1); }
            else { Root.Height = Cross; Root.Margin = new Thickness(1, 0, 1, 0); }
            Bg.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh");
            Root.Children.Add(Bg);
            Root.Children.Add(Content);
            if (numbers)
            {
                Num = Kit.Text(id.ToString(), 12, "OnSurfaceVariant", FontWeights.SemiBold);
                Num.HorizontalAlignment = HorizontalAlignment.Center;
                Num.VerticalAlignment = VerticalAlignment.Center;
                Num.TextAlignment = TextAlignment.Center;
                Num.TextTrimming = TextTrimming.None;
            }
        }
    }

    private readonly Border _wsIndicator = new();
    private readonly TranslateTransform _wsMove = new();
    private double _wsLead = double.NaN, _wsTrail = double.NaN;
    private int _wsShown;
    private bool _indicatorQueued;
    private WsCell? _wsAnimCell;
    private bool _wsAnimating;

    private WsCell? ActiveCell
    {
        get
        {
            int activeId = _mon.Active?.Id ?? 1;
            return activeId >= 1 && activeId <= _cells.Count ? _cells[activeId - 1] : null;
        }
    }

    /// <summary>Debut et fin (le long de la barre) et position en travers de la case, dans le calque des bureaux.</summary>
    private bool Span(WsCell cell, out double a, out double b, out double cross)
    {
        a = b = cross = 0;
        if (cell.Root.ActualWidth <= 0 || _wsIndicator.Parent is not Grid layer) return false;
        Point p;
        try { p = cell.Root.TranslatePoint(new Point(0, 0), layer); } catch { return false; }
        a = _vertical ? p.Y : p.X;
        b = a + (_vertical ? cell.Root.ActualHeight : cell.Root.ActualWidth);
        cross = _vertical ? p.X : p.Y;
        return true;
    }

    private void QueueIndicator()
    {
        if (_indicatorQueued) return;
        _indicatorQueued = true;
        Dispatcher.BeginInvoke(() => { _indicatorQueued = false; MoveWsIndicator(true); }, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// Le bord avant de la capsule part vite, le bord arriere suit : la capsule s'etire puis se resserre.
    /// La cible est relue a chaque image : la case peut grandir pendant le trajet (icones, case active plus longue).
    /// </summary>
    private void MoveWsIndicator(bool animate)
    {
        var cell = ActiveCell;
        if (cell == null || !Span(cell, out double a, out double b, out double cross)) return;
        if (_vertical) { _wsIndicator.Width = WsCell.Cross; _wsMove.X = cross; } else { _wsIndicator.Height = WsCell.Cross; _wsMove.Y = cross; }
        if (!animate || double.IsNaN(_wsLead) || Motion.Scale <= 0)
        {
            _wsShown++;
            _wsAnimating = false;
            _wsLead = a; _wsTrail = b;
            ApplyWs(a, b);
            return;
        }
        // deja en route vers cette case : l'animation suit la case a chaque image, rien a relancer
        if (_wsAnimating && _wsAnimCell == cell) return;
        if (Math.Abs(a - _wsLead) < 0.5 && Math.Abs(b - _wsTrail) < 0.5) return;
        _wsAnimCell = cell;
        _wsAnimating = true;
        double fromA = _wsLead, fromB = _wsTrail;
        bool forward = a > fromA;
        var t0 = DateTime.Now;
        double fast = 260 * Motion.Scale, slow = 460 * Motion.Scale;
        int token = ++_wsShown;
        void Step(object? s, EventArgs e)
        {
            if (token != _wsShown) { CompositionTarget.Rendering -= Step; return; }
            var c = ActiveCell;
            if (c == null || !Span(c, out double ta, out double tb, out double tc)) { _wsAnimating = false; CompositionTarget.Rendering -= Step; return; }
            if (_vertical) _wsMove.X = tc; else _wsMove.Y = tc;
            double ms = (DateTime.Now - t0).TotalMilliseconds;
            double tf = Math.Min(1, ms / fast), ts = Math.Min(1, ms / slow);
            double ef = Motion.EmphasizedDecel.Ease(tf), es = Motion.EmphasizedDecel.Ease(ts);
            // en avancant, le bord droit mene ; en reculant, le bord gauche mene
            double ca = fromA + (ta - fromA) * (forward ? es : ef);
            double cb = fromB + (tb - fromB) * (forward ? ef : es);
            _wsLead = ca; _wsTrail = cb;
            ApplyWs(ca, cb);
            if (ts >= 1) { _wsLead = ta; _wsTrail = tb; ApplyWs(ta, tb); _wsAnimating = false; CompositionTarget.Rendering -= Step; }
        }
        CompositionTarget.Rendering += Step;
    }

    private void ApplyWs(double a, double b)
    {
        double len = Math.Max(WsCell.Cross * 0.6, b - a);
        if (_vertical) { _wsMove.Y = a; _wsIndicator.Height = len; }
        else { _wsMove.X = a; _wsIndicator.Width = len; }
    }

    public void UpdateWorkspaces()
    {
        var wm = _host.Wm;
        int activeId = _mon.Active?.Id ?? 1;
        _windows = null; // une fenetre vient peut-etre de s'ouvrir ou de changer de bureau
        var wins = Windows();
        var byHandle = new Dictionary<IntPtr, AppWindow>();
        foreach (var w in wins) byHandle.TryAdd(w.Handle, w);

        for (int i = 0; i < _cells.Count; i++)
        {
            var cell = _cells[i];
            bool isActive = activeId == i + 1;
            var ws = wm != null && i < wm.Workspaces.Count ? wm.Workspaces[i] : null;
            var list = new List<AppWindow>();
            if (ws != null)
                foreach (var mw in ws.Windows)
                    list.Add(byHandle.TryGetValue(mw.Handle, out var aw) ? aw : new AppWindow(mw.Handle, mw.Process, mw.ExePath, null, mw));
            UpdateCell(cell, isActive, list);
        }

        QueueIndicator();
        UpdateSpecials(wins);

        var f = wm?.Focused;
        if (f != null && f.Workspace?.Monitor == _mon)
        {
            _activeTitle.Text = f.Title;
            var aw = byHandle.TryGetValue(f.Handle, out var x) ? x : new AppWindow(f.Handle, f.Process, f.ExePath, null, f);
            _activeIcon.Source = WindowApps.Icon(aw, 32);
            _activeBox.ToolTip = f.Title;
        }
        else if (wm == null || _mon.Active?.Windows.Count == 0)
        {
            _activeTitle.Text = wm == null ? "" : "Bureau " + activeId;
            _activeIcon.Source = null;
        }
        UpdateFavorites();
        UpdateOpenApps();
    }

    private void UpdateCell(WsCell cell, bool active, List<AppWindow> wins)
    {
        bool occupied = wins.Count > 0;
        // une icone par appli (comme Caelestia) : 3 au plus, sinon 2 et "+N"
        var apps = WorkspaceIcons ? wins.DistinctBy(w => w.GroupKey).ToList() : new();
        string key = (active ? "A" : "-") + string.Join("|", apps.Select(w => w.GroupKey)) + (occupied ? "o" : "");
        // longueur le long de la barre : un point pour un bureau vide, la capsule active s'allonge
        double len = active ? WsCell.ActiveLength : occupied ? WsCell.Cross : cell.Num != null ? WsCell.Cross - 4 : 16;
        AnimateLength(cell, len);

        bool bg = occupied && !active;
        if (cell.BgOn != bg)
        {
            cell.BgOn = bg;
            cell.Bg.BeginAnimation(OpacityProperty, new DoubleAnimation(bg ? 0.9 : 0, Motion.Ms(200)));
        }
        if (cell.Key == key) return;
        var oldApps = cell.Apps;
        cell.Apps = apps.Select(w => w.GroupKey).ToHashSet();
        cell.Key = key;

        cell.Content.Children.Clear();
        if (cell.Num != null)
        {
            cell.Num.SetResourceReference(TextBlock.ForegroundProperty, active ? "OnPrimary" : occupied ? "OnSurface" : "Outline");
            cell.Num.Margin = occupied ? (cell.Vertical ? new Thickness(0, 5, 0, 1) : new Thickness(5, 0, 1, 0)) : new Thickness(0);
            cell.Content.Children.Add(cell.Num);
        }
        if (!occupied || !WorkspaceIcons)
        {
            if (cell.Num == null)
            {
                cell.Dot.SetResourceReference(Border.BackgroundProperty, active ? "OnPrimary" : occupied ? "OnSurfaceVariant" : "Outline");
                cell.Dot.Opacity = active || occupied ? 1 : 0.6;
                cell.Content.Children.Add(cell.Dot);
            }
        }
        else
        {
            int shown = apps.Count > 3 ? 2 : apps.Count;
            for (int k = 0; k < shown; k++)
            {
                var img = new Image { Width = WsCell.Icon, Height = WsCell.Icon, Source = WindowApps.Icon(apps[k], 32), Opacity = active ? 1 : 0.85 };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                img.Margin = cell.Vertical ? new Thickness(0, k == 0 && cell.Num == null ? 5 : 2, 0, k == shown - 1 && apps.Count <= 3 ? 5 : 1)
                                           : new Thickness(k == 0 && cell.Num == null ? 5 : 2, 0, k == shown - 1 && apps.Count <= 3 ? 5 : 1, 0);
                cell.Content.Children.Add(img);
                // fondu seulement pour une appli qui arrive (pas quand on change juste de bureau actif)
                if (Motion.Scale > 0 && !oldApps.Contains(apps[k].GroupKey))
                    img.BeginAnimation(OpacityProperty, new DoubleAnimation(0, active ? 1 : 0.85, Motion.Ms(260)) { EasingFunction = Motion.EmphasizedDecel });
            }
            if (apps.Count > 3)
            {
                var more = Kit.Text("+" + (apps.Count - 2), 10, active ? "OnPrimary" : "OnSurfaceVariant", FontWeights.SemiBold);
                more.TextTrimming = TextTrimming.None;
                more.HorizontalAlignment = HorizontalAlignment.Center;
                more.VerticalAlignment = VerticalAlignment.Center;
                more.Margin = cell.Vertical ? new Thickness(0, 1, 0, 5) : new Thickness(1, 0, 5, 0);
                cell.Content.Children.Add(more);
            }
        }
        string names = string.Join(", ", apps.Select(AppName).Distinct().Take(6));
        Tip(cell.Root, occupied
            ? $"Bureau {cell.Id}  ·  {wins.Count} fenêtre{(wins.Count > 1 ? "s" : "")} : {names}\nclic : y aller  ·  molette : bureau suivant / précédent"
            : $"Bureau {cell.Id} (vide)\nclic : y aller  ·  molette : bureau suivant / précédent");
    }

    private void AnimateLength(WsCell cell, double len)
    {
        var prop = _vertical ? MinHeightProperty : MinWidthProperty;
        double target = double.IsNaN(len) ? WsCell.Cross : len;
        if (Math.Abs(target - (double.IsNaN(cell.Length) ? -1 : cell.Length)) < 0.1) return;
        double from = double.IsNaN(cell.Length) ? target : (double)cell.Root.GetValue(prop);
        cell.Length = target;
        if (Motion.Scale <= 0 || double.IsNaN(from)) { cell.Root.BeginAnimation(prop, null); cell.Root.SetValue(prop, target); return; }
        cell.Root.BeginAnimation(prop, new DoubleAnimation(from, target, Motion.Ms(320)) { EasingFunction = Motion.EmphasizedDecel });
    }

    // ------------------------------------------------------------------ bureaux speciaux

    private static string SpecialGlyph(string name) => name switch { "music" => Icons.Music, "chat" => Icons.Forum, "term" => Icons.Terminal, _ => Icons.Layers };

    private static string SpecialLabel(string name) => name switch { "music" => "musique", "chat" => "discussion", "term" => "terminal", "magic" => "magique", _ => name };

    /// <summary>Un bouton par bureau special qui contient des fenetres (ou qui est ouvert) : clic = l'afficher ou le ranger.</summary>
    private void UpdateSpecials(List<AppWindow> wins)
    {
        if (_specialsPill == null) return;
        var wm = _host.Wm;
        string? open = _mon.Special?.Special;
        var groups = new List<(string Name, List<AppWindow> Wins)>();
        if (wm != null)
        {
            foreach (var g in wins.Where(w => w.Managed?.Workspace is { IsSpecial: true }).GroupBy(w => w.Managed!.Workspace!.Special!))
                groups.Add((g.Key, g.ToList()));
            if (open != null && groups.All(g => g.Name != open)) groups.Add((open, new()));
        }
        groups.Sort((x, y) => string.Compare(x.Name, y.Name, StringComparison.OrdinalIgnoreCase));
        string key = (open ?? "") + "#" + string.Join(";", groups.Select(g => g.Name + ":" + string.Join(",", g.Wins.Select(w => w.GroupKey).Distinct())));
        if (key == _specialsKey) return;
        bool wasVisible = _specialsPill.Visibility == Visibility.Visible;
        _specialsKey = key;
        _specials.Children.Clear();
        foreach (var (name, list) in groups)
        {
            bool isOpen = name == open;
            FrameworkElement content;
            var firstApp = list.DistinctBy(w => w.GroupKey).FirstOrDefault();
            var icon = firstApp != null ? WindowApps.Icon(firstApp, 32) : null;
            if (icon != null)
            {
                var img = new Image { Width = 18, Height = 18, Source = icon };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                content = img;
            }
            else content = Kit.Icon(SpecialGlyph(name), 18, isOpen ? "OnPrimary" : "OnSurfaceVariant");
            string n = name;
            var b = Kit.Ghost(content, () => _host.Command("special.toggle " + n), null, 5);
            if (isOpen) b.SetResourceReference(Control.BackgroundProperty, "Primary");
            b.Margin = Along(1, 1);
            string apps = string.Join(", ", list.Select(AppName).Distinct());
            Tip(b, $"Bureau spécial « {SpecialLabel(name)} »{(apps.Length > 0 ? " : " + apps : "")}\nclic : {(isOpen ? "ranger" : "afficher")}");
            _specials.Children.Add(b);
        }
        bool show = groups.Count > 0;
        _specialsPill.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show && !wasVisible) BarAnim.In(_specialsPill);
    }

    // ------------------------------------------------------------------ horloge et etat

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
