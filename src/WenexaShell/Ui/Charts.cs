using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WenexaShell.Core;
using WenexaShell.Services;

namespace WenexaShell.Ui;

/// <summary>Petits outils de dessin partages par les graphiques.</summary>
internal static class ChartPaint
{
    public static Color ColorOf(FrameworkElement e, string key, Color fallback) =>
        e.TryFindResource(key) is SolidColorBrush b ? b.Color : fallback;

    public static Brush Solid(Color c, double opacity = 1)
    {
        var b = new SolidColorBrush(Color.FromArgb((byte)Math.Round(c.A * opacity), c.R, c.G, c.B));
        b.Freeze();
        return b;
    }

    /// <summary>Degrade vertical de la couleur vers transparent (aire sous la courbe).</summary>
    public static Brush Fade(Color c, double top, double bottom)
    {
        var b = new LinearGradientBrush(Color.FromArgb((byte)(255 * top), c.R, c.G, c.B), Color.FromArgb((byte)(255 * bottom), c.R, c.G, c.B), 90);
        b.Freeze();
        return b;
    }

    public static FormattedText Text(FrameworkElement e, string s, double size, Brush brush, FontWeight? weight = null, bool icon = false)
    {
        var family = e.TryFindResource(icon ? "IconFont" : "UiFont") as FontFamily ?? new FontFamily("Segoe UI");
        return new FormattedText(s, CultureInfo.GetCultureInfo("fr-FR"), FlowDirection.LeftToRight,
            new Typeface(family, FontStyles.Normal, weight ?? FontWeights.Normal, FontStretches.Normal), size, brush,
            VisualTreeHelper.GetDpi(e).PixelsPerDip);
    }

    /// <summary>
    /// Courbe lisse qui ne depasse jamais les points (cubique monotone de Fritsch-Carlson) :
    /// pas de « bosse » sous zero ni au-dessus du maximum.
    /// </summary>
    public static void Smooth(StreamGeometryContext ctx, IReadOnlyList<Point> p, bool begin, bool closedArea, double baseline)
    {
        int n = p.Count;
        if (n == 0) return;
        if (begin)
        {
            if (closedArea) { ctx.BeginFigure(new Point(p[0].X, baseline), true, true); ctx.LineTo(p[0], false, false); }
            else ctx.BeginFigure(p[0], false, false);
        }
        if (n == 1) { ctx.LineTo(new Point(p[0].X + 0.1, p[0].Y), true, true); }
        else
        {
            var d = new double[n - 1];
            for (int i = 0; i < n - 1; i++) d[i] = (p[i + 1].Y - p[i].Y) / Math.Max(1e-6, p[i + 1].X - p[i].X);
            var m = new double[n];
            m[0] = d[0]; m[n - 1] = d[n - 2];
            for (int i = 1; i < n - 1; i++) m[i] = d[i - 1] * d[i] <= 0 ? 0 : 2 / (1 / d[i - 1] + 1 / d[i]);
            for (int i = 0; i < n - 1; i++)
            {
                double h = (p[i + 1].X - p[i].X) / 3;
                ctx.BezierTo(new Point(p[i].X + h, p[i].Y + m[i] * h), new Point(p[i + 1].X - h, p[i + 1].Y - m[i + 1] * h), p[i + 1], true, true);
            }
        }
        if (closedArea) ctx.LineTo(new Point(p[n - 1].X, baseline), false, false);
    }
}

/// <summary>
/// Graphique en direct facon Caelestia : historique glissant, courbes lissees, aire en degrade aux couleurs du theme.
/// La courbe defile en douceur entre deux mesures (animation composee par WPF, sans redessiner a chaque image).
/// </summary>
public sealed class LiveChart : FrameworkElement
{
    private readonly int _capacity;
    private readonly string[] _keys;
    private readonly List<double[]> _data = new();
    private readonly DrawingVisual _grid = new(), _series = new();
    private readonly TranslateTransform _shift = new();
    private readonly ScaleTransform _scale = new();
    private double _max = 1;
    private bool _dirty = true;

    /// <summary>Maximum fixe (1 pour des pourcentages) ; null = echelle automatique.</summary>
    public double? FixedMax { get; set; } = 1;
    /// <summary>Plus petite echelle automatique (evite de grossir le bruit quand tout est calme).</summary>
    public double MinAutoMax { get; set; } = 1;
    /// <summary>Texte de l'echelle, dessine en haut a gauche (ex. « 10 Mo/s »).</summary>
    public Func<double, string>? ScaleLabel { get; set; }
    /// <summary>Echelle automatique arrondie en puissances de 1024 (debits en Ko/s affiches en Mo/s, Go/s).</summary>
    public bool Binary { get; set; }
    /// <summary>Duree entre deux mesures (vitesse du defilement).</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(1);

    public LiveChart(int capacity = 60, params string[] brushKeys)
    {
        _capacity = Math.Max(4, capacity);
        _keys = brushKeys.Length > 0 ? brushKeys : ["Primary"];
        ClipToBounds = true;
        IsHitTestVisible = false;
        var tg = new TransformGroup();
        tg.Children.Add(_scale);
        tg.Children.Add(_shift);
        _series.Transform = tg;
        AddVisualChild(_grid);
        AddVisualChild(_series);
        SizeChanged += (_, _) => { _dirty = true; Rebuild(false); };
        IsVisibleChanged += (_, _) => { if (IsVisible) Rebuild(false); };
    }

    protected override int VisualChildrenCount => 2;
    protected override Visual GetVisualChild(int index) => index == 0 ? _grid : _series;

    /// <summary>Ajoute une mesure (une valeur par serie).</summary>
    public void Push(params double[] values)
    {
        _data.Add(values);
        while (_data.Count > _capacity + 1) _data.RemoveAt(0);
        if (IsVisible && ActualWidth > 0) Rebuild(true);
        else _dirty = true;
    }

    public void Clear() { _data.Clear(); _dirty = true; if (IsVisible) Rebuild(false); }

    /// <summary>Moyenne et pic d'une serie sur l'historique affiche.</summary>
    public (double Average, double Peak) Stats(int series = 0)
    {
        double sum = 0, peak = 0; int n = 0;
        for (int i = Math.Max(0, _data.Count - _capacity); i < _data.Count; i++)
        {
            if (series >= _data[i].Length) continue;
            double v = _data[i][series];
            sum += v; n++; if (v > peak) peak = v;
        }
        return (n > 0 ? sum / n : 0, peak);
    }

    public int Count => _data.Count;

    private double TargetMax()
    {
        if (FixedMax is double f) return f;
        double m = MinAutoMax;
        foreach (var v in _data) foreach (var x in v) if (x > m) m = x;
        m *= 1.15;
        if (!Binary) return Nice(m);
        double unit = 1;
        while (m / unit >= 1000) unit *= 1024;
        return Nice(m / unit) * unit;
    }

    /// <summary>Arrondi « joli » vers le haut : 1, 2, 5, 10, 20, 50...</summary>
    private static double Nice(double v)
    {
        if (v <= 0) return 1;
        double e = Math.Pow(10, Math.Floor(Math.Log10(v)));
        double f = v / e;
        return (f <= 1 ? 1 : f <= 2 ? 2 : f <= 5 ? 5 : 10) * e;
    }

    private void Rebuild(bool animate)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        double oldMax = _max;
        _max = TargetMax();
        double step = w / (_capacity - 1);
        const double top = 4;
        double bottom = h - 1;

        // grille : trois lignes discretes + echelle
        if (_dirty || Math.Abs(oldMax - _max) > 1e-9 || ScaleLabel != null)
        {
            using var g = _grid.RenderOpen();
            var line = ChartPaint.ColorOf(this, "OnSurfaceVariant", Colors.Gray);
            var pen = new Pen(ChartPaint.Solid(line, 0.10), 1) { DashStyle = new DashStyle([3, 4], 0) };
            pen.Freeze();
            for (int i = 1; i <= 3; i++)
            {
                double y = Math.Round(top + (bottom - top) * i / 4) + 0.5;
                g.DrawLine(pen, new Point(0, y), new Point(w, y));
            }
            var basePen = new Pen(ChartPaint.Solid(line, 0.18), 1);
            basePen.Freeze();
            g.DrawLine(basePen, new Point(0, bottom + 0.5), new Point(w, bottom + 0.5));
            if (ScaleLabel != null)
            {
                var ft = ChartPaint.Text(this, ScaleLabel(_max), 10, ChartPaint.Solid(line, 0.7));
                g.DrawText(ft, new Point(2, top));
            }
            _dirty = false;
        }

        // series : le point le plus recent est dessine un pas a droite, puis on fait glisser d'un pas vers la gauche
        int n = _data.Count;
        using (var dc = _series.RenderOpen())
        {
            for (int s = _keys.Length - 1; s >= 0; s--)
            {
                var col = ChartPaint.ColorOf(this, _keys[s], Colors.White);
                var pts = new List<Point>(n);
                for (int j = 0; j < n; j++)
                {
                    double v = s < _data[j].Length ? _data[j][s] : 0;
                    double x = w + step - (n - 1 - j) * step;
                    double y = bottom - Math.Clamp(v / _max, 0, 1) * (bottom - top);
                    pts.Add(new Point(x, y));
                }
                if (pts.Count == 0) continue;
                var area = new StreamGeometry();
                using (var ctx = area.Open()) ChartPaint.Smooth(ctx, pts, true, true, bottom + 1);
                area.Freeze();
                dc.DrawGeometry(ChartPaint.Fade(col, s == 0 ? 0.42 : 0.26, 0.0), null, area);
                var stroke = new StreamGeometry();
                using (var ctx = stroke.Open()) ChartPaint.Smooth(ctx, pts, true, false, bottom);
                stroke.Freeze();
                var pen = new Pen(ChartPaint.Solid(col), 2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                pen.Freeze();
                dc.DrawGeometry(null, pen, stroke);
            }
        }

        bool anim = animate && Motion.Scale > 0 && n > 1;
        _scale.CenterY = bottom;
        if (anim)
        {
            var dur = new Duration(Interval - TimeSpan.FromMilliseconds(40));
            _shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, -step, dur));
            // changement d'echelle : la courbe s'etire doucement vers sa nouvelle hauteur
            if (Math.Abs(oldMax - _max) > 1e-9 && oldMax > 0)
                _scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(_max / oldMax, 1, Motion.Ms(500)) { EasingFunction = Motion.Standard });
        }
        else
        {
            _shift.BeginAnimation(TranslateTransform.XProperty, null);
            _shift.X = -step;
            _scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _scale.ScaleY = 1;
        }
    }
}

/// <summary>Previsions heure par heure : heure, icone, courbe des temperatures et risque de pluie.</summary>
public sealed class HourlyStrip : FrameworkElement
{
    private IReadOnlyList<HourForecast> _hours = [];
    public double ItemWidth { get; set; } = 62;

    public HourlyStrip() { Height = 168; }

    public IReadOnlyList<HourForecast> Hours
    {
        get => _hours;
        set { _hours = value; Width = Math.Max(1, value.Count * ItemWidth); InvalidateVisual(); }
    }

    protected override void OnRender(DrawingContext dc)
    {
        var hours = _hours;
        if (hours.Count == 0) return;
        var fr = CultureInfo.GetCultureInfo("fr-FR");
        var on = ChartPaint.ColorOf(this, "OnSurface", Colors.White);
        var onVar = ChartPaint.ColorOf(this, "OnSurfaceVariant", Colors.Gray);
        var primary = ChartPaint.ColorOf(this, "Primary", Colors.White);
        var secondary = ChartPaint.ColorOf(this, "Secondary", Colors.LightBlue);
        var tertiary = ChartPaint.ColorOf(this, "Tertiary", Colors.Orange);
        double iw = ItemWidth;
        double cTop = 86, cBottom = 120; // zone de la courbe
        double lo = hours.Min(x => x.Temp), hi = hours.Max(x => x.Temp);
        if (hi - lo < 4) { double mid = (hi + lo) / 2; lo = mid - 2; hi = mid + 2; }

        // separateur de minuit
        var sepPen = new Pen(ChartPaint.Solid(onVar, 0.18), 1) { DashStyle = new DashStyle([3, 3], 0) };
        sepPen.Freeze();

        var pts = new List<Point>(hours.Count);
        for (int i = 0; i < hours.Count; i++)
        {
            var hr = hours[i];
            double cx = i * iw + iw / 2;
            bool now = i == 0;
            if (i > 0 && hr.Time.Hour == 0) dc.DrawLine(sepPen, new Point(i * iw, 4), new Point(i * iw, Height - 4));

            string label = now ? "Maint." : hr.Time.Hour == 0 ? Cap(hr.Time.ToString("ddd", fr)) : $"{hr.Time.Hour} h";
            var t = ChartPaint.Text(this, label, 12, ChartPaint.Solid(now ? primary : onVar), now || hr.Time.Hour == 0 ? FontWeights.SemiBold : FontWeights.Normal);
            dc.DrawText(t, new Point(cx - t.Width / 2, 6));

            var ic = ChartPaint.Text(this, WeatherText.Icon(hr.Code, hr.IsDay), 26, ChartPaint.Solid(now ? primary : on), icon: true);
            dc.DrawText(ic, new Point(cx - ic.Width / 2, 28));

            double y = cBottom - (hr.Temp - lo) / (hi - lo) * (cBottom - cTop);
            pts.Add(new Point(cx, y));
        }

        // aire + courbe des temperatures (prolongee jusqu'aux bords)
        var full = new List<Point>(pts.Count + 2) { new(0, pts[0].Y) };
        full.AddRange(pts);
        full.Add(new Point(hours.Count * iw, pts[^1].Y));
        var area = new StreamGeometry();
        using (var ctx = area.Open()) ChartPaint.Smooth(ctx, full, true, true, cBottom + 22);
        area.Freeze();
        var fill = new LinearGradientBrush(Color.FromArgb(90, tertiary.R, tertiary.G, tertiary.B), Color.FromArgb(0, primary.R, primary.G, primary.B), 90);
        fill.Freeze();
        dc.DrawGeometry(fill, null, area);
        var line = new StreamGeometry();
        using (var ctx = line.Open()) ChartPaint.Smooth(ctx, full, true, false, 0);
        line.Freeze();
        var stroke = new LinearGradientBrush(primary, tertiary, 0);
        stroke.Freeze();
        var pen = new Pen(stroke, 2.2) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        dc.DrawGeometry(null, pen, line);

        var surface = ChartPaint.Solid(ChartPaint.ColorOf(this, "SurfaceContainer", Colors.Black));
        for (int i = 0; i < hours.Count; i++)
        {
            var p = pts[i];
            dc.DrawEllipse(surface, new Pen(ChartPaint.Solid(primary), 2), p, 3.5, 3.5);
            var tt = ChartPaint.Text(this, $"{Math.Round(hours[i].Temp):0}°", 13, ChartPaint.Solid(on), FontWeights.Medium);
            dc.DrawText(tt, new Point(p.X - tt.Width / 2 + 2, p.Y - 22));

            // risque de pluie : petite goutte + pourcentage, barre en dessous
            int rain = hours[i].RainChance;
            double op = rain >= 10 ? 1 : 0.45;
            var drop = ChartPaint.Text(this, WeatherText.Drop, 12, ChartPaint.Solid(secondary, op), icon: true);
            var rt = ChartPaint.Text(this, $"{rain} %", 11, ChartPaint.Solid(rain >= 10 ? secondary : onVar, op));
            double total = drop.Width + 2 + rt.Width;
            double x0 = p.X - total / 2;
            dc.DrawText(drop, new Point(x0, Height - 30));
            dc.DrawText(rt, new Point(x0 + drop.Width + 2, Height - 30));
            double bw = iw - 18;
            var track = new Rect(p.X - bw / 2, Height - 10, bw, 4);
            dc.DrawRoundedRectangle(ChartPaint.Solid(onVar, 0.12), null, track, 2, 2);
            if (rain > 0) dc.DrawRoundedRectangle(ChartPaint.Solid(secondary, 0.9), null, new Rect(track.X, track.Y, Math.Max(4, bw * rain / 100.0), 4), 2, 2);
        }
    }

    private static string Cap(string s) => s.Length > 0 ? char.ToUpper(s[0]) + s[1..] : s;
}

/// <summary>Barre de plage de temperatures (min / max du jour sur l'echelle de la semaine), avec un point pour la temperature actuelle.</summary>
public sealed class RangeBar : FrameworkElement
{
    public double Low { get; set; }
    public double High { get; set; } = 1;
    public double Min { get; set; }
    public double Max { get; set; }
    public double? Current { get; set; }

    public RangeBar() { Height = 8; VerticalAlignment = VerticalAlignment.Center; }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || High <= Low) return;
        var track = ChartPaint.ColorOf(this, "SurfaceHighest", Colors.DimGray);
        dc.DrawRoundedRectangle(ChartPaint.Solid(track, 0.7), null, new Rect(0, 0, w, h), h / 2, h / 2);
        double x0 = (Min - Low) / (High - Low) * w, x1 = (Max - Low) / (High - Low) * w;
        x0 = Math.Clamp(x0, 0, w - h); x1 = Math.Clamp(Math.Max(x1, x0 + h), h, w);
        var a = ChartPaint.ColorOf(this, "Secondary", Colors.LightBlue);
        var b = ChartPaint.ColorOf(this, "Tertiary", Colors.Orange);
        // le degrade couvre toute la semaine : une journee froide est plus « Secondary », une chaude plus « Tertiary »
        var grad = new LinearGradientBrush(new GradientStopCollection { new(a, 0), new(ChartPaint.ColorOf(this, "Primary", Colors.White), 0.5), new(b, 1) },
            new Point(-x0 / Math.Max(1, x1 - x0), 0), new Point((w - x0) / Math.Max(1, x1 - x0), 0));
        grad.Freeze();
        dc.DrawRoundedRectangle(grad, null, new Rect(x0, 0, x1 - x0, h), h / 2, h / 2);
        if (Current is double c)
        {
            double cx = Math.Clamp((c - Low) / (High - Low) * w, h / 2, w - h / 2);
            var ring = new Pen(ChartPaint.Solid(ChartPaint.ColorOf(this, "SurfaceContainer", Colors.Black)), 2);
            dc.DrawEllipse(ChartPaint.Solid(ChartPaint.ColorOf(this, "OnSurface", Colors.White)), ring, new Point(cx, h / 2), h / 2 + 1.5, h / 2 + 1.5);
        }
    }
}

/// <summary>Defilement horizontal doux a la molette et en glissant (previsions heure par heure).</summary>
public static class SmoothScroll
{
    public static void Horizontal(ScrollViewer sv)
    {
        double target = 0;
        bool running = false;
        void Step(object? s, EventArgs e)
        {
            double cur = sv.HorizontalOffset;
            double next = cur + (target - cur) * 0.22;
            if (Math.Abs(target - next) < 0.5) next = target;
            sv.ScrollToHorizontalOffset(next);
            if (next == target) { CompositionTarget.Rendering -= Step; running = false; }
        }
        void Go(double to)
        {
            target = Math.Clamp(to, 0, sv.ScrollableWidth);
            if (Motion.Scale <= 0) { sv.ScrollToHorizontalOffset(target); return; }
            if (!running) { running = true; CompositionTarget.Rendering += Step; }
        }
        sv.PreviewMouseWheel += (_, e) =>
        {
            if (sv.ScrollableWidth <= 0) return;
            Go((running ? target : sv.HorizontalOffset) - e.Delta * 0.9);
            e.Handled = true;
        };
        Point? grab = null; double from = 0;
        sv.PreviewMouseLeftButtonDown += (_, e) => { grab = e.GetPosition(sv); from = sv.HorizontalOffset; };
        sv.PreviewMouseMove += (_, e) =>
        {
            if (grab is not { } g || e.LeftButton != MouseButtonState.Pressed) { grab = null; return; }
            double dx = e.GetPosition(sv).X - g.X;
            if (Math.Abs(dx) < 3 && !sv.IsMouseCaptured) return;
            if (!sv.IsMouseCaptured) sv.CaptureMouse();
            target = Math.Clamp(from - dx, 0, sv.ScrollableWidth);
            sv.ScrollToHorizontalOffset(target);
        };
        sv.PreviewMouseLeftButtonUp += (_, _) => { grab = null; if (sv.IsMouseCaptured) sv.ReleaseMouseCapture(); };
        sv.Tag = (Action<double>)(dx => Go((running ? target : sv.HorizontalOffset) + dx));
    }

    /// <summary>Fait defiler de dx pixels (boutons fleches).</summary>
    public static void By(ScrollViewer sv, double dx) { if (sv.Tag is Action<double> go) go(dx); }
}
