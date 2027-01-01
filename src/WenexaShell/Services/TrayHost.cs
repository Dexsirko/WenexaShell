using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WenexaShell.Core;

namespace WenexaShell.Services;

/// <summary>Une icone de la zone de notification (Discord, Steam, OneDrive...).</summary>
public sealed class TrayIcon
{
    public IntPtr HWnd { get; internal set; }
    public uint UID { get; internal set; }
    public Guid Guid { get; internal set; }
    public uint CallbackMessage { get; internal set; }
    /// <summary>Version du protocole (0, 3 ou 4) : change la forme des messages de souris.</summary>
    public uint Version { get; internal set; }
    public string Tip { get; internal set; } = "";
    public ImageSource? Image { get; internal set; }
    public bool Hidden { get; internal set; }
    public uint Pid { get; internal set; }
    public string Process { get; internal set; } = "";
    public string? ExePath { get; internal set; }
    /// <summary>Augmente a chaque changement (icone, info-bulle...) : l'interface ne redessine que ce qui a bouge.</summary>
    public int Revision { get; internal set; }
    /// <summary>Ordre d'arrivee (stable).</summary>
    public long Order { get; internal set; }
    internal Native.RECT? Rect;

    public string Id => Guid != Guid.Empty ? "g:" + Guid.ToString("N") : $"h:{HWnd.ToInt64():X}:{UID}";

    internal bool Same(IntPtr hwnd, uint uid, Guid guid) => (hwnd != IntPtr.Zero && HWnd == hwnd && UID == uid) || (guid != Guid.Empty && Guid == guid);
}

/// <summary>
/// Zone de notification de la barre, sans remplacer celle de Windows.
///
/// Les applis ajoutent leur icone avec Shell_NotifyIcon, qui envoie un WM_COPYDATA a la premiere fenetre
/// "Shell_TrayWnd" trouvee (FindWindow suit l'ordre Z). On cree donc notre propre fenetre "Shell_TrayWnd",
/// invisible et placee au-dessus de celle d'Explorer (meme principe que ManagedShell, utilise par Cairo et RetroBar).
///
/// Difference importante avec ManagedShell : chaque message est lu PUIS transmis tel quel a la barre des taches
/// d'Explorer ("en T"). Explorer garde donc toujours la liste complete des icones : Taskbar.Peek montre une zone
/// de notification complete, et a la fermeture (ou en cas de plantage) du shell, rien n'est perdu.
/// Au demarrage, le message "TaskbarCreated" demande aux applis de re-declarer leurs icones (Explorer refuse
/// simplement les doublons). Les messages AppBar (barres reservees, dont la notre) sont relayes vers Explorer
/// avec recopie de la memoire partagee, comme le fait l'AppBarManager de ManagedShell.
/// </summary>
public static class TrayHost
{
    // ------------------------------------------------------------------ etat partage

    private static readonly object Lock = new();
    private static readonly List<TrayIcon> List = new();
    private static long _order;
    private static Thread? _thread;
    private static IntPtr _hwnd, _notify;
    private static uint _threadId;
    private static Dispatcher? _ui;
    private static int _notifyPending;
    private static int _missedForwards;
    private static IntPtr _lastExplorer;
    private static Native.RECT _barRect;
    private static uint _barEdge;
    private static bool _stopping;

    /// <summary>La liste des icones a change (appele sur le fil de l'interface).</summary>
    public static event Action? Changed;
    /// <summary>Bulle d'une appli (titre, texte, icone) : Windows l'affiche aussi, c'est pour le centre de notifications.</summary>
    public static event Action<string, string, TrayIcon>? Balloon;

    public static bool Running => _hwnd != IntPtr.Zero;
    public static bool Failed { get; private set; }

    /// <summary>Icones connues, dans l'ordre d'arrivee (copie).</summary>
    public static List<TrayIcon> Snapshot()
    {
        lock (Lock) return List.OrderBy(i => i.Order).ToList();
    }

    /// <summary>Demarre la zone de notification (une seule fois, depuis le fil de l'interface).</summary>
    public static void Start()
    {
        if (_thread != null || Failed) return;
        _ui = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        _stopping = false;
        using var ready = new ManualResetEventSlim(false);
        _thread = new Thread(() => ThreadMain(ready)) { IsBackground = true, Name = "WenexaShell tray" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        ready.Wait(3000);
        if (_hwnd == IntPtr.Zero) { Failed = true; Log.Info("Zone de notification : impossible de creer Shell_TrayWnd"); return; }
        if (Application.Current != null) Application.Current.Exit += (_, _) => Stop();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Stop();
        Log.Info("Zone de notification demarree");
    }

    /// <summary>Detruit notre Shell_TrayWnd : les applis reparlent directement a Explorer, qui a deja toutes les icones.</summary>
    public static void Stop()
    {
        var t = _thread;
        if (t == null || _stopping) return;
        _stopping = true;
        if (_hwnd != IntPtr.Zero) PostMessage(_hwnd, WM_APP_QUIT, IntPtr.Zero, IntPtr.Zero);
        else if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        if (Thread.CurrentThread != t) t.Join(1500);
        _thread = null;
        lock (Lock) List.Clear();
        // un message n'a pas pu etre transmis a Explorer : on demande aux applis de tout lui redonner
        if (Volatile.Read(ref _missedForwards) > 0) BroadcastTaskbarCreated();
    }

    /// <summary>Vrai pour notre propre fenetre Shell_TrayWnd (a ignorer quand on cherche celle d'Explorer).</summary>
    public static bool IsOurs(IntPtr h) => h != IntPtr.Zero && (h == _hwnd || h == _notify);

    /// <summary>
    /// La vraie barre des taches d'Explorer : la fenetre Shell_TrayWnd d'explorer.exe (pas la notre, ni celle d'un
    /// autre shell du meme genre). A defaut, la premiere qui n'est pas a nous.
    /// </summary>
    public static IntPtr ExplorerTray()
    {
        uint me = (uint)Environment.ProcessId;
        IntPtr h = IntPtr.Zero, fallback = IntPtr.Zero;
        for (int guard = 0; guard < 16; guard++)
        {
            h = FindWindowEx(IntPtr.Zero, h, "Shell_TrayWnd", null);
            if (h == IntPtr.Zero) break;
            GetWindowThreadProcessId(h, out uint pid);
            if (pid == me) continue;
            if (ExplorerPid(pid)) return h;
            if (fallback == IntPtr.Zero) fallback = h;
        }
        return fallback;
    }

    private static uint _explorerPid;

    private static bool ExplorerPid(uint pid)
    {
        if (pid == _explorerPid) return true;
        try
        {
            if (!string.Equals(Wm.WindowRules.ProcessOf(pid).Name, "explorer", StringComparison.OrdinalIgnoreCase)) return false;
            _explorerPid = pid;
            return true;
        }
        catch { return false; }
    }

    /// <summary>Position de la barre principale (pixels), renvoyee aux applis qui demandent ou est "la barre des taches".</summary>
    public static void SetBarRect(Native.RECT r, string position)
    {
        _barRect = r;
        _barEdge = position.ToLowerInvariant() switch { "top" => 1u, "right" => 2u, "bottom" => 3u, _ => 0u };
        if (_hwnd != IntPtr.Zero) PostMessage(_hwnd, WM_APP_PLACE, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>Rectangle de l'icone a l'ecran (pixels) : certaines applis ouvrent leur fenetre juste a cote.</summary>
    public static void SetIconRect(TrayIcon icon, Native.RECT r) { lock (Lock) icon.Rect = r; }

    /// <summary>Retire les icones des applis fermees sans prevenir (plantage...).</summary>
    public static void Prune()
    {
        bool changed;
        lock (Lock) changed = List.RemoveAll(i => !IsWindow(i.HWnd)) > 0;
        if (changed) NotifyChanged();
    }

    // ------------------------------------------------------------------ souris -> appli (comme Explorer)

    public const uint WM_MOUSEMOVE = 0x200, WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202, WM_LBUTTONDBLCLK = 0x203,
        WM_RBUTTONDOWN = 0x204, WM_RBUTTONUP = 0x205, WM_RBUTTONDBLCLK = 0x206, WM_MBUTTONDOWN = 0x207, WM_MBUTTONUP = 0x208,
        WM_MBUTTONDBLCLK = 0x209, WM_CONTEXTMENU = 0x7B, NIN_SELECT = 0x400, NIN_POPUPOPEN = 0x406, NIN_POPUPCLOSE = 0x407;

    /// <summary>Envoie un evenement de souris a l'appli de l'icone (protocole Shell_NotifyIcon, versions 0 a 4).</summary>
    public static bool Send(TrayIcon icon, uint message)
    {
        if (!IsWindow(icon.HWnd)) { Prune(); return false; }
        if (icon.CallbackMessage == 0) return false;
        Native.GetCursorPos(out var p);
        uint mouse = (uint)((p.X & 0xFFFF) | ((p.Y & 0xFFFF) << 16));
        IntPtr w = icon.Version >= 4 ? (IntPtr)mouse : (IntPtr)icon.UID;
        IntPtr l = icon.Version >= 4 ? (IntPtr)(message | (icon.UID << 16)) : (IntPtr)message;
        return SendNotifyMessage(icon.HWnd, icon.CallbackMessage, w, l);
    }

    /// <summary>Laisse l'appli passer au premier plan (sinon son menu ne se ferme pas en cliquant ailleurs).</summary>
    public static void AllowForeground(TrayIcon icon, IntPtr ourWindow)
    {
        if (icon.Pid == 0) return;
        if (!AllowSetForegroundWindow(icon.Pid) && ourWindow != IntPtr.Zero)
        {
            // il faut etre au premier plan pour ceder la place : on le devient un instant
            Native.SetForegroundWindow(ourWindow);
            AllowSetForegroundWindow(icon.Pid);
        }
    }

    // ------------------------------------------------------------------ fil de la fenetre Shell_TrayWnd

    // messages internes enregistres (uniques) : une appli qui envoie WM_APP+x a "Shell_TrayWnd" ne peut pas nous arreter
    private static readonly uint WM_APP_QUIT = Native.RegisterWindowMessage("WenexaShell.Tray.Quit"),
        WM_APP_CHECK = Native.RegisterWindowMessage("WenexaShell.Tray.Check"),
        WM_APP_BROADCAST = Native.RegisterWindowMessage("WenexaShell.Tray.Broadcast"),
        WM_APP_PLACE = Native.RegisterWindowMessage("WenexaShell.Tray.Place");
    private const uint WM_QUIT = 0x12, WM_DESTROY = 0x2, WM_TIMER = 0x113, WM_COPYDATA = 0x4A, WM_COMMAND = 0x111,
        WM_WINDOWPOSCHANGED = 0x47, WM_USER = 0x400, WM_APP = 0x8000;
    private static WndProcDelegate? _proc;
    private static WinEventProc? _hookProc;
    private static IntPtr _hook;
    private static int _checkPending;

    private static void ThreadMain(ManualResetEventSlim ready)
    {
        try
        {
            _threadId = GetCurrentThreadId();
            _proc = WndProc;
            IntPtr inst = GetModuleHandle(null);
            Register("Shell_TrayWnd", inst);
            Register("TrayNotifyWnd", inst);
            _hwnd = CreateWindowEx(WS_EX_TOPMOST | WS_EX_TOOLWINDOW, "Shell_TrayWnd", "", WS_POPUP | WS_CLIPCHILDREN | WS_CLIPSIBLINGS,
                0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, inst, IntPtr.Zero);
            if (_hwnd != IntPtr.Zero)
            {
                _notify = CreateWindowEx(0, "TrayNotifyWnd", "", WS_CHILD | WS_CLIPCHILDREN | WS_CLIPSIBLINGS,
                    0, 0, 1, 1, _hwnd, IntPtr.Zero, inst, IntPtr.Zero);
                // les applis a faible integrite (bac a sable) doivent pouvoir nous parler, comme a Explorer
                ChangeWindowMessageFilterEx(_hwnd, WM_COPYDATA, 1, IntPtr.Zero);
                _lastExplorer = ExplorerTray();
                Place();
                RaiseAboveExplorer();
                _hookProc = OnWinEvent;
                _hook = SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_REORDER, IntPtr.Zero, _hookProc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
                SetTimer(_hwnd, (IntPtr)1, 3000, IntPtr.Zero);
                PostMessage(_hwnd, WM_APP_BROADCAST, IntPtr.Zero, IntPtr.Zero);
            }
        }
        catch (Exception ex) { Log.Error("TrayHost", ex); _hwnd = IntPtr.Zero; }
        finally { ready.Set(); }
        if (_hwnd == IntPtr.Zero) return;

        while (GetMessage(out var m, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref m);
            DispatchMessage(ref m);
        }

        if (_hook != IntPtr.Zero) { UnhookWinEvent(_hook); _hook = IntPtr.Zero; }
        IntPtr instance = GetModuleHandle(null);
        UnregisterClass("TrayNotifyWnd", instance);
        UnregisterClass("Shell_TrayWnd", instance);
        _hwnd = _notify = IntPtr.Zero;
        _threadId = 0;
    }

    private static void Register(string cls, IntPtr inst)
    {
        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(), style = 0x8 /* CS_DBLCLKS */,
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc!), hInstance = inst, lpszClassName = cls,
        };
        if (RegisterClassEx(ref wc) == 0 && Marshal.GetLastWin32Error() != 1410 /* deja enregistree */)
            Log.Info($"TrayHost : RegisterClassEx {cls} a echoue ({Marshal.GetLastWin32Error()})");
    }

    private static IntPtr WndProc(IntPtr h, uint msg, IntPtr w, IntPtr l)
    {
        try
        {
            if (msg == WM_APP_CHECK || msg == WM_TIMER && h == _hwnd)
            {
                Interlocked.Exchange(ref _checkPending, 0);
                CheckZOrder();
                return IntPtr.Zero;
            }
            if (msg == WM_APP_BROADCAST) { BroadcastTaskbarCreated(); return IntPtr.Zero; }
            if (msg == WM_APP_PLACE) { Place(); return IntPtr.Zero; }
            if (msg == WM_APP_QUIT)
            {
                // seulement depuis notre processus (Stop)
                if (InSendMessage()) return IntPtr.Zero;
                KillTimer(_hwnd, (IntPtr)1);
                if (_notify != IntPtr.Zero) DestroyWindow(_notify);
                DestroyWindow(_hwnd);
                return IntPtr.Zero;
            }
            switch (msg)
            {
                case WM_COPYDATA when l != IntPtr.Zero:
                    return OnCopyData(h, w, l);
                case WM_WINDOWPOSCHANGED:
                    // on doit rester invisible (quelqu'un a pu nous montrer en nous prenant pour la barre des taches)
                    if (h == _hwnd && IsWindowVisible(h)) ShowWindow(h, 0);
                    return DefWindowProc(h, msg, w, l);
                case WM_DESTROY:
                    if (h == _hwnd) PostQuitMessage(0);
                    return IntPtr.Zero;
            }
            // commandes envoyees a la barre des taches (WM_COMMAND 419 = tout reduire, WM_USER+xxx...) : pour Explorer
            if (msg == WM_COMMAND || (msg >= WM_USER && msg < WM_APP))
                return Forward(msg, w, l);
        }
        catch (Exception ex) { Log.Error("TrayHost.WndProc", ex); }
        return DefWindowProc(h, msg, w, l);
    }

    private static IntPtr Forward(uint msg, IntPtr w, IntPtr l)
    {
        var ex = ExplorerTray();
        if (ex == IntPtr.Zero) { Interlocked.Increment(ref _missedForwards); return IntPtr.Zero; }
        if (SendMessageTimeout(ex, msg, w, l, SMTO_ABORTIFHUNG, 3000, out var res) == IntPtr.Zero)
        {
            Interlocked.Increment(ref _missedForwards);
            return IntPtr.Zero;
        }
        return res;
    }

    private static IntPtr OnCopyData(IntPtr h, IntPtr w, IntPtr l)
    {
        var cds = Marshal.PtrToStructure<COPYDATASTRUCT>(l);
        switch ((long)cds.dwData)
        {
            case 0: return OnAppBar(w, l, cds);
            case 1:
            {
                bool ours = false;
                if (cds.lpData != IntPtr.Zero && cds.cbData >= 8 + 24) ours = OnNotifyIcon(cds.lpData, cds.cbData);
                // Explorer recoit toujours le message : il garde sa liste complete
                IntPtr r = Forward(WM_COPYDATA, w, l);
                return r != IntPtr.Zero || ours ? (IntPtr)1 : IntPtr.Zero;
            }
            case 3:
            {
                // Shell_NotifyIconGetRect : ou est l'icone ? (pour ouvrir un menu ou une fenetre a cote)
                if (cds.lpData != IntPtr.Zero && cds.cbData >= 40)
                {
                    int what = Marshal.ReadInt32(cds.lpData, 4);
                    IntPtr hwnd = (IntPtr)Marshal.ReadInt32(cds.lpData, 16);
                    uint uid = (uint)Marshal.ReadInt32(cds.lpData, 20);
                    var guid = Marshal.PtrToStructure<Guid>(cds.lpData + 24);
                    Native.RECT? rect = null;
                    lock (Lock) rect = List.FirstOrDefault(i => i.Same(hwnd, uid, guid))?.Rect;
                    if (rect is { } rc)
                        return what == 1 ? MakeLParam(rc.Left, rc.Top) : MakeLParam(rc.Right, rc.Bottom);
                }
                return Forward(WM_COPYDATA, w, l);
            }
            default:
                return Forward(WM_COPYDATA, w, l);
        }
    }

    private static IntPtr MakeLParam(int lo, int hi) => (IntPtr)(int)((lo & 0xFFFF) | (hi << 16));

    // ------------------------------------------------------------------ Shell_NotifyIcon

    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETFOCUS = 3, NIM_SETVERSION = 4;
    private const uint NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4, NIF_STATE = 0x8, NIF_INFO = 0x10, NIF_GUID = 0x20;

    /// <summary>
    /// Lit le NOTIFYICONDATA (poignees sur 32 bits, meme pour une appli 64 bits) et met la liste a jour.
    /// Disposition : signature, message, puis cbSize, hWnd, uID, uFlags, uCallbackMessage, hIcon, szTip[128],
    /// dwState, dwStateMask, szInfo[256], uVersion, szInfoTitle[64], dwInfoFlags, guidItem, hBalloonIcon.
    /// </summary>
    private static bool OnNotifyIcon(IntPtr data, int size)
    {
        const int N = 8;
        uint message = (uint)Marshal.ReadInt32(data, 4);
        IntPtr hwnd = (IntPtr)Marshal.ReadInt32(data, N + 4); // poignee 32 bits, etendue avec son signe (comme LongToHandle)
        uint uid = (uint)Marshal.ReadInt32(data, N + 8);
        uint flags = (uint)Marshal.ReadInt32(data, N + 12);
        uint callback = (uint)Marshal.ReadInt32(data, N + 16);
        IntPtr hIcon = (IntPtr)Marshal.ReadInt32(data, N + 20);
        string tip = size >= N + 280 ? ReadString(data + N + 24, 128) : "";
        uint state = size >= N + 284 ? (uint)Marshal.ReadInt32(data, N + 280) : 0;
        uint stateMask = size >= N + 288 ? (uint)Marshal.ReadInt32(data, N + 284) : 0;
        string info = size >= N + 800 ? ReadString(data + N + 288, 256) : "";
        uint version = size >= N + 804 ? (uint)Marshal.ReadInt32(data, N + 800) : 0;
        string infoTitle = size >= N + 932 ? ReadString(data + N + 804, 64) : "";
        var guid = size >= N + 952 ? Marshal.PtrToStructure<Guid>(data + N + 936) : Guid.Empty;
        if ((flags & NIF_GUID) == 0) guid = Guid.Empty;

        if (hwnd == IntPtr.Zero && (guid == Guid.Empty || message == NIM_ADD)) return false;

        TrayIcon? icon;
        bool changed = false, result = true;
        (string, string, TrayIcon)? balloon = null;
        lock (Lock)
        {
            icon = List.FirstOrDefault(i => i.Same(hwnd, uid, guid));
            switch (message)
            {
                case NIM_ADD:
                case NIM_MODIFY:
                {
                    bool isNew = icon == null;
                    if (isNew)
                    {
                        if (hwnd == IntPtr.Zero) return false;
                        icon = new TrayIcon { HWnd = hwnd, UID = uid, Order = ++_order };
                        GetWindowThreadProcessId(hwnd, out uint pid);
                        icon.Pid = pid;
                        try
                        {
                            var (name, path) = Wm.WindowRules.ProcessOf(pid);
                            icon.Process = name;
                            icon.ExePath = path;
                        }
                        catch { }
                    }
                    if ((flags & NIF_STATE) != 0)
                    {
                        // NIS_HIDDEN = 1 ; sans masque, la valeur est prise telle quelle
                        if (stateMask == 0 || (stateMask & 1) != 0) icon!.Hidden = (state & 1) != 0;
                    }
                    if ((flags & NIF_TIP) != 0 && tip.Length > 0) icon!.Tip = tip;
                    if ((flags & NIF_ICON) != 0)
                    {
                        // l'appli peut detruire son icone juste apres l'appel : on la copie tout de suite
                        var img = hIcon != IntPtr.Zero ? IconToImage(hIcon) : null;
                        if (img != null || hIcon == IntPtr.Zero) icon!.Image = img;
                    }
                    if (hwnd != IntPtr.Zero) { icon!.HWnd = hwnd; icon.UID = uid; }
                    if (guid != Guid.Empty) icon!.Guid = guid;
                    if ((flags & NIF_MESSAGE) != 0) icon!.CallbackMessage = callback;
                    if (version is > 0 and <= 4 && message == NIM_ADD) icon!.Version = version;
                    if ((flags & NIF_INFO) != 0 && (infoTitle.Length > 0 || info.Length > 0)) balloon = (infoTitle, info, icon!);
                    icon!.Revision++;
                    if (isNew) List.Add(icon);
                    changed = true;
                    break;
                }
                case NIM_DELETE:
                    result = icon != null && List.Remove(icon);
                    changed = result;
                    break;
                case NIM_SETVERSION:
                    if (icon != null && version <= 4) { icon.Version = version; icon.Revision++; changed = true; }
                    result = icon != null && version <= 4;
                    break;
                case NIM_SETFOCUS:
                    result = icon != null;
                    break;
                default:
                    result = false;
                    break;
            }
        }
        if (changed) NotifyChanged();
        if (balloon is { } b) _ui?.BeginInvoke(() => { try { Balloon?.Invoke(b.Item1, b.Item2, b.Item3); } catch (Exception ex) { Log.Error("TrayHost.Balloon", ex); } });
        return result;
    }

    private static string ReadString(IntPtr p, int maxChars)
    {
        var s = Marshal.PtrToStringUni(p, maxChars);
        int z = s.IndexOf('\0');
        return (z >= 0 ? s[..z] : s).Trim();
    }

    private static void NotifyChanged()
    {
        if (Interlocked.Exchange(ref _notifyPending, 1) == 1) return;
        _ui?.BeginInvoke(DispatcherPriority.Background, () =>
        {
            Interlocked.Exchange(ref _notifyPending, 0);
            try { Changed?.Invoke(); } catch (Exception ex) { Log.Error("TrayHost.Changed", ex); }
        });
    }

    /// <summary>Copie une HICON en image WPF figee (utilisable sur tous les fils).</summary>
    private static BitmapSource? IconToImage(IntPtr hIcon)
    {
        IntPtr copy = CopyIcon(hIcon);
        if (copy == IntPtr.Zero) return null;
        try
        {
            var src = Imaging.CreateBitmapSourceFromHIcon(copy, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var conv = new FormatConvertedBitmap(src, PixelFormats.Pbgra32, null, 0);
            int wpx = conv.PixelWidth, hpx = conv.PixelHeight;
            if (wpx <= 0 || hpx <= 0 || wpx > 256 || hpx > 256) return null;
            var px = new byte[wpx * hpx * 4];
            conv.CopyPixels(px, wpx * 4, 0);
            var bmp = BitmapSource.Create(wpx, hpx, 96, 96, PixelFormats.Pbgra32, null, px, wpx * 4);
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
        finally { DestroyIcon(copy); }
    }

    // ------------------------------------------------------------------ messages AppBar (SHAppBarMessage)

    private const int ABM_QUERYPOS = 2, ABM_SETPOS = 3, ABM_GETTASKBARPOS = 5;
    private const int AppBarMsgSize = 64, AppBarDataSize = 40;

    /// <summary>
    /// APPBARMSGDATAV3 : abd (cbSize, hWnd, uCallbackMessage, uEdge, rc, lParam 64 bits), dwMessage, pad,
    /// hSharedMemory (64 bits), dwSourceProcessId, pad. QUERYPOS, SETPOS et GETTASKBARPOS passent par une memoire
    /// partagee creee pour NOTRE processus : Explorer ne peut pas la lire, on la recopie pour lui (cf. ManagedShell).
    /// </summary>
    private static IntPtr OnAppBar(IntPtr w, IntPtr l, COPYDATASTRUCT cds)
    {
        if (cds.cbData != AppBarMsgSize || cds.lpData == IntPtr.Zero || Marshal.ReadInt32(cds.lpData, 0) != AppBarDataSize)
            return Forward(WM_COPYDATA, w, l);
        int message = Marshal.ReadInt32(cds.lpData, 40);
        if (message is not (ABM_QUERYPOS or ABM_SETPOS or ABM_GETTASKBARPOS)) return Forward(WM_COPYDATA, w, l);

        IntPtr hShared = (IntPtr)Marshal.ReadInt64(cds.lpData, 48);
        uint srcPid = (uint)Marshal.ReadInt32(cds.lpData, 56);
        IntPtr old = SHLockShared(hShared, srcPid);
        if (old == IntPtr.Zero) return Forward(WM_COPYDATA, w, l);
        try
        {
            // barre des taches cachee par le shell : "la barre des taches", c'est notre barre
            if (message == ABM_GETTASKBARPOS && Taskbar.Hidden && _barRect.Width > 0 && _barRect.Height > 0)
            {
                Marshal.WriteInt32(old, 12, (int)_barEdge);
                Marshal.StructureToPtr(_barRect, old + 16, false);
                return (IntPtr)1;
            }

            IntPtr explorer = ExplorerTray();
            if (explorer == IntPtr.Zero) return IntPtr.Zero;
            GetWindowThreadProcessId(explorer, out uint exPid);
            IntPtr fresh = SHAllocShared(IntPtr.Zero, AppBarDataSize, exPid);
            if (fresh == IntPtr.Zero) return IntPtr.Zero;
            try
            {
                IntPtr dst = SHLockShared(fresh, exPid);
                if (dst == IntPtr.Zero) return IntPtr.Zero;
                CopyBytes(old, dst, AppBarDataSize);
                SHUnlockShared(dst);

                IntPtr msgBuf = Marshal.AllocHGlobal(AppBarMsgSize);
                IntPtr cdsBuf = Marshal.AllocHGlobal(Marshal.SizeOf<COPYDATASTRUCT>());
                try
                {
                    CopyBytes(cds.lpData, msgBuf, AppBarMsgSize);
                    Marshal.WriteInt64(msgBuf, 48, fresh.ToInt64());
                    Marshal.WriteInt32(msgBuf, 56, (int)exPid);
                    Marshal.StructureToPtr(new COPYDATASTRUCT { dwData = IntPtr.Zero, cbData = AppBarMsgSize, lpData = msgBuf }, cdsBuf, false);
                    if (SendMessageTimeout(explorer, WM_COPYDATA, w, cdsBuf, SMTO_ABORTIFHUNG, 3000, out var res) == IntPtr.Zero)
                    {
                        Interlocked.Increment(ref _missedForwards);
                        return IntPtr.Zero;
                    }
                    // Explorer a pu corriger le rectangle : on le rend a l'appelant
                    IntPtr back = SHLockShared(fresh, exPid);
                    if (back != IntPtr.Zero)
                    {
                        CopyBytes(back, old, AppBarDataSize);
                        SHUnlockShared(back);
                    }
                    return res;
                }
                finally
                {
                    Marshal.FreeHGlobal(msgBuf);
                    Marshal.FreeHGlobal(cdsBuf);
                }
            }
            finally { SHFreeShared(fresh, exPid); }
        }
        finally { SHUnlockShared(old); }
    }

    private static void CopyBytes(IntPtr from, IntPtr to, int n)
    {
        var tmp = new byte[n];
        Marshal.Copy(from, tmp, 0, n);
        Marshal.Copy(tmp, 0, to, n);
    }

    // ------------------------------------------------------------------ rester devant la barre d'Explorer

    private static void OnWinEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        // REORDER du bureau = une fenetre a change de place ; SHOW de la barre d'Explorer = elle repasse devant
        if (ev == EVENT_OBJECT_REORDER)
        {
            if (hwnd != GetDesktopWindow()) return;
        }
        else if (idObject != 0 || hwnd != _lastExplorer && !IsTrayClass(hwnd)) return;
        if (Interlocked.Exchange(ref _checkPending, 1) == 0 && _hwnd != IntPtr.Zero) PostMessage(_hwnd, WM_APP_CHECK, IntPtr.Zero, IntPtr.Zero);
    }

    private static readonly System.Text.StringBuilder ClassBuf = new(32);

    private static bool IsTrayClass(IntPtr h)
    {
        ClassBuf.Clear();
        return GetClassName(h, ClassBuf, ClassBuf.Capacity) > 0 && ClassBuf.ToString() == "Shell_TrayWnd";
    }

    private static void CheckZOrder()
    {
        if (_hwnd == IntPtr.Zero) return;
        var explorer = ExplorerTray();
        if (FindWindow("Shell_TrayWnd", null) != _hwnd) RaiseAboveExplorer();
        // Explorer a redemarre : il a deja redemande les icones, mais peut-etre avant qu'on repasse devant
        if (explorer != IntPtr.Zero && _lastExplorer != IntPtr.Zero && explorer != _lastExplorer)
            SetTimer(_hwnd, (IntPtr)2, 2500, _broadcastOnce = BroadcastTimer);
        if (explorer != IntPtr.Zero) _lastExplorer = explorer;
    }

    private static TimerProc? _broadcastOnce;
    private static void BroadcastTimer(IntPtr h, uint msg, IntPtr id, uint time)
    {
        KillTimer(h, id);
        BroadcastTaskbarCreated();
    }

    private static void RaiseAboveExplorer()
        => SetWindowPos(_hwnd, (IntPtr)(-1) /* HWND_TOPMOST */, 0, 0, 0, 0, 0x1 | 0x2 | 0x10 /* NOSIZE NOMOVE NOACTIVATE */);

    /// <summary>Notre Shell_TrayWnd prend la place de la barre (invisible) : les applis qui lisent sa position se placent pres de notre barre.</summary>
    private static void Place()
    {
        if (_hwnd == IntPtr.Zero) return;
        var r = _barRect;
        if (r.Width <= 0 || r.Height <= 0) return;
        SetWindowPos(_hwnd, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, 0x4 | 0x10 /* NOZORDER NOACTIVATE */);
        if (_notify != IntPtr.Zero) SetWindowPos(_notify, IntPtr.Zero, 0, 0, r.Width, r.Height, 0x4 | 0x10);
    }

    private static void BroadcastTaskbarCreated()
    {
        uint msg = Native.RegisterWindowMessage("TaskbarCreated");
        if (msg != 0) SendNotifyMessage((IntPtr)0xFFFF /* HWND_BROADCAST */, msg, IntPtr.Zero, IntPtr.Zero);
    }

    // ------------------------------------------------------------------ Win32

    private delegate IntPtr WndProcDelegate(IntPtr h, uint msg, IntPtr w, IntPtr l);
    private delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    private delegate void TimerProc(IntPtr h, uint msg, IntPtr id, uint time);

    [StructLayout(LayoutKind.Sequential)]
    private struct COPYDATASTRUCT { public IntPtr dwData; public int cbData; public IntPtr lpData; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize, style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string? lpszMenuName; public string lpszClassName; public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

    private const uint WS_POPUP = 0x80000000, WS_CHILD = 0x40000000, WS_CLIPCHILDREN = 0x02000000, WS_CLIPSIBLINGS = 0x04000000;
    private const uint WS_EX_TOPMOST = 0x8, WS_EX_TOOLWINDOW = 0x80;
    private const uint SMTO_ABORTIFHUNG = 0x2;
    private const uint EVENT_OBJECT_SHOW = 0x8002, EVENT_OBJECT_REORDER = 0x8004, WINEVENT_OUTOFCONTEXT = 0, WINEVENT_SKIPOWNPROCESS = 2;

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool UnregisterClass(string cls, IntPtr inst);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(uint ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool InSendMessage();
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern int GetMessage(out MSG m, IntPtr h, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG m);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG m);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint tid, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern bool SendNotifyMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? cls, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, System.Text.StringBuilder sb, int max);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll")] private static extern IntPtr SetTimer(IntPtr h, IntPtr id, uint ms, IntPtr proc);
    [DllImport("user32.dll")] private static extern IntPtr SetTimer(IntPtr h, IntPtr id, uint ms, TimerProc proc);
    [DllImport("user32.dll")] private static extern bool KillTimer(IntPtr h, IntPtr id);
    [DllImport("user32.dll")] private static extern bool ChangeWindowMessageFilterEx(IntPtr h, uint msg, uint action, IntPtr info);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint pid);
    [DllImport("user32.dll")] private static extern IntPtr CopyIcon(IntPtr h);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr h);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("shlwapi.dll")] private static extern IntPtr SHAllocShared(IntPtr data, uint size, uint pid);
    [DllImport("shlwapi.dll")] private static extern bool SHFreeShared(IntPtr h, uint pid);
    [DllImport("shlwapi.dll")] private static extern IntPtr SHLockShared(IntPtr h, uint pid);
    [DllImport("shlwapi.dll")] private static extern bool SHUnlockShared(IntPtr p);
}
