using System.Runtime.InteropServices;
using WenexaShell.Core;

namespace WenexaShell.Services;

/// <summary>Masque ou remet la barre des taches de Windows.</summary>
public static class Taskbar
{
    private static string _mode = "keep";

    private static IEnumerable<IntPtr> TrayWindows()
    {
        var main = Native.FindWindow("Shell_TrayWnd", null);
        if (main != IntPtr.Zero) yield return main;
        IntPtr h = IntPtr.Zero;
        while ((h = Native.FindWindowEx(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero) yield return h;
    }

    private static uint GetState(IntPtr tray)
    {
        var d = new Native.APPBARDATA { cbSize = Marshal.SizeOf<Native.APPBARDATA>(), hWnd = tray };
        return (uint)Native.SHAppBarMessage(Native.ABM_GETSTATE, ref d);
    }

    private static void SetState(IntPtr tray, uint state)
    {
        var d = new Native.APPBARDATA { cbSize = Marshal.SizeOf<Native.APPBARDATA>(), hWnd = tray, lParam = new IntPtr(state) };
        Native.SHAppBarMessage(Native.ABM_SETSTATE, ref d);
    }

    public static void Apply(string mode)
    {
        _mode = mode.ToLowerInvariant();
        var tray = Native.FindWindow("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero) return;
        var st = SafetyState.Current;

        if (_mode is "autohide" or "hide")
        {
            if (st.TaskbarStateBefore == null)
            {
                st.TaskbarStateBefore = (int)GetState(tray);
                SafetyState.Changed();
            }
            if ((GetState(tray) & Native.ABS_AUTOHIDE) == 0) SetState(tray, Native.ABS_AUTOHIDE);
        }
        if (_mode == "hide")
        {
            st.TaskbarHidden = true;
            SafetyState.Changed();
        }
        Maintain();
        if (_mode == "keep") Restore();
    }

    private static DateTime _peekUntil;

    /// <summary>Montre la barre des taches un moment (zone de notification, applis epinglees), puis la recache.</summary>
    public static void Peek(int seconds = 10)
    {
        _peekUntil = DateTime.UtcNow.AddSeconds(seconds);
        foreach (var h in TrayWindows()) Native.ShowWindow(h, Native.SW_SHOWNA);
        var tray = Native.FindWindow("Shell_TrayWnd", null);
        if (tray != IntPtr.Zero) Native.ForceForeground(tray);
    }

    public static bool Hidden => _mode == "hide";

    /// <summary>Appele regulierement : Windows reaffiche parfois la barre.</summary>
    public static void Maintain()
    {
        if (_mode != "hide" || DateTime.UtcNow < _peekUntil) return;
        foreach (var h in TrayWindows())
            if (Native.IsWindowVisible(h)) Native.ShowWindow(h, Native.SW_HIDE);
    }

    public static void Restore() => RestoreFrom(SafetyState.Current);

    public static void RestoreFrom(SafetyState st)
    {
        if (st.TaskbarHidden)
        {
            foreach (var h in TrayWindows()) Native.ShowWindow(h, Native.SW_SHOWNA);
            st.TaskbarHidden = false;
        }
        else
        {
            foreach (var h in TrayWindows())
                if (!Native.IsWindowVisible(h)) Native.ShowWindow(h, Native.SW_SHOWNA);
        }
        if (st.TaskbarStateBefore is int before)
        {
            var tray = Native.FindWindow("Shell_TrayWnd", null);
            if (tray != IntPtr.Zero) SetState(tray, (uint)before);
            st.TaskbarStateBefore = null;
        }
        _mode = "keep";
    }
}
