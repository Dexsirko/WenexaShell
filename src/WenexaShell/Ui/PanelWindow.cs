using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WenexaShell.Core;
using WenexaShell.Wm;

namespace WenexaShell.Ui;

/// <summary>
/// Panneau qui sort du cadre de l'ecran (en haut, en bas ou a droite), avec raccords arrondis.
/// Se ferme avec Echap ou en cliquant ailleurs.
/// </summary>
public abstract class PanelWindow : ShellWindow
{
    protected readonly Border Body = new();
    private readonly Grid _root = new();
    private readonly TranslateTransform _slide = new();
    private readonly string _anchor;
    private bool _closing;
    protected MonitorState? Monitor { get; private set; }
    public bool IsOpen { get; private set; }

    /// <summary>Taille maximale du panneau (sans les raccords), en DIP.</summary>
    protected abstract Size PanelSize { get; }

    protected PanelWindow(string anchor, bool activatable = true)
    {
        _anchor = anchor;
        NoActivate = !activatable;
        Body.SetResourceReference(Border.BackgroundProperty, "Surface");
        Body.Padding = new Thickness(14);
        Body.ClipToBounds = false;
        _root.RenderTransform = _slide;
        Content = _root;
        if (activatable)
        {
            Deactivated += (_, _) => Close(animated: true);
            PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Close(animated: true); e.Handled = true; } };
        }
    }

    private void BuildFrame()
    {
        _root.Children.Clear();
        _root.RowDefinitions.Clear();
        _root.ColumnDefinitions.Clear();
        bool framed = App.Config.Border.Enabled;
        double r = framed ? App.Config.Appearance.Rounding : 0;
        double rr = App.Config.Appearance.Rounding;
        Body.Margin = new Thickness(0);
        if (!framed)
        {
            Body.CornerRadius = new CornerRadius(rr);
            Body.Margin = _anchor switch { "top" => new Thickness(0, 10, 0, 0), "bottom" => new Thickness(0, 0, 0, 10), _ => new Thickness(0, 0, 10, 0) };
        }

        if (_anchor is "top" or "bottom")
        {
            var va = _anchor == "top" ? VerticalAlignment.Top : VerticalAlignment.Bottom;
            _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(r) });
            _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(r) });
            Body.VerticalAlignment = va;
            if (framed) Body.CornerRadius = _anchor == "top" ? new CornerRadius(0, 0, rr, rr) : new CornerRadius(rr, rr, 0, 0);
            Grid.SetColumn(Body, 1);
            _root.Children.Add(Body);
            if (framed)
            {
                var left = Kit.Fillet(r, _anchor == "top" ? "tr" : "br");
                var right = Kit.Fillet(r, _anchor == "top" ? "tl" : "bl");
                left.VerticalAlignment = right.VerticalAlignment = va;
                Grid.SetColumn(left, 0); Grid.SetColumn(right, 2);
                _root.Children.Add(left); _root.Children.Add(right);
            }
        }
        else
        {
            _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Body.HorizontalAlignment = HorizontalAlignment.Right;
            if (framed) Body.CornerRadius = new CornerRadius(rr, 0, 0, rr);
            Grid.SetRow(Body, 1);
            _root.Children.Add(Body);
            if (framed)
            {
                var top = Kit.Fillet(r, "br");
                var bottom = Kit.Fillet(r, "tr");
                top.HorizontalAlignment = bottom.HorizontalAlignment = HorizontalAlignment.Right;
                top.VerticalAlignment = VerticalAlignment.Bottom;
                bottom.VerticalAlignment = VerticalAlignment.Top;
                Grid.SetRow(top, 0); Grid.SetRow(bottom, 2);
                _root.Children.Add(top); _root.Children.Add(bottom);
            }
        }
    }

    public void Toggle(MonitorState mon) { if (IsOpen) Close(true); else Open(mon); }

    public void Open(MonitorState mon)
    {
        Monitor = mon;
        _closing = false;
        BuildFrame();
        OnOpening();
        var (_, content) = ShellLayout.Compute(App.Config, mon.Bounds, mon.Scale);
        double s = mon.Scale, r = App.Config.Border.Enabled ? App.Config.Appearance.Rounding : 0;
        var size = PanelSize;
        int w, h, x, y;
        if (_anchor is "top" or "bottom")
        {
            w = (int)Math.Round((size.Width + 2 * r) * s);
            h = (int)Math.Round(size.Height * s);
            x = (content.Left + content.Right) / 2 - w / 2;
            y = _anchor == "top" ? content.Top : content.Bottom - h;
        }
        else
        {
            w = (int)Math.Round(size.Width * s);
            h = (int)Math.Round((size.Height + 2 * r) * s);
            x = content.Right - w;
            y = (content.Top + content.Bottom) / 2 - h / 2;
        }
        PlacePx(new Native.RECT(x, y, x + w, y + h));
        Show();
        IsOpen = true;
        if (!NoActivate)
        {
            Native.ForceForeground(Handle);
            Activate();
        }
        Animate(true);
        OnOpened();
    }

    public void Close(bool animated)
    {
        if (!IsOpen || _closing) return;
        _closing = true;
        OnClosing();
        if (!animated) { Finish(); return; }
        Animate(false, Finish);
    }

    private void Finish()
    {
        _closing = false;
        IsOpen = false;
        Hide();
    }

    private void Animate(bool opening, Action? done = null)
    {
        var size = PanelSize;
        double dist = _anchor switch { "top" => -size.Height, "bottom" => size.Height, _ => size.Width };
        var prop = _anchor is "top" or "bottom" ? TranslateTransform.YProperty : TranslateTransform.XProperty;
        var anim = new DoubleAnimation(opening ? dist : 0, opening ? 0 : dist, Kit.Ms(opening ? 260 : 180))
        {
            EasingFunction = opening ? new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 } : new CubicEase { EasingMode = EasingMode.EaseIn },
        };
        if (done != null) anim.Completed += (_, _) => { if (_closing) done(); };
        _slide.BeginAnimation(prop, anim);
        _root.BeginAnimation(OpacityProperty, new DoubleAnimation(opening ? 0.4 : 1, opening ? 1 : 0.4, Kit.Ms(opening ? 200 : 180)));
    }

    protected virtual void OnOpening() { }
    protected virtual void OnOpened() { }
    protected virtual void OnClosing() { }
}
