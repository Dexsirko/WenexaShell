using System.Diagnostics;
using System.Windows.Media;
using WenexaShell.Core;

namespace WenexaShell.Wm;

/// <summary>Deplace les fenetres en douceur (interpolation image par image, sans bloquer les applis).</summary>
public sealed class WindowAnimator
{
    private sealed class Anim
    {
        public Native.RECT From, To, Current;
        public long Start;
    }

    private readonly Dictionary<IntPtr, Anim> _anims = new();
    private bool _hooked;
    public int DurationMs { get; set; } = 160;
    public bool Enabled { get; set; } = true;

    private const uint Flags = Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER | Native.SWP_ASYNCWINDOWPOS;

    public void MoveTo(IntPtr h, Native.RECT from, Native.RECT to, bool animate)
    {
        if (!Enabled || !animate || DurationMs <= 0)
        {
            _anims.Remove(h);
            Native.SetWindowPos(h, IntPtr.Zero, to.Left, to.Top, to.Width, to.Height, Flags);
            return;
        }
        if (_anims.TryGetValue(h, out var a))
        {
            if (a.To.Equals(to)) return;
            from = a.Current;
        }
        _anims[h] = new Anim { From = from, To = to, Current = from, Start = Stopwatch.GetTimestamp() };
        if (!_hooked) { CompositionTarget.Rendering += OnFrame; _hooked = true; }
    }

    public void Cancel(IntPtr h) => _anims.Remove(h);
    public bool IsAnimating(IntPtr h) => _anims.ContainsKey(h);

    private static int Lerp(int a, int b, double t) => (int)Math.Round(a + (b - a) * t);

    private void OnFrame(object? sender, EventArgs e)
    {
        long now = Stopwatch.GetTimestamp();
        var done = new List<IntPtr>();
        foreach (var (h, a) in _anims)
        {
            double t = Math.Min(1, (now - a.Start) * 1000.0 / Stopwatch.Frequency / DurationMs);
            double k = 1 - Math.Pow(1 - t, 3); // ease-out cubique
            var r = t >= 1 ? a.To : new Native.RECT(
                Lerp(a.From.Left, a.To.Left, k), Lerp(a.From.Top, a.To.Top, k),
                Lerp(a.From.Right, a.To.Right, k), Lerp(a.From.Bottom, a.To.Bottom, k));
            a.Current = r;
            if (!Native.IsWindow(h)) { done.Add(h); continue; }
            Native.SetWindowPos(h, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, Flags);
            if (t >= 1) done.Add(h);
        }
        foreach (var h in done) _anims.Remove(h);
        if (_anims.Count == 0) { CompositionTarget.Rendering -= OnFrame; _hooked = false; }
    }
}
