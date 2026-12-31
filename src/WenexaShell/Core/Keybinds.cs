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
    private IntPtr _hook;
    private Native.LowLevelKeyboardProc? _proc;

    private volatile Dictionary<Chord, string> _binds = new();
    private volatile string? _winTapAction;
    private readonly Action<string> _dispatch;

    private bool _winDown, _winUsed, _otherKey;
    private readonly HashSet<uint> _swallowed = new();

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
        while (Native.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            Native.TranslateMessage(ref msg);
            Native.DispatchMessage(ref msg);
        }
        Native.UnhookWindowsHookEx(_hook);
    }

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
                else if (!_otherKey && _winTapAction is { } tap)
                {
                    Native.TapKey(VK_DUMMY);
                    _dispatch(tap);
                }
            }
            return Native.CallNextHookEx(_hook, code, w, l);
        }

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
