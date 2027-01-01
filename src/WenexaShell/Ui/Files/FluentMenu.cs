using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using WenexaShell.Core;

namespace WenexaShell.Ui.Files;

/// <summary>Entree d'un menu (ou separateur, ou titre de section).</summary>
public sealed class MenuEntry
{
    public string? Glyph { get; init; }
    public ImageSource? Image { get; init; }
    public string Label { get; init; } = "";
    public string? Hint { get; init; }
    public Action? Run { get; init; }
    public bool Enabled { get; init; } = true;
    public bool? Checked { get; init; }
    public bool Danger { get; init; }
    public Func<List<MenuEntry>>? Sub { get; init; }
    public bool IsSeparator { get; private init; }
    public bool IsHeader { get; private init; }

    public static MenuEntry Separator => new() { IsSeparator = true };
    public static MenuEntry Header(string text) => new() { Label = text, IsHeader = true, Enabled = false };
}

/// <summary>
/// Menu contextuel moderne (Material 3 / Caelestia) : coins arrondis, icones, raccourcis, sous-menus.
/// Un seul menu (et ses sous-menus) a la fois ; se ferme au clic a cote, a la perte du focus ou avec Echap.
/// </summary>
public static class FluentMenu
{
    private static readonly List<Level> Open = new();
    private static Window? _window;

    public static bool IsOpen => Open.Count > 0;

    private sealed class Level
    {
        public required Popup Popup;
        public required List<(MenuEntry Entry, Border Row)> Rows;
        public int Hot = -1;
        public Level? Child;
        public int ChildOf = -1;
        public System.Windows.Threading.DispatcherTimer? HoverTimer;
    }

    /// <summary>Ouvre le menu au point donne (coordonnees relatives a <paramref name="relativeTo"/>).</summary>
    public static void Show(FrameworkElement relativeTo, Point at, IReadOnlyList<MenuEntry> entries)
    {
        CloseAll();
        var win = Window.GetWindow(relativeTo);
        Attach(win);
        var lvl = Build(entries, 0);
        lvl.Popup.PlacementTarget = relativeTo;
        lvl.Popup.Placement = PlacementMode.Relative;
        lvl.Popup.HorizontalOffset = at.X - 10;
        lvl.Popup.VerticalOffset = at.Y - 10;
        OpenLevel(lvl);
    }

    /// <summary>Ouvre le menu sous un bouton.</summary>
    public static void ShowBelow(FrameworkElement anchor, IReadOnlyList<MenuEntry> entries, bool alignRight = false)
    {
        CloseAll();
        Attach(Window.GetWindow(anchor));
        var lvl = Build(entries, 0);
        lvl.Popup.PlacementTarget = anchor;
        lvl.Popup.Placement = PlacementMode.Bottom;
        lvl.Popup.VerticalOffset = -6;
        lvl.Popup.HorizontalOffset = -10;
        if (alignRight)
        {
            lvl.Popup.Placement = PlacementMode.Custom;
            lvl.Popup.CustomPopupPlacementCallback = (popup, target, _) =>
                [new CustomPopupPlacement(new Point(target.Width - popup.Width + 10, target.Height - 6), PopupPrimaryAxis.Horizontal)];
        }
        OpenLevel(lvl);
    }

    public static void CloseAll()
    {
        foreach (var l in Open.ToArray()) { l.HoverTimer?.Stop(); l.Popup.IsOpen = false; }
        Open.Clear();
    }

    private static void Attach(Window? w)
    {
        if (w == null || ReferenceEquals(w, _window)) return;
        if (_window != null)
        {
            _window.PreviewMouseDown -= OnWindowMouse;
            _window.Deactivated -= OnDeactivated;
            _window.LocationChanged -= OnDeactivated;
        }
        _window = w;
        w.PreviewMouseDown += OnWindowMouse;
        w.Deactivated += OnDeactivated;
        w.LocationChanged += OnDeactivated;
    }

    private static void OnDeactivated(object? s, EventArgs e) => CloseAll();

    private static void OnWindowMouse(object s, MouseButtonEventArgs e)
    {
        if (!IsOpen) return;
        CloseAll();
        e.Handled = e.ChangedButton != MouseButton.Right; // le clic droit rouvre un menu a la nouvelle position
    }

    /// <summary>Clavier (a appeler depuis le PreviewKeyDown de la fenetre). Renvoie true si la touche est consommee.</summary>
    public static bool HandleKey(KeyEventArgs e)
    {
        if (!IsOpen) return false;
        var lvl = Open[^1];
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        switch (key)
        {
            case Key.Escape:
            case Key.Left when Open.Count > 1:
                CloseFrom(lvl);
                return true;
            case Key.Down: Move(lvl, 1); return true;
            case Key.Up: Move(lvl, -1); return true;
            case Key.Right:
                if (lvl.Hot >= 0 && lvl.Rows[lvl.Hot].Entry.Sub != null) OpenSub(lvl, lvl.Hot, focusFirst: true);
                return true;
            case Key.Enter:
            case Key.Space:
                if (lvl.Hot >= 0) Activate(lvl, lvl.Hot);
                return true;
            case Key.Tab:
                return true;
        }
        return false;
    }

    private static void Move(Level lvl, int dir)
    {
        int n = lvl.Rows.Count;
        if (n == 0) return;
        int i = lvl.Hot;
        for (int k = 0; k < n; k++)
        {
            i = (i + dir + n) % n;
            if (i < 0) i = n - 1;
            if (lvl.Rows[i].Entry.Enabled) { SetHot(lvl, i); return; }
        }
    }

    private static void SetHot(Level lvl, int i)
    {
        if (lvl.Hot >= 0 && lvl.Hot < lvl.Rows.Count) Paint(lvl.Rows[lvl.Hot], false);
        lvl.Hot = i;
        if (i >= 0) Paint(lvl.Rows[i], true);
    }

    private static void Paint((MenuEntry Entry, Border Row) r, bool hot)
    {
        if (hot) r.Row.SetResourceReference(Border.BackgroundProperty, r.Entry.Danger ? "SurfaceHighest" : "SurfaceHigh");
        else r.Row.Background = Brushes.Transparent;
    }

    private static void OpenLevel(Level lvl)
    {
        Open.Add(lvl);
        lvl.Popup.IsOpen = true;
        if (lvl.Popup.Child is FrameworkElement root)
        {
            var scale = new ScaleTransform(0.96, 0.96);
            root.RenderTransformOrigin = new Point(0.1, 0);
            root.RenderTransform = scale;
            var ease = Motion.EmphasizedDecel;
            root.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, Kit.Ms(120)));
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.96, 1, Kit.Ms(200)) { EasingFunction = ease });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.96, 1, Kit.Ms(200)) { EasingFunction = ease });
        }
    }

    private static void CloseFrom(Level lvl)
    {
        int idx = Open.IndexOf(lvl);
        if (idx < 0) return;
        for (int i = Open.Count - 1; i >= idx; i--) { Open[i].HoverTimer?.Stop(); Open[i].Popup.IsOpen = false; Open.RemoveAt(i); }
        if (idx > 0) Open[idx - 1].Child = null;
    }

    private static void Activate(Level lvl, int i)
    {
        var e = lvl.Rows[i].Entry;
        if (!e.Enabled) return;
        if (e.Sub != null) { OpenSub(lvl, i, focusFirst: true); return; }
        var run = e.Run;
        CloseAll();
        if (run != null)
            Application.Current.Dispatcher.BeginInvoke(() =>
            {
                try { run(); } catch (Exception ex) { Log.Error("Menu : " + e.Label, ex); }
            }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private static void OpenSub(Level lvl, int i, bool focusFirst)
    {
        if (lvl.Child != null && lvl.ChildOf == i) { if (focusFirst && lvl.Child.Hot < 0) Move(lvl.Child, 1); return; }
        if (lvl.Child != null) CloseFrom(lvl.Child);
        var entries = lvl.Rows[i].Entry.Sub?.Invoke();
        if (entries == null || entries.Count == 0) return;
        var child = Build(entries, Open.IndexOf(lvl) + 1);
        child.Popup.PlacementTarget = lvl.Rows[i].Row;
        child.Popup.Placement = PlacementMode.Right;
        child.Popup.HorizontalOffset = -6;
        child.Popup.VerticalOffset = -16;
        lvl.Child = child;
        lvl.ChildOf = i;
        SetHot(lvl, i);
        OpenLevel(child);
        if (focusFirst) Move(child, 1);
    }

    private static Level Build(IReadOnlyList<MenuEntry> entries, int depth)
    {
        var stack = new StackPanel();
        var rows = new List<(MenuEntry, Border)>();
        var body = new Border
        {
            Child = stack, CornerRadius = new CornerRadius(16), Padding = new Thickness(6), MinWidth = 230, MaxWidth = 420,
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 22, ShadowDepth = 5, Direction = 270, Opacity = 0.32, Color = Colors.Black },
        };
        body.SetResourceReference(Border.BackgroundProperty, "SurfaceContainer");
        body.SetResourceReference(Border.BorderBrushProperty, "SurfaceHigh");
        var host = new Grid { Margin = new Thickness(14), Children = { body } };
        host.SetResourceReference(TextElement.FontFamilyProperty, "UiFont");
        TextOptions.SetTextFormattingMode(host, TextFormattingMode.Display);

        var popup = new Popup { AllowsTransparency = true, StaysOpen = true, Child = host, PopupAnimation = PopupAnimation.None, Focusable = false };
        var lvl = new Level { Popup = popup, Rows = rows };

        bool anyIcon = entries.Any(e => e.Glyph != null || e.Image != null || e.Checked != null);
        foreach (var e in entries)
        {
            if (e.IsSeparator)
            {
                if (stack.Children.Count == 0) continue;
                var sep = new Border { Height = 1, Margin = new Thickness(10, 5, 10, 5) };
                sep.SetResourceReference(Border.BackgroundProperty, "SurfaceHighest");
                stack.Children.Add(sep);
                continue;
            }
            if (e.IsHeader)
            {
                var h = Kit.Text(e.Label, 11.5, "Primary", FontWeights.SemiBold);
                h.Margin = new Thickness(12, 6, 12, 4);
                stack.Children.Add(h);
                continue;
            }
            var g = new Grid();
            if (anyIcon) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            string fg = e.Danger ? "Error" : "OnSurface";
            if (anyIcon)
            {
                FrameworkElement? ic = null;
                if (e.Image != null) ic = new Image { Source = e.Image, Width = 18, Height = 18 };
                else if (e.Glyph != null) ic = Kit.Icon(e.Glyph, 18, e.Danger ? "Error" : "OnSurfaceVariant");
                else if (e.Checked == true) ic = Kit.Icon(Icons.Check, 18, "Primary");
                if (ic != null) { ic.HorizontalAlignment = HorizontalAlignment.Left; g.Children.Add(ic); }
            }
            var label = Kit.Text(e.Label, 13.5, fg);
            label.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(label, anyIcon ? 1 : 0);
            g.Children.Add(label);
            FrameworkElement? right = null;
            if (e.Sub != null) right = Kit.Icon("\ue5cc", 18, "OnSurfaceVariant");
            else if (e.Checked == true && (e.Glyph != null || e.Image != null)) right = Kit.Icon(Icons.Check, 18, "Primary");
            else if (e.Hint != null) { var t = Kit.Text(e.Hint, 12, "OnSurfaceVariant"); t.VerticalAlignment = VerticalAlignment.Center; right = t; }
            if (right != null)
            {
                right.Margin = new Thickness(18, 0, 0, 0);
                Grid.SetColumn(right, anyIcon ? 2 : 1);
                g.Children.Add(right);
            }
            var row = new Border { Child = g, CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 7, 12, 7), Background = Brushes.Transparent, Cursor = e.Enabled ? Cursors.Hand : Cursors.Arrow };
            if (!e.Enabled) row.Opacity = 0.42;
            int index = rows.Count;
            rows.Add((e, row));
            row.MouseEnter += (_, _) =>
            {
                if (!e.Enabled) return;
                SetHot(lvl, index);
                lvl.HoverTimer?.Stop();
                if (e.Sub != null || lvl.Child != null)
                {
                    lvl.HoverTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(e.Sub != null ? 160 : 260) };
                    lvl.HoverTimer.Tick += (_, _) =>
                    {
                        lvl.HoverTimer?.Stop();
                        if (lvl.Hot != index || !Open.Contains(lvl)) return;
                        if (e.Sub != null) OpenSub(lvl, index, focusFirst: false);
                        else if (lvl.Child != null) CloseFrom(lvl.Child);
                    };
                    lvl.HoverTimer.Start();
                }
            };
            row.MouseLeave += (_, _) => { if (lvl.Hot == index && lvl.Child == null) SetHot(lvl, -1); };
            row.MouseLeftButtonUp += (_, ev) => { ev.Handled = true; Activate(lvl, index); };
            row.MouseRightButtonUp += (_, ev) => { ev.Handled = true; if (e.Sub == null) Activate(lvl, index); };
            stack.Children.Add(row);
        }
        return lvl;
    }
}
