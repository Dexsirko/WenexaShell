using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WenexaShell.Core;

namespace WenexaShell.Services;

public sealed record AppEntry(string Name, string AppId);

/// <summary>Liste des applications du menu Demarrer (classiques et Store), avec un classement par usage.</summary>
public sealed class AppIndex
{
    private static readonly string UsageFile = Path.Combine(Paths.DataDir, "usage.json");
    public List<AppEntry> Apps { get; private set; } = [];
    private Dictionary<string, int> _usage = new();

    public void LoadCache()
    {
        try
        {
            if (File.Exists(Paths.AppsCache)) Apps = JsonSerializer.Deserialize<List<AppEntry>>(File.ReadAllText(Paths.AppsCache)) ?? [];
            if (File.Exists(UsageFile)) _usage = JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(UsageFile)) ?? new();
        }
        catch { }
    }

    /// <summary>Relit la liste avec Get-StartApps (en arriere-plan, environ une seconde).</summary>
    public async Task RefreshAsync()
    {
        try
        {
            var psi = new ProcessStartInfo("powershell.exe",
                "-NoProfile -NonInteractive -Command \"[Console]::OutputEncoding=[Text.Encoding]::UTF8; Get-StartApps | Select-Object Name,AppID | ConvertTo-Json -Compress\"")
            {
                RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
            };
            using var p = Process.Start(psi)!;
            string json = await p.StandardOutput.ReadToEndAsync();
            await p.WaitForExitAsync();
            using var doc = JsonDocument.Parse(json);
            var list = new List<AppEntry>();
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                string? name = e.GetProperty("Name").GetString(), id = e.GetProperty("AppID").GetString();
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(id)) continue;
                if (id.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) || id.EndsWith(".url", StringComparison.OrdinalIgnoreCase) && name.Contains("site", StringComparison.OrdinalIgnoreCase)) continue;
                if (name.Contains("Uninstall", StringComparison.OrdinalIgnoreCase) || name.Contains("Desinstaller", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("D\u00e9sinstaller", StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(new AppEntry(name, id));
            }
            Apps = list.DistinctBy(a => a.Name.ToLowerInvariant()).ToList();
            Directory.CreateDirectory(Paths.DataDir);
            File.WriteAllText(Paths.AppsCache, JsonSerializer.Serialize(Apps));
        }
        catch (Exception ex) { Log.Error("Liste des applications", ex); }
    }

    public void Used(AppEntry app)
    {
        _usage[app.AppId] = _usage.GetValueOrDefault(app.AppId) + 1;
        try { File.WriteAllText(UsageFile, JsonSerializer.Serialize(_usage)); } catch { }
    }

    public AppEntry? Find(string appId) => Apps.FirstOrDefault(a => a.AppId.Equals(appId, StringComparison.OrdinalIgnoreCase));

    private static readonly Dictionary<string, Environment.SpecialFolder> KnownFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        ["{6D809377-6AF0-444B-8957-A3773F02200E}"] = Environment.SpecialFolder.ProgramFiles,
        ["{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}"] = Environment.SpecialFolder.ProgramFilesX86,
        ["{F38BF404-1D43-42F2-9305-67DE0B28FC23}"] = Environment.SpecialFolder.Windows,
        ["{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}"] = Environment.SpecialFolder.System,
        ["{D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27}"] = Environment.SpecialFolder.SystemX86,
        ["{F1B32785-6FBA-4FCF-9D55-7B8E7F157091}"] = Environment.SpecialFolder.LocalApplicationData,
        ["{3EB685DB-65F9-4CF6-A03A-E3EF65729F3D}"] = Environment.SpecialFolder.ApplicationData,
    };

    /// <summary>Chemin de l'exe d'une appli classique (les identifiants commencent parfois par un dossier connu {GUID}).</summary>
    public static string? ExePath(string appId)
    {
        string id = appId;
        if (id.StartsWith('{'))
        {
            int e = id.IndexOf('}');
            if (e > 0 && KnownFolders.TryGetValue(id[..(e + 1)], out var sf) && id.Length > e + 2)
                id = Path.Combine(Environment.GetFolderPath(sf), id[(e + 2)..]);
        }
        return id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(id) ? id : null;
    }

    private static string Letters(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    /// <summary>Vrai si une fenetre (processus, exe) appartient a cette appli.</summary>
    public static bool Matches(AppEntry app, string process, string? exe)
    {
        var path = ExePath(app.AppId);
        if (path != null && exe != null && path.Equals(exe, StringComparison.OrdinalIgnoreCase)) return true;
        // Discord, Teams... : le raccourci pointe vers Update.exe, la fenetre vient de Discord.exe -> on compare les noms
        string p = Letters(process), n = Letters(app.Name);
        if (p.Length < 3 || n.Length < 3) return false;
        return n.Contains(p) || p.Contains(n);
    }

    public IEnumerable<AppEntry> Search(string query, IEnumerable<string> hidden)
    {
        var hide = new HashSet<string>(hidden, StringComparer.OrdinalIgnoreCase);
        var apps = Apps.Where(a => !hide.Contains(a.Name));
        if (string.IsNullOrWhiteSpace(query))
            return apps.OrderByDescending(a => _usage.GetValueOrDefault(a.AppId)).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase);
        return apps
            .Select(a => (a, s: Fuzzy.Score(query, a.Name)))
            .Where(x => x.s > 0)
            .OrderByDescending(x => x.s + Math.Min(_usage.GetValueOrDefault(x.a.AppId), 20) * 2)
            .Select(x => x.a);
    }
}

public static class Fuzzy
{
    private static string Fold(string s)
    {
        var d = s.Normalize(System.Text.NormalizationForm.FormD);
        var sb = new System.Text.StringBuilder(d.Length);
        foreach (var c in d)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    /// <summary>0 = aucun rapport. Plus c'est haut, mieux ca correspond.</summary>
    public static int Score(string query, string text)
    {
        string q = Fold(query.Trim()), t = Fold(text);
        if (q.Length == 0) return 1;
        if (t == q) return 1000;
        if (t.StartsWith(q)) return 800 - t.Length;
        int idx = t.IndexOf(q, StringComparison.Ordinal);
        if (idx > 0 && !char.IsLetterOrDigit(t[idx - 1])) return 600 - t.Length;
        if (idx > 0) return 400 - t.Length;
        // lettres dans l'ordre (ex. "vsc" -> "Visual Studio Code"), bonus en debut de mot
        int qi = 0, score = 0, last = -2;
        for (int i = 0; i < t.Length && qi < q.Length; i++)
        {
            if (t[i] != q[qi]) continue;
            score += (i == 0 || !char.IsLetterOrDigit(t[i - 1])) ? 12 : (i == last + 1 ? 6 : 2);
            last = i; qi++;
        }
        return qi == q.Length ? score : 0;
    }
}

/// <summary>Icones des applications et fichiers via le shell Windows (avec transparence).</summary>
public static class ShellIcons
{
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm);
    }

    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight; public ushort biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, [In] ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);
    [DllImport("gdi32.dll")] private static extern int GetObject(IntPtr h, int size, out BITMAP bm);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint lines, [Out] byte[] bits, ref BITMAPINFOHEADER bi, uint usage);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);

    private static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static ImageSource? ForApp(string appId, int size = 48) => Get("shell:AppsFolder\\" + appId, size, iconOnly: true);
    public static ImageSource? ForFile(string path, int size = 48) => Get(path, size, iconOnly: true);
    public static ImageSource? Thumbnail(string path, int size = 160) => Get(path, size, iconOnly: false);

    private static ImageSource? Get(string parsingName, int size, bool iconOnly)
    {
        string key = $"{parsingName}|{size}|{iconOnly}";
        if (Cache.TryGetValue(key, out var img)) return img;
        img = null;
        IntPtr hbm = IntPtr.Zero;
        try
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out var factory);
            if (factory.GetImage(new SIZE { cx = size, cy = size }, iconOnly ? 0x4 : 0x1, out hbm) == 0 && hbm != IntPtr.Zero)
                img = ToBitmapSource(hbm);
            Marshal.ReleaseComObject(factory);
        }
        catch { }
        finally { if (hbm != IntPtr.Zero) Native.DeleteObject(hbm); }
        if (Cache.Count > 800) Cache.Clear();
        Cache[key] = img;
        return img;
    }

    private static BitmapSource? ToBitmapSource(IntPtr hbm)
    {
        if (GetObject(hbm, Marshal.SizeOf<BITMAP>(), out var bm) == 0) return null;
        int w = bm.bmWidth, h = Math.Abs(bm.bmHeight);
        var bi = new BITMAPINFOHEADER { biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        var bits = new byte[w * h * 4];
        IntPtr dc = GetDC(IntPtr.Zero);
        try { if (GetDIBits(dc, hbm, 0, (uint)h, bits, ref bi, 0) == 0) return null; }
        finally { ReleaseDC(IntPtr.Zero, dc); }
        bool hasAlpha = false;
        for (int i = 3; i < bits.Length; i += 4) if (bits[i] != 0) { hasAlpha = true; break; }
        var src = BitmapSource.Create(w, h, 96, 96, hasAlpha ? PixelFormats.Pbgra32 : PixelFormats.Bgr32, null, bits, w * 4);
        src.Freeze();
        return src;
    }
}

/// <summary>Petite calculatrice : + - * / ^ %, parentheses, sqrt, sin, cos, tan, ln, log, abs, round, pi, e.</summary>
public static class Calculator
{
    public static bool LooksLikeMath(string s)
    {
        s = s.Trim();
        if (s.StartsWith('=')) return true;
        if (s.Length < 2 || !s.Any(char.IsDigit)) return false;
        return s.All(c => char.IsDigit(c) || " +-*/^%().,xX".Contains(c) || char.IsLetter(c)) && s.Any(c => "+-*/^%(".Contains(c))
               && TryEval(s, out _);
    }

    public static bool TryEval(string expr, out double result)
    {
        result = 0;
        try
        {
            var p = new Parser(expr.Trim().TrimStart('=').Replace('x', '*').Replace('X', '*').Replace(',', '.'));
            result = p.Expr();
            p.SkipWs();
            return p.AtEnd && !double.IsNaN(result) && !double.IsInfinity(result);
        }
        catch { return false; }
    }

    public static string Format(double v) => Math.Abs(v - Math.Round(v)) < 1e-10 && Math.Abs(v) < 1e15
        ? Math.Round(v).ToString("N0", CultureInfo.GetCultureInfo("fr-FR"))
        : v.ToString("0.##########", CultureInfo.GetCultureInfo("fr-FR"));

    private sealed class Parser(string s)
    {
        private int _i;
        public bool AtEnd => _i >= s.Length;
        public void SkipWs() { while (_i < s.Length && s[_i] == ' ') _i++; }
        private bool Eat(char c) { SkipWs(); if (_i < s.Length && s[_i] == c) { _i++; return true; } return false; }

        public double Expr()
        {
            double v = Term();
            while (true)
            {
                if (Eat('+')) v += Term();
                else if (Eat('-')) v -= Term();
                else return v;
            }
        }

        private double Term()
        {
            double v = Power();
            while (true)
            {
                if (Eat('*')) v *= Power();
                else if (Eat('/')) v /= Power();
                else if (Eat('%')) v %= Power();
                else return v;
            }
        }

        private double Power()
        {
            double b = Unary();
            return Eat('^') ? Math.Pow(b, Power()) : b;
        }

        private double Unary()
        {
            if (Eat('-')) return -Unary();
            if (Eat('+')) return Unary();
            return Atom();
        }

        private double Atom()
        {
            SkipWs();
            if (Eat('(')) { double v = Expr(); if (!Eat(')')) throw new FormatException(); return v; }
            int start = _i;
            if (_i < s.Length && char.IsLetter(s[_i]))
            {
                while (_i < s.Length && char.IsLetter(s[_i])) _i++;
                string name = s[start.._i].ToLowerInvariant();
                if (name == "pi") return Math.PI;
                if (name == "e") return Math.E;
                double a = Atom();
                return name switch
                {
                    "sqrt" or "racine" => Math.Sqrt(a), "sin" => Math.Sin(a), "cos" => Math.Cos(a), "tan" => Math.Tan(a),
                    "ln" => Math.Log(a), "log" => Math.Log10(a), "abs" => Math.Abs(a), "round" => Math.Round(a),
                    "floor" => Math.Floor(a), "ceil" => Math.Ceiling(a),
                    _ => throw new FormatException(),
                };
            }
            while (_i < s.Length && (char.IsDigit(s[_i]) || s[_i] == '.')) _i++;
            if (start == _i) throw new FormatException();
            return double.Parse(s[start.._i], CultureInfo.InvariantCulture);
        }
    }
}
