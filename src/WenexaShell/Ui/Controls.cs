using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WenexaShell.Core;

namespace WenexaShell.Ui;

/// <summary>Curseur horizontal arrondi (valeur de 0 a 1).</summary>
public sealed class Track : Grid
{
    private readonly Pill _fill = new() { HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Pill _back = new();
    private double _value;
    public event Action<double>? ValueChanged;

    public Track(double height = 12)
    {
        Height = height + 8;
        Cursor = Cursors.Hand;
        Background = Brushes.Transparent;
        _back.Height = _fill.Height = height;
        _back.SetResourceReference(Border.BackgroundProperty, "SurfaceHighest");
        _fill.SetResourceReference(Border.BackgroundProperty, "Primary");
        Children.Add(_back);
        Children.Add(_fill);
        SizeChanged += (_, _) => Render();
        MouseLeftButtonDown += (_, e) => { CaptureMouse(); FromMouse(e); };
        MouseMove += (_, e) => { if (IsMouseCaptured) FromMouse(e); };
        MouseLeftButtonUp += (_, _) => ReleaseMouseCapture();
        MouseWheel += (_, e) => { Value = Math.Clamp(_value + (e.Delta > 0 ? 0.05 : -0.05), 0, 1); ValueChanged?.Invoke(_value); };
    }

    public double Value { get => _value; set { _value = Math.Clamp(value, 0, 1); Render(); } }

    private void FromMouse(MouseEventArgs e)
    {
        if (ActualWidth <= 0) return;
        Value = e.GetPosition(this).X / ActualWidth;
        ValueChanged?.Invoke(_value);
    }

    private void Render() => _fill.Width = Math.Max(_back.Height, ActualWidth * _value);
}

/// <summary>Interrupteur marche / arret.</summary>
public sealed class Toggle : Pill
{
    private readonly Pill _knob = new() { Width = 18, Height = 18, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(4, 0, 4, 0) };
    private readonly TranslateTransform _move = new();
    private bool _on;
    public event Action<bool>? Changed;

    public Toggle(bool on)
    {
        Width = 50; Height = 28;
        Cursor = Cursors.Hand;
        _knob.RenderTransform = _move;
        Child = _knob;
        _on = on;
        Render(false);
        MouseLeftButtonUp += (_, _) => { _on = !_on; Render(true); Changed?.Invoke(_on); };
    }

    public bool IsOn { get => _on; set { _on = value; Render(false); } }

    private void Render(bool animate)
    {
        SetResourceReference(BackgroundProperty, _on ? "Primary" : "SurfaceHighest");
        _knob.SetResourceReference(BackgroundProperty, _on ? "OnPrimary" : "Outline");
        double x = _on ? 22 : 0;
        if (animate) _move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(x, Kit.Ms(160)) { EasingFunction = Kit.EaseOut });
        else { _move.BeginAnimation(TranslateTransform.XProperty, null); _move.X = x; }
    }
}

/// <summary>Choix parmi quelques options (boutons colles, celui choisi est colore).</summary>
public sealed class Segmented : Pill
{
    private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal };
    private readonly List<(string Value, Pill Box, TextBlock Text)> _items = new();
    public event Action<string>? Changed;
    public string Selected { get; private set; }

    public Segmented(IEnumerable<(string Value, string Label)> options, string selected)
    {
        Padding = new Thickness(3);
        SetResourceReference(BackgroundProperty, "SurfaceHigh");
        Child = _row;
        Selected = selected;
        foreach (var (value, label) in options)
        {
            var t = Kit.Text(label, 13, "OnSurface", FontWeights.Medium);
            t.TextTrimming = TextTrimming.None;
            var box = new Pill { Child = t, Padding = new Thickness(12, 5, 12, 5), Cursor = Cursors.Hand, Background = Brushes.Transparent };
            string v = value;
            box.MouseLeftButtonUp += (_, _) => { Select(v); Changed?.Invoke(v); };
            _items.Add((value, box, t));
            _row.Children.Add(box);
        }
        Select(selected);
    }

    public void Select(string value)
    {
        Selected = value;
        foreach (var (v, box, t) in _items)
        {
            bool on = v.Equals(value, StringComparison.OrdinalIgnoreCase);
            if (on) box.SetResourceReference(BackgroundProperty, "Primary"); else box.Background = Brushes.Transparent;
            t.SetResourceReference(TextBlock.ForegroundProperty, on ? "OnPrimary" : "OnSurface");
        }
    }
}

/// <summary>Nombre avec boutons - et +.</summary>
public sealed class Stepper : StackPanel
{
    private readonly TextBlock _text = Kit.Text("", 14, "OnSurface", FontWeights.Medium);
    private double _value;
    private readonly double _min, _max, _step;
    private readonly string _format;
    public event Action<double>? Changed;

    public Stepper(double value, double min, double max, double step, string format = "0")
    {
        Orientation = Orientation.Horizontal;
        _value = value; _min = min; _max = max; _step = step; _format = format;
        _text.MinWidth = 52;
        _text.TextAlignment = TextAlignment.Center;
        _text.VerticalAlignment = VerticalAlignment.Center;
        Children.Add(Kit.Ghost(Kit.Icon(Icons.Remove, 18), () => Set(_value - _step), null, 5));
        Children.Add(_text);
        Children.Add(Kit.Ghost(Kit.Icon(Icons.Add, 18), () => Set(_value + _step), null, 5));
        Render();
    }

    private void Set(double v)
    {
        v = Math.Round(Math.Clamp(v, _min, _max) / _step) * _step;
        if (Math.Abs(v - _value) < 1e-9) return;
        _value = v;
        Render();
        Changed?.Invoke(v);
    }

    private void Render() => _text.Text = _value.ToString(_format, System.Globalization.CultureInfo.GetCultureInfo("fr-FR"));
}

/// <summary>Champ de texte arrondi aux couleurs du theme.</summary>
public static class Field
{
    public static TextBox Create(string text, double width = 260)
    {
        var t = new TextBox
        {
            Text = text, Width = width, FontSize = 13, Padding = new Thickness(10, 6, 10, 6), BorderThickness = new Thickness(0),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        t.SetResourceReference(Control.BackgroundProperty, "SurfaceHigh");
        t.SetResourceReference(Control.ForegroundProperty, "OnSurface");
        t.SetResourceReference(TextBox.CaretBrushProperty, "Primary");
        t.SetResourceReference(TextBox.SelectionBrushProperty, "PrimaryContainer");
        t.Template = FieldTemplate;
        return t;
    }

    private static readonly ControlTemplate FieldTemplate = BuildTemplate();

    private static ControlTemplate BuildTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var host = new FrameworkElementFactory(typeof(ScrollViewer)) { Name = "PART_ContentHost" };
        host.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        host.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        border.AppendChild(host);
        return new ControlTemplate(typeof(TextBox)) { VisualTree = border };
    }
}

/// <summary>Bouton plein (couleur principale) avec icone et texte.</summary>
public static class Buttons
{
    public static Button Filled(string glyph, string text, Action onClick, bool primary = true)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var fg = primary ? "OnPrimary" : "OnSurface";
        if (glyph.Length > 0) { var ic = Kit.Icon(glyph, 18, fg); ic.Margin = new Thickness(0, 0, 8, 0); row.Children.Add(ic); }
        row.Children.Add(Kit.Text(text, 13, fg, FontWeights.Medium));
        var b = Kit.Ghost(row, onClick, null, 0);
        b.Padding = new Thickness(16, 8, 16, 8);
        b.SetResourceReference(Control.BackgroundProperty, primary ? "Primary" : "SurfaceHigh");
        b.Margin = new Thickness(0, 0, 8, 0);
        return b;
    }
}
