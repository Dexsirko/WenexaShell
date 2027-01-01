using System.Windows;
using System.Windows.Media;
using WenexaShell.Core;
using WenexaShell.Services;

namespace WenexaShell.Ui;

/// <summary>Jauge en arc de cercle (performances, progression du morceau autour de la pochette).</summary>
public sealed class Ring : FrameworkElement
{
    private double _value, _shown;
    public double Thickness { get; set; } = 8;
    public string BrushKey { get; set; } = "Primary";
    public string TrackKey { get; set; } = "SurfaceHigh";
    /// <summary>Ouverture de l'arc en degres (360 = cercle complet, 270 = jauge facon compteur).</summary>
    public double Sweep { get; set; } = 270;
    /// <summary>Angle de depart en degres (0 = a droite, -90 = en haut) ; par defaut le trou de l'arc est en bas.</summary>
    public double? StartAngle { get; set; }

    public double Value
    {
        get => _value;
        set
        {
            value = Math.Clamp(value, 0, 1);
            if (Math.Abs(value - _value) < 0.001) return;
            _value = value;
            // petite animation vers la nouvelle valeur
            var from = _shown;
            var start = DateTime.Now;
            void Step(object? s, EventArgs e)
            {
                double t = Math.Min(1, (DateTime.Now - start).TotalMilliseconds / Math.Max(1, 450 * Motion.Scale));
                _shown = from + (_value - from) * Motion.EmphasizedDecel.Ease(t);
                InvalidateVisual();
                if (t >= 1) CompositionTarget.Rendering -= Step;
            }
            CompositionTarget.Rendering += Step;
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0) return;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        double r = size / 2 - Thickness / 2;
        double start = StartAngle ?? 90 + (360 - Sweep) / 2; // le trou de l'arc en bas
        var track = TryFindResource(TrackKey) as Brush ?? Brushes.Gray;
        var fill = TryFindResource(BrushKey) as Brush ?? Brushes.White;
        var penT = new Pen(track, Thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var penF = new Pen(fill, Thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        DrawArc(dc, penT, c, r, start, Sweep);
        if (_shown > 0.002) DrawArc(dc, penF, c, r, start, Sweep * _shown);
    }

    private static void DrawArc(DrawingContext dc, Pen pen, Point c, double r, double startDeg, double sweepDeg)
    {
        if (sweepDeg >= 359.9) { dc.DrawEllipse(null, pen, c, r, r); return; }
        if (sweepDeg >= 359.0) sweepDeg = 359.0;
        Point P(double deg) { double a = deg * Math.PI / 180; return new Point(c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a)); }
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(P(startDeg), false, false);
            ctx.ArcTo(P(startDeg + sweepDeg), new Size(r, r), 0, sweepDeg > 180, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        dc.DrawGeometry(null, pen, g);
    }
}

/// <summary>Visualiseur en cercle autour de la pochette (comme le CoverVisualiser de Caelestia).</summary>
public sealed class RadialVisualizer : FrameworkElement
{
    private readonly int _bars;
    private readonly float[] _shown;
    private bool _running;
    public double Inner { get; set; } = 120;

    public RadialVisualizer(int bars = 64)
    {
        _bars = bars;
        _shown = new float[bars];
        IsHitTestVisible = false;
        Unloaded += (_, _) => Stop();
    }

    public void Start()
    {
        if (_running) return;
        _running = true;
        AudioSpectrum.Acquire();
        CompositionTarget.Rendering -= OnFrame;
        CompositionTarget.Rendering += OnFrame;
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        AudioSpectrum.Release();
        // les barres retombent en douceur (OnFrame se desabonne quand tout est a zero)
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        if (!_running)
        {
            bool any = false;
            for (int i = 0; i < _bars; i++) { _shown[i] *= 0.82f; if (_shown[i] > 0.01f) any = true; else _shown[i] = 0; }
            if (!any) CompositionTarget.Rendering -= OnFrame;
            InvalidateVisual();
            return;
        }
        var lv = AudioSpectrum.Levels;
        int half = _bars / 2;
        int per = Math.Max(1, AudioSpectrum.Bands / half);
        for (int i = 0; i < half; i++)
        {
            float v = 0;
            for (int j = 0; j < per && i * per + j < lv.Length; j++) v = Math.Max(v, lv[i * per + j]);
            // symetrique : les graves en haut, de chaque cote
            _shown[i] += (v - _shown[i]) * 0.5f;
            _shown[_bars - 1 - i] = _shown[i];
        }
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0) return;
        var color = (TryFindResource("Primary") as SolidColorBrush)?.Color ?? Colors.White;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        double r0 = Inner / 2 + 4, maxLen = size / 2 - r0 - 2;
        double bw = Math.Max(2, 2 * Math.PI * r0 / _bars * 0.42);
        for (int i = 0; i < _bars; i++)
        {
            float v = _shown[i];
            if (v < 0.03f) continue; // au repos : rien (pas de couronne de points)
            var pen = new Pen(new SolidColorBrush(Color.FromArgb((byte)(90 + 165 * Math.Min(1, v * 1.4)), color.R, color.G, color.B)), bw)
                { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            double a = (i / (double)_bars) * 2 * Math.PI - Math.PI / 2;
            double len = Math.Max(bw, maxLen * v);
            var p1 = new Point(c.X + r0 * Math.Cos(a), c.Y + r0 * Math.Sin(a));
            var p2 = new Point(c.X + (r0 + len) * Math.Cos(a), c.Y + (r0 + len) * Math.Sin(a));
            dc.DrawLine(pen, p1, p2);
        }
    }
}
