using WenexaShell.Core;

namespace WenexaShell.Wm;

/// <summary>
/// Disposition dwindle de Hyprland : un arbre binaire. Une nouvelle fenetre coupe en deux la fenetre qui a le focus
/// (cote par cote si elle est plus large que haute, sinon l'une sous l'autre) ; les autres ne bougent pas.
/// Fermer une fenetre rend sa place a sa voisine. Le sens de chaque coupe est garde (preserve_split).
/// </summary>
public sealed class DwindleNode
{
    public ManagedWindow? Window;
    public DwindleNode? A, B, Parent;
    public bool SideBySide;
    public double Ratio = 0.5;
    public bool IsLeaf => Window != null;

    public IEnumerable<DwindleNode> Leaves()
    {
        if (IsLeaf) { yield return this; yield break; }
        if (A != null) foreach (var l in A.Leaves()) yield return l;
        if (B != null) foreach (var l in B.Leaves()) yield return l;
    }
}

public static class Dwindle
{
    /// <summary>Met l'arbre du bureau en accord avec ses fenetres en tuiles, puis calcule leurs places.</summary>
    public static Dictionary<ManagedWindow, Native.RECT> Layout(Workspace ws, List<ManagedWindow> tiles, Native.RECT area, int gap)
    {
        var set = tiles.ToHashSet();
        // fenetres parties
        if (ws.Tree != null)
            foreach (var leaf in ws.Tree.Leaves().ToList())
                if (!set.Contains(leaf.Window!)) Remove(ws, leaf);
        // nouvelles fenetres : elles coupent la fenetre active (ou la derniere)
        var present = ws.Tree?.Leaves().Select(l => l.Window!).ToHashSet() ?? new HashSet<ManagedWindow>();
        foreach (var w in tiles)
        {
            if (present.Contains(w)) continue;
            Insert(ws, w, area, gap);
            present.Add(w);
        }
        var res = new Dictionary<ManagedWindow, Native.RECT>();
        if (ws.Tree != null) Compute(ws.Tree, area, gap, res);
        return res;
    }

    private static void Insert(Workspace ws, ManagedWindow w, Native.RECT area, int gap)
    {
        var leaf = new DwindleNode { Window = w };
        if (ws.Tree == null) { ws.Tree = leaf; return; }
        var leaves = ws.Tree.Leaves().ToList();
        var rects = new Dictionary<ManagedWindow, Native.RECT>();
        Compute(ws.Tree, area, gap, rects);
        // comme Hyprland : on coupe la fenetre qui est sous la souris, du cote ou est la souris
        Native.GetCursorPos(out var cur);
        bool mouseInside = cur.X >= area.Left && cur.X < area.Right && cur.Y >= area.Top && cur.Y < area.Bottom;
        DwindleNode? target = null;
        if (mouseInside)
            target = leaves.FirstOrDefault(l => rects.TryGetValue(l.Window!, out var lr) && cur.X >= lr.Left && cur.X < lr.Right && cur.Y >= lr.Top && cur.Y < lr.Bottom);
        // sinon la fenetre qui avait le focus avant celle-ci (celle-ci vient souvent de le prendre)
        target ??= leaves.FirstOrDefault(l => l.Window == ws.PreviousFocus) ?? leaves.FirstOrDefault(l => l.Window == ws.Focused) ?? leaves[^1];
        var r = rects.TryGetValue(target.Window!, out var rr) ? rr : area;

        var split = new DwindleNode { SideBySide = r.Width >= r.Height, Parent = target.Parent };
        if (target.Parent == null) ws.Tree = split;
        else if (target.Parent.A == target) target.Parent.A = split;
        else target.Parent.B = split;
        // la nouvelle fenetre prend la moitie ou se trouve la souris (a droite / en bas sinon)
        bool first = mouseInside && (split.SideBySide ? cur.X < (r.Left + r.Right) / 2 : cur.Y < (r.Top + r.Bottom) / 2)
                     && cur.X >= r.Left && cur.X < r.Right && cur.Y >= r.Top && cur.Y < r.Bottom;
        if (first) { split.A = leaf; split.B = target; }
        else { split.A = target; split.B = leaf; }
        target.Parent = split; leaf.Parent = split;
    }

    private static void Remove(Workspace ws, DwindleNode leaf)
    {
        var parent = leaf.Parent;
        if (parent == null) { ws.Tree = null; return; }
        var sibling = parent.A == leaf ? parent.B! : parent.A!;
        sibling.Parent = parent.Parent;
        if (parent.Parent == null) ws.Tree = sibling;
        else if (parent.Parent.A == parent) parent.Parent.A = sibling;
        else parent.Parent.B = sibling;
    }

    private static void Compute(DwindleNode n, Native.RECT r, int gap, Dictionary<ManagedWindow, Native.RECT> res)
    {
        if (n.IsLeaf) { res[n.Window!] = r; return; }
        Native.RECT a, b;
        if (n.SideBySide)
        {
            int w = (int)Math.Round((r.Width - gap) * n.Ratio);
            a = new Native.RECT(r.Left, r.Top, r.Left + w, r.Bottom);
            b = new Native.RECT(r.Left + w + gap, r.Top, r.Right, r.Bottom);
        }
        else
        {
            int h = (int)Math.Round((r.Height - gap) * n.Ratio);
            a = new Native.RECT(r.Left, r.Top, r.Right, r.Top + h);
            b = new Native.RECT(r.Left, r.Top + h + gap, r.Right, r.Bottom);
        }
        if (n.A != null) Compute(n.A, a, gap, res);
        if (n.B != null) Compute(n.B, b, gap, res);
    }

    public static void Swap(Workspace ws, ManagedWindow a, ManagedWindow b)
    {
        if (ws.Tree == null) return;
        var la = ws.Tree.Leaves().FirstOrDefault(l => l.Window == a);
        var lb = ws.Tree.Leaves().FirstOrDefault(l => l.Window == b);
        if (la == null || lb == null) return;
        (la.Window, lb.Window) = (lb.Window, la.Window);
    }

    /// <summary>Agrandit (delta &gt; 0) la fenetre dans sa coupe la plus proche. Renvoie le noeud modifie.</summary>
    public static DwindleNode? Resize(Workspace ws, ManagedWindow w, double delta)
    {
        var leaf = ws.Tree?.Leaves().FirstOrDefault(l => l.Window == w);
        if (leaf?.Parent is not { } p) return null;
        double sign = p.A == leaf || (p.A != null && p.A.Leaves().Any(l => l.Window == w)) ? 1 : -1;
        p.Ratio = Math.Clamp(p.Ratio + sign * delta, 0.15, 0.85);
        return p;
    }

    /// <summary>
    /// Donne plus de place a une fenetre qui ne peut pas retrecir assez (taille minimale de l'appli) :
    /// on deplace la coupe la plus proche dans le bon sens, comme si on tirait la separation. Faux si impossible.
    /// </summary>
    public static bool Grow(Workspace ws, ManagedWindow w, bool wider, bool taller)
    {
        var node = ws.Tree?.Leaves().FirstOrDefault(l => l.Window == w);
        while (node?.Parent is { } p)
        {
            if (p.SideBySide ? wider : taller)
            {
                if (p.A == node && p.Ratio < 0.8) { p.Ratio = Math.Min(0.8, p.Ratio + 0.08); return true; }
                if (p.B == node && p.Ratio > 0.2) { p.Ratio = Math.Max(0.2, p.Ratio - 0.08); return true; }
            }
            node = p;
        }
        return false;
    }

    /// <summary>Coupe parente de la fenetre et le sens du redimensionnement (pour la souris).</summary>
    public static (DwindleNode? Node, double Sign) Parent(Workspace ws, ManagedWindow w)
    {
        var leaf = ws.Tree?.Leaves().FirstOrDefault(l => l.Window == w);
        if (leaf?.Parent is not { } p) return (null, 1);
        return (p, p.A == leaf ? 1 : -1);
    }
}
