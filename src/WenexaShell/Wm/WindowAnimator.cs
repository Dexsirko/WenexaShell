using System.Diagnostics;
using System.Windows.Media;
using WenexaShell.Core;

namespace WenexaShell.Wm;

/// <summary>
/// Deplace les fenetres en douceur (interpolation image par image, sans bloquer les applis),
/// avec les courbes de Caelestia, et peut faire un fondu (transparence de la fenetre).
/// </summary>
public sealed class WindowAnimator
{
    private sealed class Anim
    {
        public Native.RECT From, To, Current;
        public long Start;
        public double Duration;
        public IEasingCurve Curve = null!;
        public byte? AlphaFrom, AlphaTo;
        public Action? Done;
    }

    public interface IEasingCurve { double Ease(double t); }
    private sealed class Curve(System.Windows.Media.Animation.IEasingFunction f) : IEasingCurve { public double Ease(double t) => f.Ease(t); }
    private static readonly IEasingCurve Decel = new Curve(Motion.EmphasizedDecel);
    private static readonly IEasingCurve Std = new Curve(Motion.Standard);
    private static readonly IEasingCurve Accel = new Curve(Motion.EmphasizedAccel);

    private readonly Dictionary<IntPtr, Anim> _anims = new();
    private bool _hooked;
    public int DurationMs { get; set; } = 320;
    public bool Enabled { get; set; } = true;

    private const uint Flags = Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER | Native.SWP_ASYNCWINDOWPOS;

    public enum Kind { Move, In, Out }

    public void MoveTo(IntPtr h, Native.RECT from, Native.RECT to, bool animate, Kind kind = Kind.Move,
                       byte? alphaFrom = null, byte? alphaTo = null, Action? done = null, double durationFactor = 1)
    {
        if (!Enabled || !animate || DurationMs <= 0)
        {
            _anims.Remove(h);
            Native.SetWindowPos(h, IntPtr.Zero, to.Left, to.Top, to.Width, to.Height, Flags);
            if (alphaTo is { } at) Native.SetLayeredWindowAttributes(h, 0, at, Native.LWA_ALPHA);
            done?.Invoke();
            return;
        }
        if (_anims.TryGetValue(h, out var a))
        {
            if (a.To.Equals(to) && alphaTo == null && done == null) return;
            from = a.Current;
            a.Done?.Invoke();
        }
        _anims[h] = new Anim
        {
            From = from, To = to, Current = from, Start = Stopwatch.GetTimestamp(),
            Duration = DurationMs * durationFactor,
            Curve = kind switch { Kind.In => Decel, Kind.Out => Accel, _ => Std },
            AlphaFrom = alphaFrom, AlphaTo = alphaTo, Done = done,
        };
        if (alphaFrom is { } af) Native.SetLayeredWindowAttributes(h, 0, af, Native.LWA_ALPHA);
        if (!_hooked) { CompositionTarget.Rendering += OnFrame; _hooked = true; }
    }

    public void Cancel(IntPtr h) => _anims.Remove(h);
    public bool IsAnimating(IntPtr h) => _anims.ContainsKey(h);

    private static int Lerp(int a, int b, double t) => (int)Math.Round(a + (b - a) * t);

    private void OnFrame(object? sender, EventArgs e)
    {
        long now = Stopwatch.GetTimestamp();
        var done = new List<(IntPtr, Anim)>();
        foreach (var (h, a) in _anims)
        {
            double t = Math.Min(1, (now - a.Start) * 1000.0 / Stopwatch.Frequency / Math.Max(1, a.Duration));
            double k = a.Curve.Ease(t);
            var r = t >= 1 ? a.To : new Native.RECT(
                Lerp(a.From.Left, a.To.Left, k), Lerp(a.From.Top, a.To.Top, k),
                Lerp(a.From.Right, a.To.Right, k), Lerp(a.From.Bottom, a.To.Bottom, k));
            if (!Native.IsWindow(h)) { done.Add((h, a)); continue; }
            if (!r.Equals(a.Current) || t >= 1)
                Native.SetWindowPos(h, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, Flags);
            a.Current = r;
            if (a.AlphaFrom is { } af && a.AlphaTo is { } at)
                Native.SetLayeredWindowAttributes(h, 0, (byte)Math.Round(af + (at - af) * Math.Min(1, t * 1.6)), Native.LWA_ALPHA);
            if (t >= 1) done.Add((h, a));
        }
        foreach (var (h, a) in done) { if (_anims.TryGetValue(h, out var cur) && cur == a) _anims.Remove(h); a.Done?.Invoke(); }
        if (_anims.Count == 0) { CompositionTarget.Rendering -= OnFrame; _hooked = false; }
    }
}
