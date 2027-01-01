using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using WenexaShell.Core;
using WenexaShell.Services;

namespace WenexaShell.Ui;

/// <summary>
/// Zone de notification de la barre (comme dans Caelestia) : icones des applis en arriere-plan, repliable par un chevron.
/// Les clics sont transmis a l'appli exactement comme le ferait la barre des taches (menus compris).
/// </summary>
public sealed class TrayStrip : StackPanel
{
    private readonly bool _vertical;
    private readonly string _position;
    private readonly StackPanel _items = new();
    private readonly Border _clip = new() { ClipToBounds = true };
    private readonly Button _chevron;
    private readonly TextBlock _chevronIcon;
    private readonly TextBlock _count = Kit.Text("", 10, "OnSurfaceVariant", FontWeights.SemiBold);
    private readonly Dictionary<string, (Border Box, Image Img, TrayIcon Icon, int Rev)> _shown = new();
    private readonly DispatcherTimer _prune = new() { Interval = TimeSpan.FromSeconds(5) };
    private static bool? _expanded;
    /// <summary>Replie : seules les premieres icones restent (celles que Windows affiche d'habitude passent devant).</summary>
    private const int CompactCount = 4;
    private const double ItemLength = 32; // 30 + marges
    private int _animToken;

    /// <summary>Icones cachees : volume, reseau, batterie... (la barre a deja les siens).</summary>
    private static readonly HashSet<Guid> SystemIcons =
    [
        new("7820ae73-23e3-4229-82c1-e41cb67d5b9c"), new("7820ae74-23e3-4229-82c1-e41cb67d5b9c"), new("7820ae75-23e3-4229-82c1-e41cb67d5b9c"),
        new("7820ae77-23e3-4229-82c1-e41cb67d5b9c"), new("7820ae82-23e3-4229-82c1-e41cb67d5b9c"), new("7820ae83-23e3-4229-82c1-e41cb67d5b9c"),
    ];

    public TrayStrip(bool vertical, string position)
    {
        _vertical = vertical;
        _position = position.ToLowerInvariant();
        Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        _items.Orientation = Orientation;
        _clip.Child = _items;

        _chevronIcon = Kit.Icon(Icons.Up, 18, "OnSurfaceVariant");
        _chevronIcon.RenderTransformOrigin = new Point(0.5, 0.5);
        _chevronIcon.RenderTransform = new RotateTransform(0);
        var chev = new Grid();
        chev.Children.Add(_chevronIcon);
        _count.HorizontalAlignment = HorizontalAlignment.Right;
        _count.VerticalAlignment = VerticalAlignment.Bottom;
        _count.Margin = new Thickness(0, 0, -4, -4);
        _count.TextTrimming = TextTrimming.None;
        chev.Children.Add(_count);
        _chevron = Kit.Ghost(chev, Toggle, null, 4);
        _chevron.Margin = vertical ? new Thickness(0, 2, 0, 2) : new Thickness(2, 0, 2, 0);

        // l'ordre suit la direction d'ouverture : les icones se deplient en s'eloignant du bout de la barre
        Children.Add(_clip);
        Children.Add(_chevron);

        _expanded ??= LoadExpanded();
        ApplyExpanded(false);

        TrayHost.Changed += Refresh;
        _prune.Tick += (_, _) => { TrayHost.Prune(); UpdateRects(); };
        Loaded += (_, _) => { _prune.Start(); Refresh(); };
        Unloaded += (_, _) => _prune.Stop();
        LayoutUpdated += (_, _) => { if (_rectsDirty) { _rectsDirty = false; UpdateRects(); } };
        Refresh();
    }

    private bool _rectsDirty = true;

    /// <summary>A appeler quand la barre est fermee ou reconstruite.</summary>
    public void Detach()
    {
        TrayHost.Changed -= Refresh;
        _prune.Stop();
    }

    private static bool Visible(TrayIcon i) => !i.Hidden && i.Image != null && !SystemIcons.Contains(i.Guid) && i.Pid != (uint)Environment.ProcessId;

    private void Refresh()
    {
        var promoted = Promoted();
        // icones "toujours affichees" dans les parametres de Windows d'abord, puis l'ordre d'arrivee
        var icons = TrayHost.Snapshot().Where(Visible)
            .OrderBy(i => i.ExePath != null && promoted.Contains(Path.GetFileName(i.ExePath)) ? 0 : 1).ToList();
        var ids = icons.Select(i => i.Id).ToHashSet();
        foreach (var id in _shown.Keys.Where(k => !ids.Contains(k)).ToList())
        {
            var box = _shown[id].Box;
            _shown.Remove(id);
            BarAnim.Out(_items, box);
        }
        int index = 0;
        foreach (var ic in icons)
        {
            if (_shown.TryGetValue(ic.Id, out var s))
            {
                if (s.Rev != ic.Revision)
                {
                    s.Img.Source = ic.Image;
                    s.Box.ToolTip = TipOf(ic);
                    _shown[ic.Id] = (s.Box, s.Img, ic, ic.Revision);
                }
                else if (!ReferenceEquals(s.Icon, ic)) _shown[ic.Id] = (s.Box, s.Img, ic, s.Rev);
            }
            else
            {
                var (box, img) = Create(ic);
                _shown[ic.Id] = (box, img, ic, ic.Revision);
                int at = BarAnim.LiveIndex(_items, index);
                _items.Children.Insert(at, box);
                BarAnim.In(box);
            }
            index++;
        }
        int n = _shown.Count, hidden = Math.Max(0, n - CompactCount);
        _count.Text = _expanded == true || hidden == 0 ? "" : "+" + hidden;
        _chevron.Visibility = n > CompactCount ? Visibility.Visible : Visibility.Collapsed;
        Tip(_chevron, _expanded == true ? "Replier la zone de notification" : $"Afficher toute la zone de notification ({hidden} de plus)");
        if (_expanded != true) SetClip(CompactLength(), true);
        Visibility = n == 0 && TrayHost.Running ? Visibility.Collapsed : Visibility.Visible;
        if (!TrayHost.Running) Visibility = Visibility.Collapsed;
        _rectsDirty = true;
    }

    private void Tip(FrameworkElement e, string tip)
    {
        e.ToolTip = tip;
        ToolTipService.SetPlacement(e, _position switch { "right" => PlacementMode.Left, "top" => PlacementMode.Bottom, "bottom" => PlacementMode.Top, _ => PlacementMode.Right });
    }

    private double CompactLength() => ItemLength * Math.Min(_shown.Count, CompactCount);

    private double _clipTarget = double.NaN;

    /// <summary>Taille visible de la bande (le long de la barre), animee.</summary>
    private void SetClip(double target, bool animate)
    {
        if (!double.IsNaN(_clipTarget) && Math.Abs(_clipTarget - target) < 0.5) return;
        var prop = _vertical ? MaxHeightProperty : MaxWidthProperty;
        double cur = _vertical ? _clip.ActualHeight : _clip.ActualWidth;
        _clipTarget = target;
        int token = ++_animToken;
        if (!animate || Motion.Scale <= 0 || double.IsInfinity(target) && cur <= 0)
        {
            _clip.BeginAnimation(prop, null);
            _clip.SetValue(prop, target);
            return;
        }
        bool grow = target > cur;
        double to = target;
        if (double.IsInfinity(target))
        {
            _items.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            to = _vertical ? _items.DesiredSize.Height : _items.DesiredSize.Width;
        }
        var anim = new DoubleAnimation(cur, to, Motion.Ms(grow ? 420 : 280)) { EasingFunction = grow ? Motion.EmphasizedDecel : Motion.EmphasizedAccel };
        anim.Completed += (_, _) =>
        {
            if (token != _animToken) return;
            _clip.BeginAnimation(prop, null);
            _clip.SetValue(prop, target);
        };
        _clip.BeginAnimation(prop, anim);
    }

    private static HashSet<string> _promoted = new(StringComparer.OrdinalIgnoreCase);
    private static DateTime _promotedAt;

    /// <summary>Exe des icones que l'utilisateur a choisi d'afficher dans la barre des taches (Parametres > Autres icones).</summary>
    private static HashSet<string> Promoted()
    {
        if ((DateTime.UtcNow - _promotedAt).TotalSeconds < 30) return _promoted;
        _promotedAt = DateTime.UtcNow;
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var root = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
            if (root != null)
                foreach (var name in root.GetSubKeyNames())
                {
                    using var k = root.OpenSubKey(name);
                    if (k?.GetValue("IsPromoted") is int p && p == 1 && k.GetValue("ExecutablePath") is string path)
                        set.Add(Path.GetFileName(path));
                }
        }
        catch { }
        return _promoted = set;
    }

    private static object TipOf(TrayIcon ic)
    {
        string tip = ic.Tip.Length > 0 ? ic.Tip : ic.Process.Length > 0 ? ic.Process : "Application";
        return tip;
    }

    private (Border, Image) Create(TrayIcon ic)
    {
        var img = new Image { Width = 18, Height = 18, Source = ic.Image, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        var box = new Border
        {
            Child = img, Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Background = Brushes.Transparent,
            Cursor = Cursors.Hand, ToolTip = TipOf(ic), Margin = _vertical ? new Thickness(0, 1, 0, 1) : new Thickness(1, 0, 1, 0),
            RenderTransformOrigin = new Point(0.5, 0.5),
        };
        ToolTipService.SetPlacement(box, _position switch { "right" => PlacementMode.Left, "top" => PlacementMode.Bottom, "bottom" => PlacementMode.Top, _ => PlacementMode.Right });
        ToolTipService.SetInitialShowDelay(box, 350);
        string id = ic.Id;
        TrayIcon Cur() => _shown.TryGetValue(id, out var s) ? s.Icon : ic;
        var lastDown = new Dictionary<MouseButton, DateTime>();
        uint dbl = GetDoubleClickTime();

        box.MouseEnter += (_, _) =>
        {
            box.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh");
            UpdateRect(box, Cur());
            var i = Cur();
            TrayHost.Send(i, TrayHost.WM_MOUSEMOVE);
            if (i.Version >= 4) TrayHost.Send(i, TrayHost.NIN_POPUPOPEN);
        };
        box.MouseLeave += (_, _) =>
        {
            box.Background = Brushes.Transparent;
            var i = Cur();
            if (i.Version >= 4) TrayHost.Send(i, TrayHost.NIN_POPUPCLOSE);
        };
        box.MouseMove += (_, _) => TrayHost.Send(Cur(), TrayHost.WM_MOUSEMOVE);
        box.PreviewMouseDown += (_, e) =>
        {
            var i = Cur();
            UpdateRect(box, i);
            TrayHost.AllowForeground(i, OwnerHandle());
            bool isDbl = lastDown.TryGetValue(e.ChangedButton, out var t) && (DateTime.UtcNow - t).TotalMilliseconds <= dbl;
            lastDown[e.ChangedButton] = isDbl ? DateTime.MinValue : DateTime.UtcNow;
            uint msg = e.ChangedButton switch
            {
                MouseButton.Left => isDbl ? TrayHost.WM_LBUTTONDBLCLK : TrayHost.WM_LBUTTONDOWN,
                MouseButton.Right => isDbl ? TrayHost.WM_RBUTTONDBLCLK : TrayHost.WM_RBUTTONDOWN,
                MouseButton.Middle => isDbl ? TrayHost.WM_MBUTTONDBLCLK : TrayHost.WM_MBUTTONDOWN,
                _ => 0,
            };
            if (msg != 0) TrayHost.Send(i, msg);
            box.SetResourceReference(Border.BackgroundProperty, "SurfaceHighest");
            e.Handled = true;
        };
        box.PreviewMouseUp += (_, e) =>
        {
            var i = Cur();
            if (box.IsMouseOver) box.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh");
            else box.Background = Brushes.Transparent;
            TrayHost.AllowForeground(i, OwnerHandle());
            switch (e.ChangedButton)
            {
                case MouseButton.Left:
                    // icone sans message de rappel (Securite Windows) : Explorer ouvre l'appli correspondante
                    if (i.CallbackMessage == 0) { OpenWithoutCallback(i); break; }
                    TrayHost.Send(i, TrayHost.WM_LBUTTONUP);
                    // documente pour la version 4, mais Explorer le fait aussi pour la 3
                    if (i.Version >= 3) TrayHost.Send(i, TrayHost.NIN_SELECT);
                    break;
                case MouseButton.Right:
                    TrayHost.Send(i, TrayHost.WM_RBUTTONUP);
                    if (i.Version >= 3) TrayHost.Send(i, TrayHost.WM_CONTEXTMENU);
                    break;
                case MouseButton.Middle:
                    TrayHost.Send(i, TrayHost.WM_MBUTTONUP);
                    break;
            }
            e.Handled = true;
        };
        box.SizeChanged += (_, _) => _rectsDirty = true;
        return (box, img);
    }

    private static void OpenWithoutCallback(TrayIcon i)
    {
        if (i.Process.Equals("SecurityHealthSystray", StringComparison.OrdinalIgnoreCase)) Launch.Run("windowsdefender:");
    }

    private IntPtr OwnerHandle() => Window.GetWindow(this) is ShellWindow w ? w.Handle : IntPtr.Zero;

    private void UpdateRects()
    {
        foreach (var (box, _, icon, _) in _shown.Values) UpdateRect(box, icon);
    }

    private static void UpdateRect(FrameworkElement box, TrayIcon icon)
    {
        if (!box.IsVisible || box.ActualWidth <= 0 || PresentationSource.FromVisual(box) == null) return;
        try
        {
            var a = box.PointToScreen(new Point(0, 0));
            var b = box.PointToScreen(new Point(box.ActualWidth, box.ActualHeight));
            TrayHost.SetIconRect(icon, new Native.RECT((int)a.X, (int)a.Y, (int)b.X, (int)b.Y));
        }
        catch { }
    }

    // ------------------------------------------------------------------ repli

    private void Toggle()
    {
        _expanded = _expanded != true;
        SaveExpanded(_expanded == true);
        ApplyExpanded(true);
        Refresh();
    }

    private void ApplyExpanded(bool animate)
    {
        bool open = _expanded == true;
        // chevron : vers l'exterieur de la barre quand c'est replie (la ou les icones vont apparaitre)
        double closedAngle = _vertical ? 0 : -90, openAngle = closedAngle + 180;
        var rot = (RotateTransform)_chevronIcon.RenderTransform;
        if (!animate || Motion.Scale <= 0)
        {
            rot.BeginAnimation(RotateTransform.AngleProperty, null);
            rot.Angle = open ? openAngle : closedAngle;
            SetClip(open ? double.PositiveInfinity : CompactLength(), false);
            return;
        }
        rot.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(open ? openAngle : closedAngle, Motion.Ms(350)) { EasingFunction = Motion.Standard });
        SetClip(open ? double.PositiveInfinity : CompactLength(), true);
    }

    private static string StateFile => Path.Combine(Paths.DataDir, "tray.txt");

    private static bool LoadExpanded()
    {
        // replie par defaut (4 icones) : la barre verticale reste lisible meme avec beaucoup d'applis en arriere-plan
        try { return File.Exists(StateFile) && File.ReadAllText(StateFile).Trim() == "expanded"; } catch { return false; }
    }

    private static void SaveExpanded(bool open)
    {
        try { Directory.CreateDirectory(Paths.DataDir); File.WriteAllText(StateFile, open ? "expanded" : "collapsed"); } catch { }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetDoubleClickTime();
}

/// <summary>Petit menu de la barre (clic droit sur une appli ouverte...).</summary>
public sealed class BarMenu : PopupWindow
{
    public sealed record Item(string Glyph, string Text, Action? Run, ImageSource? Image = null, bool Enabled = true, bool Bold = false, string Brush = "OnSurface");

    private List<Item?> _items = new();

    public BarMenu()
    {
        Title = "WenexaShell menu";
        Body.Padding = new Thickness(6);
        Body.CornerRadius = new CornerRadius(16);
    }

    /// <summary>null dans la liste = separateur.</summary>
    public void Open(IEnumerable<Item?> items, Native.RECT bar, Point anchor, string position, double scale)
    {
        _items = items.ToList();
        OpenNear(bar, anchor, position, scale);
    }

    protected override void Fill()
    {
        var stack = new StackPanel();
        foreach (var it in _items)
        {
            if (it == null)
            {
                var sep = new Border { Height = 1, Margin = new Thickness(10, 4, 10, 4), Opacity = 0.4 };
                sep.SetResourceReference(Border.BackgroundProperty, "Outline");
                stack.Children.Add(sep);
                continue;
            }
            var row = new DockPanel { LastChildFill = true };
            FrameworkElement lead = it.Image != null
                ? new Image { Source = it.Image, Width = 18, Height = 18 }
                : Kit.Icon(it.Glyph, 18, it.Enabled ? it.Brush : "Outline");
            lead.Margin = new Thickness(0, 0, 10, 0);
            lead.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(lead);
            var text = Kit.Text(it.Text, 13, it.Enabled ? it.Brush : "Outline", it.Bold ? FontWeights.SemiBold : FontWeights.Normal);
            text.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(text);
            // le bouton centre son contenu : une largeur fixe garde les lignes alignees a gauche
            row.Width = 250;
            var item = it;
            var b = Kit.Ghost(row, () => { Close2(); if (item.Enabled) item.Run?.Invoke(); }, null, 0);
            b.Padding = new Thickness(10, 7, 14, 7);
            b.IsEnabled = it.Enabled;
            stack.Children.Add(b);
        }
        Body.Child = stack;
    }
}

/// <summary>Arrivee et depart des elements de la barre (icones, applis) : ils grandissent ou se resserrent, les voisins glissent.</summary>
internal static class BarAnim
{
    public static void In(FrameworkElement box)
    {
        if (Motion.Scale <= 0) return;
        var scale = new ScaleTransform(0.4, 0.4);
        box.LayoutTransform = scale;
        box.Opacity = 0;
        var d = Motion.Ms(420);
        var ease = Motion.EmphasizedDecel;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.4, 1, d) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.4, 1, d) { EasingFunction = ease });
        box.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, Motion.Ms(260)));
    }

    /// <summary>Retire l'element du panneau a la fin de l'animation (marque "leaving" en attendant).</summary>
    public static void Out(Panel parent, FrameworkElement box)
    {
        box.Tag = "leaving";
        box.IsHitTestVisible = false;
        if (Motion.Scale <= 0) { parent.Children.Remove(box); return; }
        var scale = box.LayoutTransform as ScaleTransform ?? new ScaleTransform(1, 1);
        if (scale.IsFrozen) scale = new ScaleTransform(1, 1);
        box.LayoutTransform = scale;
        var d = Motion.Ms(220);
        var ease = Motion.EmphasizedAccel;
        var a = new DoubleAnimation(scale.ScaleX, 0, d) { EasingFunction = ease };
        a.Completed += (_, _) => parent.Children.Remove(box);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(scale.ScaleY, 0, d) { EasingFunction = ease });
        box.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(box.Opacity, 0, d));
    }

    public static bool Leaving(object o) => o is FrameworkElement { Tag: "leaving" };

    /// <summary>Position d'insertion parmi les enfants qui restent (ceux qui partent sont sautes).</summary>
    public static int LiveIndex(Panel parent, int index)
    {
        int live = 0;
        for (int i = 0; i < parent.Children.Count; i++)
        {
            if (Leaving(parent.Children[i])) continue;
            if (live == index) return i;
            live++;
        }
        return parent.Children.Count;
    }
}
