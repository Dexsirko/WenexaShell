using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using WenexaShell.Core;
using WenexaShell.Services;
using WenexaShell.Wm;

namespace WenexaShell.Ui;

/// <summary>Courbe de Bezier cubique facon CSS (cubic-bezier(x1, y1, x2, y2)) pour les animations Material 3.</summary>
public sealed class NotificationEase : IEasingFunction
{
    private readonly double _x1, _y1, _x2, _y2;

    public NotificationEase(double x1, double y1, double x2, double y2) { _x1 = x1; _y1 = y1; _x2 = x2; _y2 = y2; }

    /// <summary>Emphasized decelerate (entrees).</summary>
    public static NotificationEase Decelerate { get; } = new(0.05, 0.7, 0.1, 1);
    /// <summary>Emphasized accelerate (sorties).</summary>
    public static NotificationEase Accelerate { get; } = new(0.3, 0, 0.8, 0.15);
    /// <summary>Standard (deplacements).</summary>
    public static NotificationEase Standard { get; } = new(0.2, 0, 0, 1);

    public double Ease(double t)
    {
        if (t <= 0) return 0;
        if (t >= 1) return 1;
        return Curve(SolveX(t), _y1, _y2);
    }

    private static double Curve(double u, double a, double b) => 3 * a * u * (1 - u) * (1 - u) + 3 * b * u * u * (1 - u) + u * u * u;
    private static double Slope(double u, double a, double b) => 3 * a * (1 - u) * (1 - u) + 6 * (b - a) * u * (1 - u) + 3 * (1 - b) * u * u;

    private double SolveX(double x)
    {
        double u = x;
        for (int i = 0; i < 8; i++)
        {
            double err = Curve(u, _x1, _x2) - x;
            if (Math.Abs(err) < 1e-5) return u;
            double d = Slope(u, _x1, _x2);
            if (Math.Abs(d) < 1e-6) break;
            u -= err / d;
        }
        double lo = 0, hi = 1;
        u = x;
        for (int i = 0; i < 30; i++)
        {
            double v = Curve(u, _x1, _x2);
            if (Math.Abs(v - x) < 1e-5) break;
            if (v < x) lo = u; else hi = u;
            u = (lo + hi) / 2;
        }
        return u;
    }
}

/// <summary>Briques communes aux bulles et au centre de notifications.</summary>
internal static class NotificationVisuals
{
    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

    public static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        if (d.TotalSeconds < 60) return "à l'instant";
        if (d.TotalMinutes < 60) return $"il y a {(int)d.TotalMinutes} min";
        if (d.TotalHours < 24 && t.Date == DateTime.Today) return $"il y a {(int)d.TotalHours} h";
        if (t.Date == DateTime.Today.AddDays(-1)) return "hier";
        return t.ToString("d MMM", Fr);
    }

    public static ImageSource? AppImage(ShellNotification n)
    {
        if (string.IsNullOrWhiteSpace(n.AppId)) return null;
        try { return IconPacks.Find(n.AppName, null, n.AppId, null, 64) ?? ShellIcons.ForApp(n.AppId, 64); } catch { return null; }
    }

    /// <summary>Icone de l'appli (ou image du toast), arrondie ; a defaut un glyphe dans un cercle.</summary>
    public static FrameworkElement Icon(ShellNotification n, double size, bool preferAppIcon = false)
    {
        var app = AppImage(n);
        var main = preferAppIcon ? app ?? n.Image : n.Image ?? app;
        double radius = Math.Min(size / 2, Math.Max(6, App.Config.Appearance.Rounding * size / 70));
        if (main == null)
        {
            var circle = new Pill { Width = size, Height = size };
            circle.SetResourceReference(Border.BackgroundProperty, "PrimaryContainer");
            var g = Kit.Icon(n.Glyph ?? Icons.Bell, size * 0.55, "OnPrimaryContainer");
            g.HorizontalAlignment = HorizontalAlignment.Center;
            g.VerticalAlignment = VerticalAlignment.Center;
            circle.Child = g;
            return circle;
        }
        var img = new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(ReferenceEquals(main, app) ? radius * 0.6 : radius),
            Background = new ImageBrush(main) { Stretch = Stretch.UniformToFill },
        };
        if (preferAppIcon || app == null || ReferenceEquals(main, app)) return img;
        // image du toast (avatar...) : petit badge de l'appli dans le coin, comme Caelestia
        var grid = new Grid { Width = size, Height = size };
        grid.Children.Add(img);
        double bs = Math.Round(size * 0.42);
        var badge = new Border
        {
            Width = bs + 4, Height = bs + 4, CornerRadius = new CornerRadius((bs + 4) / 2), Padding = new Thickness(2),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -4, -4),
            Child = new Border { CornerRadius = new CornerRadius(bs / 2), Background = new ImageBrush(app) { Stretch = Stretch.Uniform } },
        };
        badge.SetResourceReference(Border.BackgroundProperty, "Surface");
        grid.Children.Add(badge);
        return grid;
    }

    public static TextBlock Lines(string text, double size, string brush, int maxLines, FontWeight? weight = null)
    {
        var t = Kit.Text(text, size, brush, weight);
        t.TextWrapping = TextWrapping.Wrap;
        t.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        t.LineHeight = Math.Round(size * 1.38);
        t.MaxHeight = t.LineHeight * maxLines + 0.5;
        return t;
    }

    public static Button CloseButton(Action onClick, string tip = "Fermer")
    {
        var b = Kit.Ghost(Kit.Icon(Icons.Close, 16, "OnSurfaceVariant"), onClick, tip, 3);
        b.VerticalAlignment = VerticalAlignment.Top;
        return b;
    }
}

/// <summary>
/// Bulles de notification facon Caelestia : en haut a droite, sous le cadre, empilees.
/// Fenetre transparente qui ne prend pas le focus ; les zones vides laissent passer les clics.
/// </summary>
public sealed class NotificationPopups : ShellWindow
{
    private const double CardWidth = 380, Pad = 12, Gap = 10;
    private const int MaxVisible = 4;
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(6);

    private readonly NotificationFeed _feed;
    private readonly Canvas _canvas = new() { ClipToBounds = false };
    private readonly List<Card> _cards = new();
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(30) };
    private MonitorState? _monitor;
    private bool _suppressed;

    private sealed class Card
    {
        public required ShellNotification Notification { get; init; }
        public required Border Root { get; init; }
        public required TranslateTransform Slide { get; init; }
        public required TextBlock When { get; init; }
        public required DispatcherTimer Timer { get; init; }
        public bool Leaving { get; set; }
        public bool Placed { get; set; }
    }

    /// <summary>Vrai quand une appli plein ecran a le focus : aucune bulle (elles restent dans l'historique).</summary>
    public bool Suppressed
    {
        get => _suppressed;
        set
        {
            if (_suppressed == value) return;
            _suppressed = value;
            if (value) RemoveAll(animated: false);
        }
    }

    public NotificationPopups(NotificationFeed feed)
    {
        _feed = feed;
        Title = "WenexaShell notifications";
        Content = _canvas;
        _clock.Tick += (_, _) => { foreach (var c in _cards) c.When.Text = NotificationVisuals.Ago(c.Notification.Time); };
        _feed.Arrived += OnArrived;
        _feed.HistoryChanged += () =>
        {
            foreach (var c in _cards.ToList())
                if (!c.Leaving && !_feed.History.Any(h => h.Id == c.Notification.Id)) Remove(c, animated: true);
        };
        _feed.DoNotDisturbChanged += on => { if (on) RemoveAll(animated: true); };
    }

    /// <summary>Choisit l'ecran des bulles (a rappeler si la configuration ou les ecrans changent).</summary>
    public void Place(MonitorState mon)
    {
        _monitor = mon;
        if (IsVisible) Reposition();
    }

    private void Reposition()
    {
        var mon = _monitor ?? CursorMonitor();
        if (mon == null) return;
        var (_, content) = ShellLayout.Compute(App.Config, mon.Bounds, mon.Scale);
        int w = (int)Math.Round((CardWidth + 2 * Pad) * mon.Scale);
        int h = Math.Max(1, content.Height);
        PlacePx(new Native.RECT(content.Right - w, content.Top, content.Right, content.Top + h));
    }

    private static MonitorState? CursorMonitor()
    {
        try
        {
            var all = Native.Monitors();
            if (all.Count == 0) return null;
            Native.GetCursorPos(out var p);
            var m = all.FirstOrDefault(x => x.Bounds.Contains(p.X, p.Y));
            if (m.Handle == IntPtr.Zero) m = all[0];
            return new MonitorState { Handle = m.Handle, Bounds = m.Bounds, Device = m.Device, Scale = Native.MonitorScale(m.Handle) };
        }
        catch { return null; }
    }

    // ---------------------------------------------------------------- cartes

    private void OnArrived(ShellNotification n)
    {
        if (_suppressed || _feed.DoNotDisturb) return;
        try
        {
            if (!IsVisible)
            {
                Reposition();
                Show();
                Reposition();
                RaiseTop();
                _clock.Start();
            }
            var card = Build(n);
            _canvas.Children.Add(card.Root);
            Canvas.SetLeft(card.Root, Pad);
            _cards.Insert(0, card);
            var alive = _cards.Where(c => !c.Leaving).ToList();
            for (int i = MaxVisible; i < alive.Count; i++) Remove(alive[i], animated: true, reflow: false);
            Reflow();

            double dist = CardWidth + 2 * Pad;
            card.Slide.X = dist;
            card.Root.Opacity = 0;
            card.Slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(dist, 0, Kit.Ms(400)) { EasingFunction = NotificationEase.Decelerate });
            card.Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Kit.Ms(220)) { EasingFunction = NotificationEase.Standard });
            card.Timer.Start();
        }
        catch (Exception ex) { Log.Error("Bulle de notification", ex); }
    }

    private Card Build(ShellNotification n)
    {
        double r = Math.Clamp(App.Config.Appearance.Rounding, 8, 28);
        var slide = new TranslateTransform();
        var root = new Border
        {
            Width = CardWidth, CornerRadius = new CornerRadius(r), Padding = new Thickness(14, 12, 10, 14), Cursor = Cursors.Hand,
            BorderThickness = new Thickness(1), RenderTransform = slide,
        };
        root.SetResourceReference(Border.BackgroundProperty, "Surface");
        root.SetResourceReference(Border.BorderBrushProperty, "SurfaceHigh");

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var icon = NotificationVisuals.Icon(n, 40);
        icon.Margin = new Thickness(0, 2, 12, 0);
        icon.VerticalAlignment = VerticalAlignment.Top;
        grid.Children.Add(icon);

        var text = new StackPanel();
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        var head = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 2) };
        Card? self = null;
        bool closing = false;
        var close = NotificationVisuals.CloseButton(() => { closing = true; if (self != null) { Remove(self, animated: true); _feed.Dismiss(n.Id); } });
        close.Opacity = 0;
        close.Margin = new Thickness(4, -4, 0, -6);
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        var when = Kit.Text(NotificationVisuals.Ago(n.Time), 12, "OnSurfaceVariant");
        when.VerticalAlignment = VerticalAlignment.Center;
        var dot = Kit.Text(" • ", 12, "OnSurfaceVariant");
        dot.VerticalAlignment = VerticalAlignment.Center;
        var appName = Kit.Text(n.AppName, 12, "OnSurfaceVariant", FontWeights.Medium);
        appName.VerticalAlignment = VerticalAlignment.Center;
        var meta = new StackPanel { Orientation = Orientation.Horizontal };
        meta.Children.Add(appName);
        meta.Children.Add(dot);
        meta.Children.Add(when);
        head.Children.Add(meta);
        text.Children.Add(head);

        if (n.Title.Length > 0) text.Children.Add(NotificationVisuals.Lines(n.Title, 14, "OnSurface", 2, FontWeights.SemiBold));
        if (n.Body.Length > 0)
        {
            var body = NotificationVisuals.Lines(n.Body, 13, "OnSurfaceVariant", 3);
            body.Margin = new Thickness(0, 2, 4, 0);
            text.Children.Add(body);
        }
        root.Child = grid;

        var timer = new DispatcherTimer { Interval = Lifetime };
        var card = new Card { Notification = n, Root = root, Slide = slide, When = when, Timer = timer };
        self = card;
        timer.Tick += (_, _) => { timer.Stop(); Remove(card, animated: true); };
        root.MouseEnter += (_, _) =>
        {
            timer.Stop();
            close.BeginAnimation(OpacityProperty, new DoubleAnimation(1, Kit.Ms(120)));
            root.SetResourceReference(Border.BorderBrushProperty, "Outline");
        };
        root.MouseLeave += (_, _) =>
        {
            if (!card.Leaving) { timer.Interval = TimeSpan.FromSeconds(3); timer.Start(); }
            close.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Kit.Ms(160)));
            root.SetResourceReference(Border.BorderBrushProperty, "SurfaceHigh");
        };
        root.MouseLeftButtonUp += (_, e) =>
        {
            if (closing || card.Leaving) return;
            e.Handled = true;
            Remove(card, animated: true);
            NotificationFeed.OpenApp(n);
            _feed.Dismiss(n.Id);
        };
        root.MouseRightButtonUp += (_, e) => { e.Handled = true; Remove(card, animated: true); };
        return card;
    }

    /// <summary>Place les cartes de haut en bas ; celles qui bougent glissent jusqu'a leur nouvelle place.</summary>
    private void Reflow()
    {
        double y = Pad;
        foreach (var c in _cards)
        {
            if (c.Leaving) continue;
            c.Root.Measure(new Size(CardWidth, double.PositiveInfinity));
            if (!c.Placed)
            {
                c.Placed = true;
                c.Root.BeginAnimation(Canvas.TopProperty, null);
                Canvas.SetTop(c.Root, y);
            }
            else
            {
                c.Root.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(y, Kit.Ms(380)) { EasingFunction = NotificationEase.Standard });
            }
            y += c.Root.DesiredSize.Height + Gap;
        }
    }

    private void Remove(Card card, bool animated, bool reflow = true)
    {
        if (card.Leaving) return;
        card.Leaving = true;
        card.Timer.Stop();
        card.Root.IsHitTestVisible = false;
        if (!animated) { DropCard(card); if (reflow) Reflow(); return; }
        var a = new DoubleAnimation(CardWidth + 2 * Pad, Kit.Ms(250)) { EasingFunction = NotificationEase.Accelerate };
        a.Completed += (_, _) => DropCard(card);
        card.Slide.BeginAnimation(TranslateTransform.XProperty, a);
        card.Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Kit.Ms(250)) { EasingFunction = NotificationEase.Accelerate });
        if (reflow) Reflow();
    }

    private void DropCard(Card card)
    {
        _canvas.Children.Remove(card.Root);
        _cards.Remove(card);
        if (_cards.Count == 0 && IsVisible) { _clock.Stop(); Hide(); }
    }

    private void RemoveAll(bool animated)
    {
        foreach (var c in _cards.ToList()) Remove(c, animated, reflow: false);
    }
}

/// <summary>Centre de notifications : historique groupe par appli, qui sort du bord droit.</summary>
public sealed class NotificationCenter : PanelWindow
{
    private readonly NotificationFeed _feed;
    private readonly Grid _root = new();
    private readonly StackPanel _list = new();
    private readonly ScrollViewer _scroll;
    private readonly StackPanel _empty = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _empty2 = Kit.Text("", 12, "OnSurfaceVariant");
    private readonly TextBlock _count = Kit.Text("", 12, "OnSurfaceVariant");
    private readonly TextBlock _dndIcon = Kit.Icon(Icons.Bell, 20);
    private readonly Button _clear;
    private readonly Dictionary<string, bool> _expanded = new(StringComparer.OrdinalIgnoreCase);
    private bool _rebuildQueued;

    protected override Size PanelSize
    {
        get
        {
            double h = 660;
            if (Monitor is { } m)
            {
                var (_, content) = ShellLayout.Compute(App.Config, m.Bounds, m.Scale);
                double r = App.Config.Border.Enabled ? App.Config.Appearance.Rounding : 0;
                h = Math.Clamp(content.Height / m.Scale - 2 * r - 60, 360, 760);
            }
            return new Size(400, h);
        }
    }

    public NotificationCenter(NotificationFeed feed) : base("right")
    {
        _feed = feed;
        Title = "WenexaShell notifications";
        Body.Padding = new Thickness(18, 16, 16, 16);
        _scroll = new ScrollViewer
        {
            Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            PanningMode = PanningMode.VerticalOnly,
        };
        _clear = Buttons.Filled(Icons.Delete, "Tout effacer", () => AnimateClear(), primary: false);
        _clear.Margin = new Thickness(0);
        Body.Child = Build();
        _feed.HistoryChanged += QueueRebuild;
        _feed.DoNotDisturbChanged += _ => UpdateDnd();
    }

    private UIElement Build()
    {
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(_clear, Dock.Right);
        head.Children.Add(_clear);
        var dnd = Kit.Ghost(_dndIcon, () => _feed.DoNotDisturb = !_feed.DoNotDisturb, "Ne pas déranger", 7);
        dnd.Margin = new Thickness(0, 0, 6, 0);
        DockPanel.SetDock(dnd, Dock.Right);
        head.Children.Add(dnd);
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(Kit.Text("Notifications", 18, "OnSurface", FontWeights.Medium));
        titles.Children.Add(_count);
        head.Children.Add(titles);
        _root.Children.Add(head);

        Grid.SetRow(_scroll, 1);
        _root.Children.Add(_scroll);

        var bell = Kit.Icon(Icons.Bell, 56, "OnSurfaceVariant");
        bell.HorizontalAlignment = HorizontalAlignment.Center;
        bell.Opacity = 0.55;
        var label = Kit.Text("Aucune notification", 15, "OnSurfaceVariant", FontWeights.Medium);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.Margin = new Thickness(0, 10, 0, 0);
        _empty2.HorizontalAlignment = HorizontalAlignment.Center;
        _empty2.TextAlignment = TextAlignment.Center;
        _empty2.TextWrapping = TextWrapping.Wrap;
        _empty2.Margin = new Thickness(20, 6, 20, 0);
        _empty.Children.Add(bell);
        _empty.Children.Add(label);
        _empty.Children.Add(_empty2);
        Grid.SetRow(_empty, 1);
        _root.Children.Add(_empty);
        UpdateDnd();
        return _root;
    }

    protected override void OnOpening()
    {
        var size = PanelSize;
        _root.Width = size.Width - Body.Padding.Left - Body.Padding.Right;
        _root.Height = size.Height - Body.Padding.Top - Body.Padding.Bottom;
        Rebuild(animate: true);
    }

    private void QueueRebuild()
    {
        if (!IsOpen || _rebuildQueued) return;
        _rebuildQueued = true;
        Dispatcher.BeginInvoke(() => { _rebuildQueued = false; if (IsOpen) Rebuild(animate: false); }, DispatcherPriority.Background);
    }

    private void UpdateDnd()
    {
        _dndIcon.Text = _feed.DoNotDisturb ? Icons.BellOff : Icons.Bell;
        _dndIcon.SetResourceReference(TextBlock.ForegroundProperty, _feed.DoNotDisturb ? "Primary" : "OnSurface");
    }

    private void Rebuild(bool animate)
    {
        _list.Children.Clear();
        var history = _feed.History;
        int total = history.Count;
        _count.Text = total switch { 0 => "Rien de nouveau", 1 => "1 notification", _ => $"{total} notifications" };
        _clear.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;
        _empty.Visibility = total == 0 ? Visibility.Visible : Visibility.Collapsed;
        _empty2.Text = _feed.Available ? "" : "Les notifications de Windows ne peuvent pas être lues pour le moment.";
        _empty2.Visibility = _feed.Available ? Visibility.Collapsed : Visibility.Visible;

        var groups = history.GroupBy(n => n.AppId ?? "shell:" + n.AppName, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Max(n => n.Time)).ToList();
        int i = 0;
        foreach (var g in groups)
        {
            var el = Group(g.Key, g.OrderByDescending(n => n.Time).ToList());
            _list.Children.Add(el);
            if (animate) Enter(el, i++);
        }
    }

    private static void Enter(FrameworkElement el, int index)
    {
        var move = new TranslateTransform(0, 16);
        el.RenderTransform = move;
        el.Opacity = 0;
        var begin = TimeSpan.FromMilliseconds(Math.Min(index, 8) * 35 * App.Config.Appearance.AnimationScale);
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(16, 0, Kit.Ms(420)) { BeginTime = begin, EasingFunction = NotificationEase.Decelerate });
        el.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Kit.Ms(260)) { BeginTime = begin, EasingFunction = NotificationEase.Standard });
    }

    private FrameworkElement Group(string key, List<ShellNotification> items)
    {
        var first = items[0];
        bool expanded = items.Count > 1 && _expanded.TryGetValue(key, out var e) && e;
        double r = Math.Clamp(App.Config.Appearance.Rounding * 0.8, 8, 22);

        var box = new Border { CornerRadius = new CornerRadius(r), Padding = new Thickness(12, 10, 8, 8), Margin = new Thickness(0, 0, 0, 8) };
        box.SetResourceReference(Border.BackgroundProperty, "SurfaceContainer");
        var stack = new StackPanel();
        box.Child = stack;

        // en-tete du groupe
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 4), Background = Brushes.Transparent };
        var clearGroup = NotificationVisuals.CloseButton(() => Fade(box, () => { foreach (var n in items) _feed.Dismiss(n.Id); }), "Effacer ce groupe");
        clearGroup.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(clearGroup, Dock.Right);
        head.Children.Add(clearGroup);
        if (items.Count > 1)
        {
            var chevron = Kit.Icon(expanded ? Icons.Up : Icons.Down, 20, "OnSurfaceVariant");
            var toggle = Kit.Ghost(chevron, () => { _expanded[key] = !expanded; Rebuild(animate: false); }, expanded ? "Réduire" : "Développer", 3);
            toggle.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(toggle, Dock.Right);
            head.Children.Add(toggle);
        }
        var icon = NotificationVisuals.Icon(first, 26, preferAppIcon: true);
        icon.Margin = new Thickness(0, 0, 10, 0);
        icon.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(icon, Dock.Left);
        head.Children.Add(icon);
        var name = Kit.Text(first.AppName, 13, "OnSurface", FontWeights.SemiBold);
        name.VerticalAlignment = VerticalAlignment.Center;
        var names = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(name);
        if (items.Count > 1)
        {
            var count = new Pill { Padding = new Thickness(7, 1, 7, 1), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            count.SetResourceReference(Border.BackgroundProperty, "PrimaryContainer");
            count.Child = Kit.Text(items.Count.ToString(CultureInfo.InvariantCulture), 11, "OnPrimaryContainer", FontWeights.SemiBold);
            names.Children.Add(count);
        }
        head.Children.Add(names);
        stack.Children.Add(head);

        foreach (var n in expanded ? items : items.Take(1)) stack.Children.Add(Item(n));
        if (!expanded && items.Count > 1)
        {
            var more = Kit.Text(items.Count == 2 ? "+1 autre" : $"+{items.Count - 1} autres", 12, "Primary", FontWeights.Medium);
            more.Margin = new Thickness(8, 2, 0, 2);
            more.Cursor = Cursors.Hand;
            more.MouseLeftButtonUp += (_, ev) => { ev.Handled = true; _expanded[key] = true; Rebuild(animate: false); };
            stack.Children.Add(more);
        }
        return box;
    }

    private FrameworkElement Item(ShellNotification n)
    {
        var row = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(8, 6, 4, 6), Cursor = Cursors.Hand, Background = Brushes.Transparent };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Child = grid;

        if (n.Image != null)
        {
            var img = new Border
            {
                Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Margin = new Thickness(0, 2, 10, 0), VerticalAlignment = VerticalAlignment.Top,
                Background = new ImageBrush(n.Image) { Stretch = Stretch.UniformToFill },
            };
            grid.Children.Add(img);
        }

        var text = new StackPanel();
        Grid.SetColumn(text, 1);
        if (n.Title.Length > 0) text.Children.Add(NotificationVisuals.Lines(n.Title, 13, "OnSurface", 2, FontWeights.SemiBold));
        if (n.Body.Length > 0)
        {
            var body = NotificationVisuals.Lines(n.Body, 12.5, "OnSurfaceVariant", 4);
            body.Margin = new Thickness(0, 1, 0, 0);
            text.Children.Add(body);
        }
        grid.Children.Add(text);

        var side = new Grid { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
        Grid.SetColumn(side, 2);
        var when = Kit.Text(NotificationVisuals.Ago(n.Time), 11, "OnSurfaceVariant");
        when.HorizontalAlignment = HorizontalAlignment.Right;
        when.Margin = new Thickness(0, 2, 4, 0);
        bool closing = false;
        var close = NotificationVisuals.CloseButton(() => { closing = true; Fade(row, () => _feed.Dismiss(n.Id)); });
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Visibility = Visibility.Hidden;
        side.Children.Add(when);
        side.Children.Add(close);
        grid.Children.Add(side);

        row.MouseEnter += (_, _) => { row.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh"); when.Visibility = Visibility.Hidden; close.Visibility = Visibility.Visible; };
        row.MouseLeave += (_, _) => { row.Background = Brushes.Transparent; when.Visibility = Visibility.Visible; close.Visibility = Visibility.Hidden; };
        row.MouseLeftButtonUp += (_, e) =>
        {
            if (closing) return;
            e.Handled = true;
            Close(animated: true);
            NotificationFeed.OpenApp(n);
            _feed.Dismiss(n.Id);
        };
        return row;
    }

    /// <summary>Fait glisser et disparaitre un element, puis lance l'action.</summary>
    private static void Fade(FrameworkElement el, Action done)
    {
        el.IsHitTestVisible = false;
        var move = new TranslateTransform();
        el.RenderTransform = move;
        var a = new DoubleAnimation(0, 60, Kit.Ms(200)) { EasingFunction = NotificationEase.Accelerate };
        bool fired = false;
        a.Completed += (_, _) => { if (!fired) { fired = true; done(); } };
        move.BeginAnimation(TranslateTransform.XProperty, a);
        el.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Kit.Ms(200)));
    }

    private void AnimateClear()
    {
        if (_list.Children.Count == 0) { _feed.Clear(); return; }
        int i = 0;
        var items = _list.Children.OfType<FrameworkElement>().ToList();
        foreach (var el in items)
        {
            el.IsHitTestVisible = false;
            var move = new TranslateTransform();
            el.RenderTransform = move;
            var begin = TimeSpan.FromMilliseconds(Math.Min(i, 8) * 30 * App.Config.Appearance.AnimationScale);
            var a = new DoubleAnimation(0, 80, Kit.Ms(220)) { BeginTime = begin, EasingFunction = NotificationEase.Accelerate };
            if (++i == items.Count) a.Completed += (_, _) => _feed.Clear();
            move.BeginAnimation(TranslateTransform.XProperty, a);
            el.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Kit.Ms(220)) { BeginTime = begin });
        }
    }
}
