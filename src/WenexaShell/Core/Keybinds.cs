using System.Runtime.InteropServices;
using System.Windows.Input;

namespace WenexaShell.Core;

public readonly record struct Chord(bool Win, bool Ctrl, bool Shift, bool Alt, uint Vk)
{
    public static bool TryParse(string text, out Chord chord)
    {
        chord = default;
        bool win = false, ctrl = false, shift = false, alt = false;
        uint vk = 0;
        foreach (var raw in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "win" or "super" or "meta": win = true; break;
                case "ctrl" or "control": ctrl = true; break;
                case "shift": shift = true; break;
                case "alt": alt = true; break;
                default:
                    vk = KeyToVk(raw);
                    if (vk == 0) return false;
                    break;
            }
        }
        if (vk == 0) return false;
        chord = new Chord(win, ctrl, shift, alt, vk);
        return true;
    }

    /// <summary>Texte canonique, relisible par TryParse (ex. "Win+Shift+K").</summary>
    public override string ToString()
    {
        var parts = new List<string>();
        if (Win) parts.Add("Win");
        if (Ctrl) parts.Add("Ctrl");
        if (Shift) parts.Add("Shift");
        if (Alt) parts.Add("Alt");
        parts.Add(VkName(Vk));
        return string.Join("+", parts);
    }

    public static string VkName(uint vk)
    {
        if (vk is >= '0' and <= '9' or >= 'A' and <= 'Z') return ((char)vk).ToString();
        return vk switch
        {
            0xBA => "Oem1", 0xBB => "OemPlus", 0xBC => "OemComma", 0xBD => "OemMinus", 0xBE => "OemPeriod", 0xBF => "Oem2",
            0xC0 => "Oem3", 0xDB => "Oem4", 0xDC => "Oem5", 0xDD => "Oem6", 0xDE => "Oem7", 0xDF => "Oem8", 0xE2 => "Oem102",
            0x0D => "Return", 0x20 => "Space", 0x1B => "Escape", 0x09 => "Tab", 0x08 => "Back", 0x2E => "Delete",
            0x25 => "Left", 0x26 => "Up", 0x27 => "Right", 0x28 => "Down",
            _ => KeyInterop.KeyFromVirtualKey((int)vk).ToString(),
        };
    }

    /// <summary>Nom affiche d'une touche du raccourci (selon la disposition du clavier pour les touches de ponctuation).</summary>
    public static string Label(string token)
    {
        switch (token.ToLowerInvariant())
        {
            case "win": return "Win";
            case "ctrl": return "Ctrl";
            case "shift": return "Maj";
            case "alt": return "Alt";
            case "left": return "\u2190";
            case "right": return "\u2192";
            case "up": return "\u2191";
            case "down": return "\u2193";
            case "return" or "enter": return "Entrée";
            case "space": return "Espace";
            case "escape" or "esc": return "Échap";
            case "back": return "Retour";
            case "delete": return "Suppr";
            case "tab": return "Tab";
        }
        uint vk = KeyToVk(token);
        if (vk is >= 0xBA and <= 0xE2)
        {
            uint ch = Native.MapVirtualKey(vk, 2) & 0x7FFFFFFF;
            if (ch > 0) return char.ToUpper((char)ch).ToString();
        }
        return token.Length == 1 ? token.ToUpperInvariant() : token;
    }

    private static uint KeyToVk(string name)
    {
        if (name.Length == 1 && char.IsDigit(name[0])) return (uint)('0' + (name[0] - '0'));
        if (name.Length == 1 && char.IsLetter(name[0])) return char.ToUpperInvariant(name[0]);
        string n = name.ToLowerInvariant() switch
        {
            "esc" => "Escape",
            "enter" => "Return",
            "del" => "Delete",
            "plus" or "equal" or "=" => "OemPlus",
            "minus" or "-" => "OemMinus",
            "period" or "." => "OemPeriod",
            "comma" or "," => "OemComma",
            "backspace" => "Back",
            "print" or "printscreen" => "PrintScreen",
            "oem1" => "Oem1", "oem2" => "Oem2", "oem3" => "Oem3", "oem4" => "Oem4", "oem5" => "Oem5", "oem6" => "Oem6", "oem7" => "Oem7", "oem8" => "Oem8",
            _ => name,
        };
        return Enum.TryParse<Key>(n, true, out var key) ? (uint)KeyInterop.VirtualKeyFromKey(key) : 0;
    }
}

/// <summary>
/// Crochet clavier global sur son propre fil (le clavier reste fluide meme si l'interface est occupee).
/// Gere la touche Windows : appui seul = lanceur, combinaisons = actions du shell, sans ouvrir le menu Demarrer.
/// </summary>
public sealed class KeyboardHook : IDisposable
{
    private const int VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12;
    private const ushort VK_DUMMY = 0xE8;

    private readonly Thread _thread;
    private uint _threadId;
    private IntPtr _hook, _mouseHook;
    private Native.LowLevelKeyboardProc? _proc, _mouseProc;

    /// <summary>Gestes souris facon Hyprland : (geste, x, y) avec geste = move, resize, drag, end, wheelup, wheeldown.</summary>
    public Action<string, int, int>? Mouse { get; set; }
    public volatile bool MouseBinds = true;
    private int _dragButton; // 0 = rien, 1 = gauche, 2 = droit
    private int _lastX, _lastY, _pending;

    private volatile Dictionary<Chord, string> _binds = new();
    /// <summary>Mode enregistrement (page des raccourcis) : la prochaine combinaison est donnee ici au lieu d'etre executee.</summary>
    public volatile Action<Chord>? Recorder;
    private volatile string? _winTapAction;
    private readonly Action<string> _dispatch;

    private bool _winDown, _winUsed, _otherKey;
    private readonly HashSet<uint> _swallowed = new();

    // ------------------------------------------------------------------ selecteur de fenetres (Alt+Tab du shell)

    private const uint VK_TAB = 0x09, VK_RETURN = 0x0D, VK_ESCAPE = 0x1B, VK_DELETE = 0x2E,
        VK_LEFT = 0x25, VK_UP = 0x26, VK_RIGHT = 0x27, VK_DOWN = 0x28;
    private const int AT_NONE = 0, AT_ALT = 1, AT_AFTER = 2, AT_STICKY = 3;
    /// <summary>0 = rien, 1 = Alt tenu (session en cours), 2 = session finie mais Alt encore tenu, 3 = ouvert sans Alt (commande).</summary>
    private int _altTab;

    /// <summary>
    /// Selecteur de fenetres du shell. Appele SUR LE FIL DU CROCHET avec : open, openprev, next, prev, left, right, up, down,
    /// commit, cancel, close, mouse. Null = Alt+Tab de Windows.
    /// </summary>
    public volatile Action<string>? Switcher;
    /// <summary>Appele sur le fil du crochet au premier Tab (fenetre au premier plan) : faux = on laisse l'Alt+Tab de Windows.</summary>
    public volatile Func<IntPtr, bool>? SwitcherAllowed;

    /// <summary>Le selecteur s'est ferme de lui-meme (clic, commande...) : on arrete d'intercepter les touches.</summary>
    public void EndSwitcher()
    {
        if (Interlocked.CompareExchange(ref _altTab, AT_AFTER, AT_ALT) != AT_ALT)
            Interlocked.CompareExchange(ref _altTab, AT_NONE, AT_STICKY);
    }

    /// <summary>Selecteur ouvert par une commande (sans Alt tenu) : Tab, fleches, Entree et Echap lui sont envoyes.</summary>
    public void BeginStickySwitcher()
    {
        int s = Volatile.Read(ref _altTab);
        if (s != AT_ALT) Interlocked.CompareExchange(ref _altTab, AT_STICKY, s);
    }

    /// <summary>Gestion d'Alt+Tab : renvoie null pour laisser le traitement normal continuer.</summary>
    private IntPtr? SwitcherKey(uint vk, bool isDown)
    {
        var sw = Switcher;
        int st = Volatile.Read(ref _altTab);
        if (sw == null)
        {
            if (st != AT_NONE) Volatile.Write(ref _altTab, AT_NONE);
            return null;
        }
        bool isAlt = vk is VK_MENU or 0xA4 or 0xA5;
        bool isModifier = isAlt || vk is 0xA0 or 0xA1 or 0xA2 or 0xA3 or VK_SHIFT or VK_CONTROL or VK_LWIN or VK_RWIN;

        if (st is AT_NONE or AT_AFTER)
        {
            if (isAlt)
            {
                if (!isDown && st == AT_AFTER)
                {
                    Volatile.Write(ref _altTab, AT_NONE);
                    Native.TapKey(VK_DUMMY); // l'appli ne doit pas ouvrir son menu (Alt seul)
                }
                return null;
            }
            if (!isDown || vk != VK_TAB || Recorder != null) return null;
            bool win = _winDown && (Down(VK_LWIN) || Down(VK_RWIN));
            if (win || !Down(VK_MENU) || Down(VK_CONTROL)) return null;
            bool shift = Down(VK_SHIFT);
            if (_binds.ContainsKey(new Chord(false, false, shift, true, VK_TAB))) return null; // raccourci de l'utilisateur prioritaire
            try { if (SwitcherAllowed?.Invoke(Native.GetForegroundWindow()) == false) return null; }
            catch { return null; }
            Volatile.Write(ref _altTab, AT_ALT);
            _swallowed.Add(vk);
            // touche neutre : ni menu de l'appli (Alt seul), ni changement de langue (Alt+Maj) au relachement
            Native.TapKey(VK_DUMMY);
            sw(shift ? "openprev" : "open");
            return new IntPtr(1);
        }

        if (!isDown)
        {
            if (isAlt && st == AT_ALT)
            {
                Volatile.Write(ref _altTab, AT_NONE);
                Native.TapKey(VK_DUMMY);
                sw("commit");
                return null;
            }
            return _swallowed.Remove(vk) ? new IntPtr(1) : null;
        }

        if (isModifier)
        {
            if (st == AT_ALT && vk is VK_SHIFT or 0xA0 or 0xA1) Native.TapKey(VK_DUMMY); // pas de changement de langue (Alt+Maj)
            return null;
        }
        if (st == AT_ALT && !Down(VK_MENU))
        {
            // le relachement d'Alt nous a echappe (ecran securise, UAC...) : on valide et on rend la main
            Volatile.Write(ref _altTab, AT_NONE);
            sw("commit");
            return null;
        }

        string? ev = vk switch
        {
            VK_TAB => Down(VK_SHIFT) ? "prev" : "next",
            VK_LEFT => "left",
            VK_RIGHT => "right",
            VK_UP => "up",
            VK_DOWN => "down",
            VK_RETURN => "commit",
            VK_ESCAPE => "cancel",
            VK_DELETE => "close",
            _ => null,
        };
        if (ev == null)
        {
            if (st == AT_STICKY)
            {
                // ouvert par commande : une autre touche ferme le selecteur et part a l'appli
                Volatile.Write(ref _altTab, AT_NONE);
                sw("cancel");
                return null;
            }
            _swallowed.Add(vk); // Alt tenu : on n'envoie pas Alt+touche a l'appli
            return new IntPtr(1);
        }
        if (ev is "commit" or "cancel") Volatile.Write(ref _altTab, st == AT_ALT ? AT_AFTER : AT_NONE);
        _swallowed.Add(vk);
        sw(ev);
        return new IntPtr(1);
    }

    public KeyboardHook(Action<string> dispatch)
    {
        _dispatch = dispatch;
        _thread = new Thread(Run) { IsBackground = true, Name = "WenexaShell clavier" };
        _thread.SetApartmentState(ApartmentState.STA);
    }

    public void Start() => _thread.Start();

    public void SetBinds(Dictionary<string, string> binds, string? winTapAction)
    {
        var map = new Dictionary<Chord, string>();
        foreach (var (key, action) in binds)
        {
            if (Chord.TryParse(key, out var c)) map[c] = action;
            else Log.Error($"Raccourci non reconnu : {key}");
        }
        _binds = map;
        _winTapAction = winTapAction;
    }

    private void Run()
    {
        _threadId = Native.GetCurrentThreadId();
        _proc = Callback;
        _hook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _proc, Native.GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero) { Log.Error($"Crochet clavier impossible ({Marshal.GetLastWin32Error()})"); return; }
        _mouseProc = MouseCallback;
        _mouseHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _mouseProc, Native.GetModuleHandle(null), 0);
        while (Native.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            Native.TranslateMessage(ref msg);
            Native.DispatchMessage(ref msg);
        }
        Native.UnhookWindowsHookEx(_hook);
        if (_mouseHook != IntPtr.Zero) Native.UnhookWindowsHookEx(_mouseHook);
    }

    private IntPtr MouseCallback(int code, IntPtr w, IntPtr l)
    {
        if (code >= 0 && Volatile.Read(ref _altTab) is AT_ALT or AT_STICKY && Switcher is { } sw)
        {
            // selecteur ouvert : la molette le parcourt, un clic ailleurs le ferme (le selecteur decide)
            int sm = (int)w;
            if (sm == Native.WM_MOUSEWHEEL)
            {
                var mw = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(l);
                sw((short)(mw.mouseData >> 16) > 0 ? "prev" : "next");
                return new IntPtr(1);
            }
            if (sm is Native.WM_LBUTTONDOWN or Native.WM_RBUTTONDOWN) sw("mouse");
        }
        if (code < 0 || Mouse == null) return Native.CallNextHookEx(_mouseHook, code, w, l);
        int msg = (int)w;
        if (msg == Native.WM_MOUSEMOVE)
        {
            if (_dragButton != 0)
            {
                var mm = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(l);
                _lastX = mm.pt.X; _lastY = mm.pt.Y;
                // un seul deplacement en attente a la fois : l'interface ne prend jamais de retard
                if (Interlocked.Exchange(ref _pending, 1) == 0)
                    Mouse("drag", _lastX, _lastY);
            }
            return Native.CallNextHookEx(_mouseHook, code, w, l);
        }
        var m = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(l);
        if ((m.flags & 1) != 0) return Native.CallNextHookEx(_mouseHook, code, w, l); // evenement injecte

        if (_dragButton != 0 && ((msg == Native.WM_LBUTTONUP && _dragButton == 1) || (msg == Native.WM_RBUTTONUP && _dragButton == 2)))
        {
            _dragButton = 0;
            Mouse("end", m.pt.X, m.pt.Y);
            return new IntPtr(1);
        }

        bool win = _winDown && (Down(VK_LWIN) || Down(VK_RWIN));
        if (!win || !MouseBinds) return Native.CallNextHookEx(_mouseHook, code, w, l);
        switch (msg)
        {
            case Native.WM_LBUTTONDOWN:
                _winUsed = true; _otherKey = true; _dragButton = 1;
                Mouse("move", m.pt.X, m.pt.Y);
                return new IntPtr(1);
            case Native.WM_RBUTTONDOWN:
                _winUsed = true; _otherKey = true; _dragButton = 2;
                Mouse("resize", m.pt.X, m.pt.Y);
                return new IntPtr(1);
            case Native.WM_MOUSEWHEEL:
                _winUsed = true; _otherKey = true;
                Mouse((short)(m.mouseData >> 16) > 0 ? "wheelup" : "wheeldown", m.pt.X, m.pt.Y);
                return new IntPtr(1);
        }
        return Native.CallNextHookEx(_mouseHook, code, w, l);
    }

    /// <summary>A appeler quand un deplacement a ete traite : autorise le suivant.</summary>
    public void DragHandled() => Interlocked.Exchange(ref _pending, 0);
    public (int X, int Y) LastPoint => (_lastX, _lastY);

    private static bool Down(int vk) => (Native.GetAsyncKeyState(vk) & 0x8000) != 0;

    private IntPtr Callback(int code, IntPtr w, IntPtr l)
    {
        if (code < 0) return Native.CallNextHookEx(_hook, code, w, l);
        var k = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(l);
        if ((k.flags & Native.LLKHF_INJECTED) != 0) return Native.CallNextHookEx(_hook, code, w, l);

        int msg = (int)w;
        bool isDown = msg is Native.WM_KEYDOWN or Native.WM_SYSKEYDOWN;
        uint vk = k.vkCode;

        if (vk is VK_LWIN or VK_RWIN)
        {
            if (isDown)
            {
                if (!_winDown) { _winDown = true; _winUsed = false; _otherKey = false; }
            }
            else
            {
                _winDown = false;
                if (_winUsed)
                {
                    Native.TapKey(VK_DUMMY); // empeche le menu Demarrer de s'ouvrir
                }
                else if (Recorder != null)
                {
                    Native.TapKey(VK_DUMMY);
                }
                else if (!_otherKey && _winTapAction is { } tap)
                {
                    Native.TapKey(VK_DUMMY);
                    _dispatch(tap);
                }
            }
            return Native.CallNextHookEx(_hook, code, w, l);
        }

        if (SwitcherKey(vk, isDown) is { } handled)
            return handled == IntPtr.Zero ? Native.CallNextHookEx(_hook, code, w, l) : handled;

        if (isDown)
        {
            // Securite : apres Win+L, Windows ne nous envoie pas le relachement de la touche Windows.
            bool win = _winDown && (Down(VK_LWIN) || Down(VK_RWIN));
            if (_winDown && !win) _winDown = false;
            if (win) _otherKey = true;

            bool isModifier = vk is 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5 or VK_SHIFT or VK_CONTROL or VK_MENU;
            if (!isModifier)
            {
                var chord = new Chord(win, Down(VK_CONTROL), Down(VK_SHIFT), Down(VK_MENU), vk);
                if (Recorder is { } rec)
                {
                    if (win) _winUsed = true;
                    _swallowed.Add(vk);
                    rec(chord);
                    return new IntPtr(1);
                }
                if (_binds.TryGetValue(chord, out var action))
                {
                    if (win) _winUsed = true;
                    _swallowed.Add(vk);
                    _dispatch(action);
                    return new IntPtr(1);
                }
            }
        }
        else if (_swallowed.Remove(vk))
        {
            return new IntPtr(1);
        }
        return Native.CallNextHookEx(_hook, code, w, l);
    }

    public void Dispose()
    {
        if (_threadId != 0) Native.PostThreadMessage(_threadId, Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
    }
}
