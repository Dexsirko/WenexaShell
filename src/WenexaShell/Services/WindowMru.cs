using WenexaShell.Core;
using WenexaShell.Wm;

namespace WenexaShell.Services;

/// <summary>
/// Ordre d'utilisation des fenetres (la plus recente d'abord), pour le selecteur Alt+Tab du shell.
/// Suit le focus du gestionnaire de fenetres ; les fenetres jamais focalisees suivent, dans l'ordre d'empilement.
/// A utiliser sur le fil de l'interface.
/// </summary>
public sealed class WindowMru : IDisposable
{
    private readonly WindowManager _wm;
    private readonly List<IntPtr> _order = new();
    private IntPtr _last;

    public WindowMru(WindowManager wm)
    {
        _wm = wm;
        _wm.Changed += OnChanged;
        // depart : ordre d'empilement actuel (la fenetre du dessus d'abord)
        foreach (var w in ByZOrder(_wm.AllWindows.ToList())) _order.Add(w.Handle);
        OnChanged();
    }

    private void OnChanged()
    {
        var f = _wm.Focused?.Handle ?? IntPtr.Zero;
        if (f == IntPtr.Zero || f == _last) return;
        _last = f;
        _order.Remove(f);
        _order.Insert(0, f);
        if (_order.Count > 200) _order.RemoveRange(200, _order.Count - 200);
    }

    /// <summary>Fenetres gerees, de la plus recemment utilisee a la plus ancienne.</summary>
    public List<ManagedWindow> Ordered()
    {
        var map = new Dictionary<IntPtr, ManagedWindow>();
        foreach (var w in _wm.AllWindows)
            if (Native.IsWindow(w.Handle)) map[w.Handle] = w;
        _order.RemoveAll(h => !map.ContainsKey(h));
        var res = new List<ManagedWindow>(map.Count);
        var seen = new HashSet<IntPtr>();
        foreach (var h in _order) { res.Add(map[h]); seen.Add(h); }
        var rest = map.Values.Where(w => !seen.Contains(w.Handle)).ToList();
        foreach (var w in ByZOrder(rest)) { res.Add(w); _order.Add(w.Handle); }
        return res;
    }

    /// <summary>Tri par ordre d'empilement Windows (EnumWindows va du dessus vers le dessous).</summary>
    public static List<ManagedWindow> ByZOrder(List<ManagedWindow> list)
    {
        if (list.Count < 2) return list;
        var rank = new Dictionary<IntPtr, int>();
        int i = 0;
        Native.EnumWindows((h, _) => { rank[h] = i++; return true; }, IntPtr.Zero);
        return list.OrderBy(w => rank.TryGetValue(w.Handle, out int r) ? r : int.MaxValue).ToList();
    }

    public void Dispose() => _wm.Changed -= OnChanged;
}
