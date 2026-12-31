using System.IO;
using System.Text.Json;

namespace WenexaShell.Core;

/// <summary>
/// Ce que le shell a modifie et doit remettre en place, meme apres un plantage
/// ("WenexaShell.exe --recover").
/// </summary>
public sealed class SafetyState
{
    public List<long> Hidden { get; set; } = [];
    public List<long> Layered { get; set; } = [];
    public List<long> Bordered { get; set; } = [];
    public int? TaskbarStateBefore { get; set; }
    public bool TaskbarHidden { get; set; }
    public List<int[]> WorkAreasBefore { get; set; } = [];

    private static readonly object Gate = new();
    private static SafetyState? _current;
    private static bool _dirty;
    private static Timer? _flush;

    public static SafetyState Current
    {
        get
        {
            lock (Gate) return _current ??= LoadFile() ?? new SafetyState();
        }
    }

    public static SafetyState? LoadFile()
    {
        try
        {
            return File.Exists(Paths.StateFile)
                ? JsonSerializer.Deserialize<SafetyState>(File.ReadAllText(Paths.StateFile), ShellConfig.Json)
                : null;
        }
        catch { return null; }
    }

    /// <summary>Note un changement ; le fichier est ecrit peu apres (regroupe).</summary>
    public static void Changed()
    {
        lock (Gate)
        {
            _dirty = true;
            _flush ??= new Timer(_ => Flush(), null, 300, Timeout.Infinite);
            _flush.Change(300, Timeout.Infinite);
        }
    }

    public static void Flush()
    {
        lock (Gate)
        {
            if (!_dirty || _current == null) return;
            _dirty = false;
            try
            {
                Directory.CreateDirectory(Paths.DataDir);
                File.WriteAllText(Paths.StateFile, JsonSerializer.Serialize(_current, ShellConfig.Json));
            }
            catch (InvalidOperationException)
            {
                // liste modifiee pendant l'ecriture : on reessaie un peu plus tard
                _dirty = true;
                _flush?.Change(300, Timeout.Infinite);
            }
            catch (Exception ex) { Log.Error("Ecriture de state.json", ex); }
        }
    }

    public static void Clear()
    {
        lock (Gate)
        {
            _current = new SafetyState();
            _dirty = false;
            try { File.Delete(Paths.StateFile); } catch { }
        }
    }

    /// <summary>Remet tout en ordre a partir du fichier (utilise par --recover et au demarrage).</summary>
    public static int RecoverFromFile()
    {
        var s = LoadFile();
        if (s == null) return 0;
        int n = 0;
        foreach (long h in s.Hidden)
        {
            var hwnd = new IntPtr(h);
            if (Native.IsWindow(hwnd)) { Native.ShowWindow(hwnd, Native.SW_SHOWNA); n++; }
        }
        foreach (long h in s.Layered)
        {
            var hwnd = new IntPtr(h);
            if (!Native.IsWindow(hwnd)) continue;
            Native.SetLayeredWindowAttributes(hwnd, 0, 255, Native.LWA_ALPHA);
            long ex = Native.ExStyle(hwnd) & ~Native.WS_EX_LAYERED;
            Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr(ex));
        }
        foreach (long h in s.Bordered)
        {
            var hwnd = new IntPtr(h);
            if (!Native.IsWindow(hwnd)) continue;
            uint c = Native.DWMWA_COLOR_DEFAULT;
            Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_BORDER_COLOR, ref c, 4);
            Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_CAPTION_COLOR, ref c, 4);
            Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_TEXT_COLOR, ref c, 4);
        }
        Services.Taskbar.RestoreFrom(s);
        foreach (var wa in s.WorkAreasBefore)
        {
            if (wa.Length != 4) continue;
            var r = new Native.RECT(wa[0], wa[1], wa[2], wa[3]);
            Native.SystemParametersInfo(Native.SPI_SETWORKAREA, 0, ref r, Native.SPIF_SENDCHANGE);
        }
        Clear();
        return n;
    }
}
