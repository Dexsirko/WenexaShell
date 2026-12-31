using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using WenexaShell.Core;
using WenexaShell.Wm;

namespace WenexaShell.Ui;

/// <summary>Fenetre du shell : sans bordure, transparente, au-dessus, absente d'Alt+Tab.</summary>
public class ShellWindow : Window
{
    public bool NoActivate { get; init; } = true;
    public bool ClickThrough { get; init; }
    private IntPtr _handle;
    /// <summary>Handle Win32 (cree a la demande, garde ensuite meme apres fermeture).</summary>
    public IntPtr Handle => _handle != IntPtr.Zero ? _handle : (_handle = new WindowInteropHelper(this).EnsureHandle());

    public ShellWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        FontSize = 14;
        SetResourceReference(ForegroundProperty, "OnSurface");
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        long ex = Native.ExStyle(Handle) | Native.WS_EX_TOOLWINDOW;
        if (NoActivate) ex |= Native.WS_EX_NOACTIVATE;
        if (ClickThrough) ex |= Native.WS_EX_TRANSPARENT;
        Native.SetWindowLongPtr(Handle, Native.GWL_EXSTYLE, new IntPtr(ex));
    }

    /// <summary>Place la fenetre en pixels physiques.</summary>
    public void PlacePx(Native.RECT r)
    {
        Native.SetWindowPos(Handle, Native.HWND_TOPMOST, r.Left, r.Top, r.Width, r.Height, Native.SWP_NOACTIVATE);
    }

    public void RaiseTop() => Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
}

/// <summary>
/// Bord arrondi en pilule : le rayon vaut toujours la moitie du plus petit cote.
/// (Un CornerRadius trop grand donne des ovales en WPF, d'ou ce controle.)
/// </summary>
public class Pill : Border
{
    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        double r = Math.Max(0, Math.Min(ActualWidth, ActualHeight) / 2);
        if (Math.Abs(CornerRadius.TopLeft - r) > 0.1) CornerRadius = new CornerRadius(r);
    }
}

/// <summary>Petites briques d'interface reutilisees partout.</summary>
public static class Kit
{
    public static TextBlock Icon(string glyph, double size = 20, string brush = "OnSurface")
    {
        var t = new TextBlock { Text = glyph, FontSize = size, Style = (Style)Application.Current.FindResource("Icon") };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    public static TextBlock Text(string text, double size = 14, string brush = "OnSurface", FontWeight? weight = null)
    {
        var t = new TextBlock { Text = text, FontSize = size, FontWeight = weight ?? FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    public static Button Ghost(UIElement content, Action onClick, string? tip = null, double padding = 6)
    {
        var b = new Button { Content = content, Style = (Style)Application.Current.FindResource("Ghost"), Padding = new Thickness(padding), ToolTip = tip };
        b.Click += (_, _) => onClick();
        return b;
    }

    public static Border Card(UIElement child, double radius = 18, double padding = 16)
    {
        var b = new Border { Child = child, CornerRadius = new CornerRadius(radius), Padding = new Thickness(padding), Margin = new Thickness(5) };
        b.SetResourceReference(Border.BackgroundProperty, "SurfaceContainer");
        return b;
    }

    public static Duration Ms(double ms) => new(TimeSpan.FromMilliseconds(ms * App.Config.Appearance.AnimationScale));

    public static IEasingFunction EaseOut { get; } = new CubicEase { EasingMode = EasingMode.EaseOut };

    /// <summary>
    /// Coin concave (raccord arrondi) entre un panneau et le cadre de l'ecran, comme dans Caelestia.
    /// corner : position du coin plein (tl, tr, bl, br).
    /// </summary>
    public static Path Fillet(double r, string corner)
    {
        var square = new RectangleGeometry(new Rect(0, 0, r, r));
        Point c = corner switch { "tl" => new Point(r, r), "tr" => new Point(0, r), "bl" => new Point(r, 0), _ => new Point(0, 0) };
        var circle = new EllipseGeometry(c, r, r);
        var p = new Path { Data = new CombinedGeometry(GeometryCombineMode.Exclude, square, circle), Width = r, Height = r, Stretch = Stretch.None };
        p.SetResourceReference(Shape.FillProperty, "Surface");
        return p;
    }
}

/// <summary>Calcul des zones : barre, cadre et place restante pour les fenetres.</summary>
public static class ShellLayout
{
    public static (Native.RECT Bar, Native.RECT Content) Compute(ShellConfig cfg, Native.RECT bounds, double scale)
    {
        int t = cfg.Border.Enabled ? (int)Math.Round(cfg.Border.Thickness * scale) : 0;
        int b = cfg.Bar.Enabled ? (int)Math.Round(cfg.Bar.Size * scale) : 0;
        var bar = new Native.RECT();
        var c = bounds.Deflate(t);
        switch (cfg.Bar.Position.ToLowerInvariant())
        {
            case "right":
                bar = new Native.RECT(bounds.Right - b, bounds.Top, bounds.Right, bounds.Bottom);
                c.Right = bounds.Right - b; break;
            case "top":
                bar = new Native.RECT(bounds.Left, bounds.Top, bounds.Right, bounds.Top + b);
                c.Top = bounds.Top + b; break;
            case "bottom":
                bar = new Native.RECT(bounds.Left, bounds.Bottom - b, bounds.Right, bounds.Bottom);
                c.Bottom = bounds.Bottom - b; break;
            default:
                bar = new Native.RECT(bounds.Left, bounds.Top, bounds.Left + b, bounds.Bottom);
                c.Left = bounds.Left + b; break;
        }
        if (!cfg.Bar.Enabled) bar = default;
        if (TopBar(cfg, bounds, scale) is { } top) c.Top = Math.Max(c.Top, top.Bottom);
        return (bar, c);
    }

    /// <summary>Barre d'informations du haut (absente si la barre principale est deja en haut).</summary>
    public static Native.RECT? TopBar(ShellConfig cfg, Native.RECT bounds, double scale)
    {
        if (!cfg.TopBar.Enabled || cfg.Bar.Enabled && cfg.Bar.Position.Equals("top", StringComparison.OrdinalIgnoreCase)) return null;
        int h = (int)Math.Round(cfg.TopBar.Size * scale);
        int b = cfg.Bar.Enabled ? (int)Math.Round(cfg.Bar.Size * scale) : 0;
        var r = new Native.RECT(bounds.Left, bounds.Top, bounds.Right, bounds.Top + h);
        if (cfg.Bar.Enabled)
        {
            if (cfg.Bar.Position.Equals("right", StringComparison.OrdinalIgnoreCase)) r.Right -= b;
            else if (!cfg.Bar.Position.Equals("bottom", StringComparison.OrdinalIgnoreCase)) r.Left += b;
        }
        return r;
    }

    public static bool Vertical(ShellConfig cfg) => cfg.Bar.Position.ToLowerInvariant() is "left" or "right";
}

/// <summary>Le cadre arrondi autour de l'ecran (signature de Caelestia). Les clics passent au travers.</summary>
public sealed class BorderWindow : ShellWindow
{
    private readonly Path _path = new();

    public BorderWindow() : base()
    {
        Title = "WenexaShell cadre";
        ClickThrough = true;
        _path.SetResourceReference(Shape.FillProperty, "Surface");
        Content = _path;
    }

    public void Layout(ShellConfig cfg, MonitorState mon)
    {
        var (bar, content) = ShellLayout.Compute(cfg, mon.Bounds, mon.Scale);
        var outer = mon.Bounds;
        // le cadre ne recouvre pas la barre (sinon la transparence serait doublee)
        if (cfg.Bar.Enabled)
        {
            switch (cfg.Bar.Position.ToLowerInvariant())
            {
                case "right": outer.Right = bar.Left; break;
                case "top": outer.Top = bar.Bottom; break;
                case "bottom": outer.Bottom = bar.Top; break;
                default: outer.Left = bar.Right; break;
            }
        }
        double s = mon.Scale, r = cfg.Border.Rounding;
        var o = new Rect(0, 0, outer.Width / s, outer.Height / s);
        var inner = new Rect((content.Left - outer.Left) / s, (content.Top - outer.Top) / s, content.Width / s, content.Height / s);
        _path.Data = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(o), new RectangleGeometry(inner, r, r));
        PlacePx(outer);
    }
}
