using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WenexaShell.Core;

namespace WenexaShell.Services;

/// <summary>
/// Configuration de fastfetch ecrite par le shell : tableau encadre facon Caelestia, couleurs du theme,
/// et logo dessine en demi-blocs colores (Wenexa, Windows, image au choix ou aucun).
/// </summary>
public static class TerminalFetch
{
    public static string ConfigDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "fastfetch");
    public static string ConfigFile => Path.Combine(ConfigDir, "config.jsonc");
    public static string LogoFile => Path.Combine(ConfigDir, "wenexa-logo.txt");

    /// <summary>Choix proposes dans les parametres.</summary>
    public static readonly (string Key, string Label)[] Logos = [("wenexa", "Wenexa"), ("windows", "Windows"), ("none", "Aucun"), ("custom", "Image…")];

    /// <summary>Le terminal Wenexa est installe (le script a cree la config fastfetch).</summary>
    public static bool Installed => File.Exists(ConfigFile);

    /// <summary>Doit etre appele sur le fil d'interface (dessin WPF).</summary>
    public static void Apply(Palette p, string logo)
    {
        if (!Installed) return;
        const int cols = 22, rows = 11;
        string logoJson = "{ \"type\": \"none\" }";
        string? art = logo switch
        {
            "none" => null,
            "windows" => HalfBlocks(DrawWindows(p, cols, rows * 2), cols, rows * 2),
            "wenexa" or "" => HalfBlocks(DrawWenexa(p, cols, rows * 2), cols, rows * 2),
            _ => File.Exists(logo) ? HalfBlocks(DrawImage(logo, cols, rows * 2), cols, rows * 2) : HalfBlocks(DrawWenexa(p, cols, rows * 2), cols, rows * 2),
        };
        if (art != null)
        {
            File.WriteAllText(LogoFile, art, new UTF8Encoding(false));
            logoJson = $"{{ \"type\": \"file-raw\", \"source\": \"{Json(LogoFile)}\", \"width\": {cols}, \"height\": {rows}, \"padding\": {{ \"top\": 1, \"left\": 2, \"right\": 3 }} }}";
        }
        string key = Ansi(p.Primary), title = Ansi(p.Tertiary), frame = Ansi(p.Outline);
        const string tl = "\u256D", tr = "\u256E", bl = "\u2570", br = "\u256F", v = "\u2502";
        string line = new string('\u2500', 40);
        string Row(string type, string k, string glyph) => $"    {{ \"type\": \"{type}\", \"key\": \"{v}  {glyph}  {k}\", \"keyColor\": \"{key}\" }}";
        var rowsJson = string.Join(",\n", new[]
        {
            Row("title", "user", "\uF007"), Row("host", "host", "\uF108"), Row("os", "os", "\uE62A"), Row("kernel", "kernel", "\uF013"),
            Row("uptime", "uptime", "\uF017"), Row("shell", "shell", "\uF120"), Row("terminal", "term", "\uF489"), Row("cpu", "cpu", "\uF2DB"),
            Row("gpu", "gpu", "\uF878"), Row("memory", "mem", "\uEFC5"),
        });
        var json = $$"""
        {
          "$schema": "https://github.com/fastfetch-cli/fastfetch/raw/dev/doc/json_schema.json",
          "logo": {{logoJson}},
          "display": { "separator": "  ", "key": { "width": 18 }, "color": { "keys": "{{key}}", "title": "{{title}}", "separator": "{{frame}}" } },
          "modules": [
            { "type": "custom", "format": "{{tl}}{{line}}{{tr}}" },
        {{rowsJson}},
            { "type": "custom", "format": "{{bl}}{{line}}{{br}}" },
            { "type": "colors", "symbol": "circle", "paddingLeft": 2 }
          ]
        }
        """;
        var old = File.Exists(ConfigFile) ? File.ReadAllText(ConfigFile) : "";
        if (old != json) File.WriteAllText(ConfigFile, json, new UTF8Encoding(false)); // fastfetch refuse le BOM
    }

    private static string Json(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");
    private static string Ansi(Color c) => $"38;2;{c.R};{c.G};{c.B}";

    private static Color Mix(Color a, Color b, double t) =>
        Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    private static BitmapSource Render(int w, int h, Action<DrawingContext> draw)
    {
        // dessin en grand puis reduction : contours plus propres
        const int k = 8;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen()) { dc.PushTransform(new ScaleTransform(k, k)); draw(dc); dc.Pop(); }
        var big = new RenderTargetBitmap(w * k, h * k, 96, 96, PixelFormats.Pbgra32);
        big.Render(dv);
        var small = new TransformedBitmap(big, new ScaleTransform(1.0 / k, 1.0 / k));
        var res = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);
        res.Freeze();
        return res;
    }

    /// <summary>Le logo : carre arrondi en degrade du theme avec un W, comme l'icone du shell.</summary>
    private static BitmapSource DrawWenexa(Palette p, int w, int h) => Render(w, h, dc =>
    {
        var grad = new LinearGradientBrush(Mix(p.Primary, Colors.White, 0.15), p.Tertiary, 45);
        double s = Math.Min(w, h);
        double x = (w - s) / 2, y = (h - s) / 2;
        dc.DrawRoundedRectangle(grad, null, new Rect(x, y, s, s), s * 0.24, s * 0.24);
        var font = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Black, FontStretches.Normal);
        var ft = new FormattedText("W", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, font, s * 0.62,
            new SolidColorBrush(p.Surface), 1.0);
        dc.DrawText(ft, new Point(x + (s - ft.Width) / 2, y + (s - ft.Height) / 2));
    });

    private static BitmapSource DrawWindows(Palette p, int w, int h) => Render(w, h, dc =>
    {
        double s = Math.Min(w, h) * 0.9, g = s * 0.08, q = (s - g) / 2;
        double x = (w - s) / 2, y = (h - s) / 2;
        var b = new SolidColorBrush(p.Primary);
        dc.DrawRectangle(b, null, new Rect(x, y, q, q));
        dc.DrawRectangle(b, null, new Rect(x + q + g, y, q, q));
        dc.DrawRectangle(b, null, new Rect(x, y + q + g, q, q));
        dc.DrawRectangle(b, null, new Rect(x + q + g, y + q + g, q, q));
    });

    private static BitmapSource DrawImage(string path, int w, int h)
    {
        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.DecodePixelWidth = 256;
        img.UriSource = new Uri(path);
        img.EndInit();
        img.Freeze();
        return Render(w, h, dc =>
        {
            double r = Math.Min(w / (double)img.PixelWidth, h / (double)img.PixelHeight);
            double iw = img.PixelWidth * r, ih = img.PixelHeight * r;
            dc.DrawImage(img, new Rect((w - iw) / 2, (h - ih) / 2, iw, ih));
        });
    }

    /// <summary>Deux pixels par caractere : demi-bloc haut en couleur de texte, bas en couleur de fond (24 bits).</summary>
    private static string HalfBlocks(BitmapSource bmp, int w, int h)
    {
        var px = new byte[w * h * 4];
        bmp.CopyPixels(px, w * 4, 0);
        (bool on, byte r, byte g, byte b) At(int x, int y)
        {
            int i = (y * w + x) * 4;
            return (px[i + 3] > 110, px[i + 2], px[i + 1], px[i]);
        }
        var sb = new StringBuilder();
        for (int y = 0; y + 1 < h; y += 2)
        {
            for (int x = 0; x < w; x++)
            {
                var t = At(x, y); var u = At(x, y + 1);
                if (t.on && u.on) sb.Append($"\x1b[38;2;{t.r};{t.g};{t.b};48;2;{u.r};{u.g};{u.b}m\u2580");
                else if (t.on) sb.Append($"\x1b[49;38;2;{t.r};{t.g};{t.b}m\u2580");
                else if (u.on) sb.Append($"\x1b[49;38;2;{u.r};{u.g};{u.b}m\u2584");
                else sb.Append("\x1b[0m ");
            }
            sb.Append("\x1b[0m\n");
        }
        return sb.ToString();
    }
}
