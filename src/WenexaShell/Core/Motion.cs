using System.Windows.Media.Animation;

namespace WenexaShell.Core;

/// <summary>Courbe de Bezier cubique (comme en CSS / Hyprland), utilisable par WPF et par l'animateur de fenetres.</summary>
public sealed class CubicBezier : IEasingFunction
{
    private readonly double _x1, _y1, _x2, _y2;
    public CubicBezier(double x1, double y1, double x2, double y2) { _x1 = x1; _y1 = y1; _x2 = x2; _y2 = y2; }

    private static double B(double a, double b, double t) => 3 * a * (1 - t) * (1 - t) * t + 3 * b * (1 - t) * t * t + t * t * t;

    public double Ease(double t)
    {
        if (t <= 0) return 0;
        if (t >= 1) return 1;
        // on cherche s tel que x(s) = t (dichotomie : simple et toujours stable)
        double lo = 0, hi = 1, s = t;
        for (int i = 0; i < 24; i++)
        {
            s = (lo + hi) / 2;
            if (B(_x1, _x2, s) < t) lo = s; else hi = s;
        }
        return B(_y1, _y2, s);
    }
}

/// <summary>Courbes Material 3 utilisees par Caelestia (Hyprland : animations.lua).</summary>
public static class Motion
{
    /// <summary>Entrees : demarre vite, se pose en douceur.</summary>
    public static readonly CubicBezier EmphasizedDecel = new(0.05, 0.7, 0.1, 1);
    /// <summary>Sorties : part doucement, accelere.</summary>
    public static readonly CubicBezier EmphasizedAccel = new(0.3, 0, 0.8, 0.15);
    /// <summary>Deplacements.</summary>
    public static readonly CubicBezier Standard = new(0.2, 0, 0, 1);

    public static double Scale => App.Config?.Appearance.AnimationScale ?? 1;
    public static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms * Scale);
}
