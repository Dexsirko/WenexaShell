using System.Runtime.InteropServices;
using System.Windows.Media;
using WenexaShell.Core;
using WenexaShell.Wm;

namespace WenexaShell.Services;

/// <summary>Une fenetre d'appli vue par la barre (geree par le gestionnaire de fenetres ou non).</summary>
public sealed record AppWindow(IntPtr Handle, string Process, string? ExePath, string? AppUserModelId, ManagedWindow? Managed)
{
    public string Title => Native.WindowTitle(Handle);

    /// <summary>Cle de regroupement : l'appli (AppUserModelID pour les applis du Store, sinon l'exe).</summary>
    public string GroupKey => AppUserModelId is { Length: > 0 } id ? "aumid:" + id.ToLowerInvariant()
        : ExePath is { Length: > 0 } p ? p.ToLowerInvariant() : "proc:" + Process.ToLowerInvariant();
}

/// <summary>Fenetres d'applis ouvertes, icones et AppUserModelID (pour la barre).</summary>
public static class WindowApps
{
    private static readonly Dictionary<IntPtr, (string? Id, DateTime At)> AumidCache = new();

    /// <summary>AppUserModelID d'une fenetre (applis du Store, ou applis qui le declarent : Terminal, Spotify...).</summary>
    public static string? AppUserModelId(IntPtr h)
    {
        if (AumidCache.TryGetValue(h, out var c) && (DateTime.UtcNow - c.At).TotalSeconds < 30) return c.Id;
        string? id = null;
        try
        {
            var iid = typeof(IPropertyStore).GUID;
            if (SHGetPropertyStoreForWindow(h, ref iid, out var store) == 0 && store != null)
            {
                var key = new PROPERTYKEY { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };
                if (store.GetValue(ref key, out var pv) == 0)
                {
                    if (pv.vt == 31 /* VT_LPWSTR */ && pv.p != IntPtr.Zero) id = Marshal.PtrToStringUni(pv.p);
                    PropVariantClear(ref pv);
                }
                Marshal.ReleaseComObject(store);
            }
        }
        catch { }
        if (AumidCache.Count > 400) AumidCache.Clear();
        AumidCache[h] = (id, DateTime.UtcNow);
        return id;
    }

    /// <summary>Fenetres du gestionnaire de fenetres, ou (s'il est coupe) celles qu'Alt+Tab montrerait.</summary>
    public static List<AppWindow> List(WindowManager? wm)
    {
        var res = new List<AppWindow>();
        if (wm != null)
        {
            foreach (var w in wm.AllWindows)
            {
                if (!Native.IsWindow(w.Handle)) continue;
                res.Add(new AppWindow(w.Handle, w.Process, w.ExePath, NeedsAumid(w.Process) ? AppUserModelId(w.Handle) : null, w));
            }
            return res;
        }
        uint me = (uint)Environment.ProcessId;
        Native.EnumWindows((h, _) =>
        {
            try
            {
                if (!IsAppWindow(h)) return true;
                uint pid = Native.ProcessId(h);
                if (pid == me) return true;
                var (name, path) = WindowRules.ProcessOf(pid);
                if (name.Length == 0 || WindowRules.IgnoredProcesses.Contains(name)) return true;
                res.Add(new AppWindow(h, name, path, NeedsAumid(name) ? AppUserModelId(h) : null, null));
            }
            catch { }
            return true;
        }, IntPtr.Zero);
        return res;
    }

    /// <summary>Applis du Store dans ApplicationFrameHost : l'exe ne dit rien, il faut l'AppUserModelID.</summary>
    private static bool NeedsAumid(string process) => process.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase);

    /// <summary>Meme regle qu'Alt+Tab : visible, pas cachee par DWM, sans proprietaire (ou APPWINDOW), pas une fenetre outil.</summary>
    public static bool IsAppWindow(IntPtr h)
    {
        if (!Native.IsWindowVisible(h) || Native.IsCloaked(h)) return false;
        long ex = Native.ExStyle(h);
        bool app = (ex & Native.WS_EX_APPWINDOW) != 0;
        if ((ex & Native.WS_EX_TOOLWINDOW) != 0 && !app) return false;
        if ((ex & Native.WS_EX_NOACTIVATE) != 0 && !app) return false;
        if (Native.GetWindow(h, Native.GW_OWNER) != IntPtr.Zero && !app) return false;
        if (Native.GetWindowTextLength(h) == 0) return false;
        var cls = Native.ClassName(h);
        return !WindowRules.IgnoredClasses.Contains(cls);
    }

    private static readonly Dictionary<string, ImageSource?> IconCache = new();

    /// <summary>Icone d'une fenetre : pack d'icones (Papirus...) d'abord, puis l'icone de l'exe ou de l'appli du Store.</summary>
    public static ImageSource? Icon(AppWindow w, int size = 32)
    {
        string key = w.GroupKey + "|" + size;
        if (IconCache.TryGetValue(key, out var img) && img != null) return img;
        img = IconPacks.Find(null, w.Process, w.AppUserModelId, w.ExePath, size)
              ?? (w.AppUserModelId is { Length: > 0 } id ? ShellIcons.ForApp(id, 32) : null)
              ?? (w.ExePath != null ? ShellIcons.ForFile(w.ExePath, 32) : null);
        if (IconCache.Count > 300) IconCache.Clear();
        // pas mis en cache tant que le pack n'est pas pret (null) : on reessaiera
        if (img != null) IconCache[key] = img;
        return img;
    }

    /// <summary>A appeler quand le pack d'icones change.</summary>
    public static void ClearIcons() => IconCache.Clear();

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint c);
        [PreserveSig] int GetAt(uint i, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
        [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT pv);
        [PreserveSig] int Commit();
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PROPERTYKEY { public Guid fmtid; public uint pid; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPVARIANT { public ushort vt, r1, r2, r3; public IntPtr p; public IntPtr p2; }

    [DllImport("shell32.dll")] private static extern int SHGetPropertyStoreForWindow(IntPtr h, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PROPVARIANT pv);
}
