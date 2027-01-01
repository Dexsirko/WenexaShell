using System.IO;
using WenexaShell.Core;

namespace WenexaShell.Wm;

public sealed class ManagedWindow
{
    public required IntPtr Handle { get; init; }
    public required string Process { get; init; }
    public required string ClassName { get; init; }
    public string? ExePath { get; init; }
    public bool Floating { get; set; }
    public Workspace? Workspace { get; set; }
    public Native.RECT? LastTarget { get; set; }

    // Decorations appliquees par le shell (pour pouvoir les retirer)
    public byte Alpha { get; set; } = 255;
    public bool WeMadeLayered { get; set; }
    public bool LayeredByApp { get; set; }
    public bool BorderSet { get; set; }
    public bool? BorderFocused { get; set; }
    public bool CaptionSet { get; set; }
    public bool BackdropSet { get; set; }
    public int DriftFixes { get; set; }
    /// <summary>Nouvelle fenetre : elle apparait en grandissant et en fondu a sa place.</summary>
    public bool PopIn { get; set; }
    /// <summary>Jeu en plein ecran sans bordure : jamais deplace ni rendu transparent, reduit quand on change de bureau.</summary>
    public bool Game { get; set; }
    /// <summary>Passee en flottante toute seule (trop grande pour sa tuile).</summary>
    public bool AutoFloated { get; set; }
    /// <summary>Nombre d'agrandissements de sa part de l'arbre tentes pour qu'elle tienne dans sa tuile.</summary>
    public int FitTries { get; set; }
    public DateTime ManagedAt { get; init; } = DateTime.UtcNow;

    public string Title => Native.WindowTitle(Handle);
}

public sealed class Workspace
{
    public Workspace(int id, string layout, double ratio, string? special = null) { Id = id; Layout = layout; Ratio = ratio; Special = special; }

    public int Id { get; }
    /// <summary>Nom du bureau special (music, chat, term...) ; null pour un bureau normal.</summary>
    public string? Special { get; }
    public bool IsSpecial => Special != null;
    public List<ManagedWindow> Windows { get; } = [];
    private ManagedWindow? _focused;
    public ManagedWindow? Focused { get => _focused; set { if (value != _focused) { PreviousFocus = _focused; _focused = value; } } }
    /// <summary>Fenetre qui avait le focus juste avant (une nouvelle fenetre coupe celle-ci, comme Hyprland).</summary>
    public ManagedWindow? PreviousFocus { get; private set; }
    public DwindleNode? Tree { get; set; }
    public ManagedWindow? Fullscreen { get; set; }
    /// <summary>Fenetre agrandie : toute la zone du bureau, par-dessus les autres tuiles (la barre reste).</summary>
    public ManagedWindow? Maximized { get; set; }
    public MonitorState? Monitor { get; set; }
    public string Layout { get; set; }
    public double Ratio { get; set; }

    public bool IsVisible => Monitor != null && (Monitor.Active == this || Monitor.Special == this);
    public IEnumerable<ManagedWindow> Tiled => Windows.Where(w => !w.Floating && !Native.IsIconic(w.Handle));
}

public sealed class MonitorState
{
    public required IntPtr Handle { get; init; }
    public required Native.RECT Bounds { get; set; }
    public required string Device { get; init; }
    public double Scale { get; set; } = 1;
    /// <summary>Zone disponible pour les fenetres (sans la barre ni le cadre).</summary>
    public Native.RECT TileArea { get; set; }
    public Workspace? Active { get; set; }
    /// <summary>Bureau special affiche par-dessus (ou null).</summary>
    public Workspace? Special { get; set; }
    public bool FullscreenApp { get; set; }
}

public static class WindowRules
{
    private static readonly Dictionary<uint, (string Name, string? Path)> ProcCache = new();

    public static (string Name, string? Path) ProcessOf(uint pid)
    {
        lock (ProcCache)
        {
            if (ProcCache.TryGetValue(pid, out var v)) return v;
            string? path = Native.ProcessPath(pid);
            var name = path != null ? System.IO.Path.GetFileNameWithoutExtension(path) : "";
            if (ProcCache.Count > 500) ProcCache.Clear();
            return ProcCache[pid] = (name, path);
        }
    }

    public static bool Matches(IEnumerable<string> rules, string process, string cls, string title)
    {
        foreach (var rule in rules)
        {
            int i = rule.IndexOf(':');
            if (i <= 0) continue;
            string kind = rule[..i].Trim().ToLowerInvariant(), value = rule[(i + 1)..].Trim();
            if (value.Length == 0) continue;
            bool hit = kind switch
            {
                "process" => string.Equals(process, value, StringComparison.OrdinalIgnoreCase)
                             || string.Equals(process + ".exe", value, StringComparison.OrdinalIgnoreCase),
                "class" => string.Equals(cls, value, StringComparison.OrdinalIgnoreCase),
                "title" => title.Contains(value, StringComparison.OrdinalIgnoreCase),
                _ => false,
            };
            if (hit) return true;
        }
        return false;
    }

    public static readonly HashSet<string> IgnoredClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow",
        "XamlExplorerHostIslandWindow", "ForegroundStaging", "MultitaskingViewFrame", "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland", "Xaml_WindowedPopupClass", "PopupHost", "Windows.Internal.Shell.TabProxyWindow",
        "TaskListThumbnailWnd", "tooltips_class32", "SysShadow", "IME", "MSCTFIME UI", "ThumbnailDeviceHelperWnd",
    };

    public static readonly HashSet<string> IgnoredProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "SearchApp", "TextInputHost", "LockApp",
        "Widgets", "WidgetBoard", "ShellHost", "GameBar", "GameBarFTServer", "SnippingTool", "ScreenClippingHost",
        "PeopleExperienceHost", "MotionWM", "caelestia-win", "caelestia-shell",
    };

    /// <summary>Fenetres qui deviennent invisibles ou noires si on les rend transparentes (UWP, WinUI).</summary>
    public static readonly HashSet<string> NoAlphaClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "ApplicationFrameWindow", "WinUIDesktopWin32WindowClass", "Windows.UI.Core.CoreWindow", "Notepad",
    };

    public static readonly HashSet<string> NoAlphaProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "ApplicationFrameHost", "SystemSettings", "Notepad", "mspaint", "Photos", "WindowsTerminal",
    };
}

public static class Layouts
{
    public static List<Native.RECT> Compute(string layout, Native.RECT area, int n, double ratio, int gap)
        => layout.Equals("master", StringComparison.OrdinalIgnoreCase) ? Master(area, n, ratio, gap) : Dwindle(area, n, ratio, gap);

    /// <summary>Comme Hyprland : chaque fenetre coupe la place restante en deux, dans le sens le plus long.</summary>
    public static List<Native.RECT> Dwindle(Native.RECT area, int n, double ratio, int gap)
    {
        var res = new List<Native.RECT>(n);
        var r = area;
        for (int i = 0; i < n; i++)
        {
            if (i == n - 1) { res.Add(r); break; }
            double rt = i == 0 ? ratio : 0.5;
            if (r.Width >= r.Height)
            {
                int w = (int)Math.Round((r.Width - gap) * rt);
                res.Add(new Native.RECT(r.Left, r.Top, r.Left + w, r.Bottom));
                r = new Native.RECT(r.Left + w + gap, r.Top, r.Right, r.Bottom);
            }
            else
            {
                int h = (int)Math.Round((r.Height - gap) * rt);
                res.Add(new Native.RECT(r.Left, r.Top, r.Right, r.Top + h));
                r = new Native.RECT(r.Left, r.Top + h + gap, r.Right, r.Bottom);
            }
        }
        return res;
    }

    /// <summary>Une grande fenetre a gauche, les autres empilees a droite.</summary>
    public static List<Native.RECT> Master(Native.RECT area, int n, double ratio, int gap)
    {
        var res = new List<Native.RECT>(n);
        if (n == 0) return res;
        if (n == 1) { res.Add(area); return res; }
        int mw = (int)Math.Round((area.Width - gap) * ratio);
        res.Add(new Native.RECT(area.Left, area.Top, area.Left + mw, area.Bottom));
        int x = area.Left + mw + gap, count = n - 1;
        int h = (area.Height - gap * (count - 1)) / count;
        for (int i = 0; i < count; i++)
        {
            int top = area.Top + i * (h + gap);
            int bottom = i == count - 1 ? area.Bottom : top + h;
            res.Add(new Native.RECT(x, top, area.Right, bottom));
        }
        return res;
    }
}
