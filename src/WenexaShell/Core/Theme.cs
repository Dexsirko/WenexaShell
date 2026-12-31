using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;

namespace WenexaShell.Core;

public sealed record Palette(
    Color Surface, Color SurfaceContainer, Color SurfaceHigh, Color SurfaceHighest,
    Color OnSurface, Color OnSurfaceVariant, Color Outline,
    Color Primary, Color OnPrimary, Color PrimaryContainer, Color OnPrimaryContainer,
    Color Secondary, Color Tertiary, Color Error);

/// <summary>Couleurs du shell : fixes (themes connus) ou tirees du fond d'ecran, facon Material You.</summary>
public static class Theme
{
    public static bool Dark { get; private set; } = true;
    public static Palette Current { get; private set; } = Named("mocha", dark: true)!;
    public static event Action<Palette>? Changed;

    public static readonly string[] Names =
    [
        "dynamic", "caelestia", "mocha", "macchiato", "frappe", "latte", "nord", "gruvbox", "gruvbox-light",
        "rosepine", "rosepine-moon", "rosepine-dawn", "tokyonight", "tokyonight-storm", "dracula", "everforest",
        "kanagawa", "onedark", "solarized", "solarized-light", "ayu", "oxocarbon", "material", "monochrome",
    ];

    /// <summary>Nom affiche d'un theme.</summary>
    public static string Label(string name) => name switch
    {
        "dynamic" => "Dynamique", "caelestia" => "Caelestia", "mocha" => "Catppuccin Mocha", "macchiato" => "Catppuccin Macchiato",
        "frappe" => "Catppuccin Frappé", "latte" => "Catppuccin Latte", "nord" => "Nord", "gruvbox" => "Gruvbox", "gruvbox-light" => "Gruvbox clair",
        "rosepine" => "Rosé Pine", "rosepine-moon" => "Rosé Pine Moon", "rosepine-dawn" => "Rosé Pine Dawn", "tokyonight" => "Tokyo Night",
        "tokyonight-storm" => "Tokyo Night Storm", "dracula" => "Dracula", "everforest" => "Everforest", "kanagawa" => "Kanagawa",
        "onedark" => "One Dark", "solarized" => "Solarized", "solarized-light" => "Solarized clair", "ayu" => "Ayu Mirage",
        "oxocarbon" => "Oxocarbon", "material" => "Material", "monochrome" => "Monochrome", _ => name,
    };

    /// <summary>Variantes du theme dynamique (comme matugen / Caelestia).</summary>
    public static readonly (string Key, string Label)[] Variants =
    [
        ("tonalspot", "Tonal"), ("vibrant", "Vif"), ("expressive", "Expressif"), ("fidelity", "Fidèle"),
        ("rainbow", "Arc-en-ciel"), ("neutral", "Neutre"), ("monochrome", "Monochrome"),
    ];

    /// <summary>Theme clair natif (sinon le mode clair est calcule depuis la couleur primaire).</summary>
    private static bool IsLightScheme(string n) => n is "latte" or "gruvbox-light" or "rosepine-dawn" or "solarized-light";

    public static void Apply(ShellConfig cfg)
    {
        bool dark = !cfg.Appearance.Mode.Equals("light", StringComparison.OrdinalIgnoreCase);
        Dark = dark;
        Palette? p = null;
        if (cfg.Appearance.Scheme.Equals("dynamic", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                // Wallpaper Engine : on prend l'apercu du fond anime
                string? src = Services.WallpaperEngine.Active ? Services.WallpaperEngine.CurrentPreview() : null;
                p = FromWallpaper(src ?? Wallpaper.CurrentPath(), dark);
            }
            catch (Exception ex) { Log.Error("Couleurs du fond d'ecran", ex); }
        }
        p ??= Named(cfg.Appearance.Scheme, dark) ?? Named("mocha", dark)!;
        Set(p, cfg.Appearance.Transparency);
    }

    private static readonly Dictionary<string, SolidColorBrush> Live = new();

    private static void Set(Palette p, double transparency)
    {
        Current = p;
        var res = Application.Current.Resources;
        byte a = (byte)Math.Round(255 * transparency);
        // comme Caelestia, les couleurs glissent vers le nouveau theme au lieu de sauter
        bool smooth = Live.Count > 0 && Motion.Scale > 0;
        void Brush(string key, Color c, bool translucent = false)
        {
            var target = translucent ? Color.FromArgb(a, c.R, c.G, c.B) : c;
            if (smooth && Live.TryGetValue(key, out var live) && !live.IsFrozen && ReferenceEquals(res[key], live))
                live.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(target, Motion.Ms(520)) { EasingFunction = Motion.Standard });
            else
            {
                var b = new SolidColorBrush(target);
                Live[key] = b;
                res[key] = b;
            }
            res[key + "Color"] = c;
        }
        Brush("Surface", p.Surface, true);
        Brush("SurfaceContainer", p.SurfaceContainer);
        Brush("SurfaceHigh", p.SurfaceHigh);
        Brush("SurfaceHighest", p.SurfaceHighest);
        Brush("OnSurface", p.OnSurface);
        Brush("OnSurfaceVariant", p.OnSurfaceVariant);
        Brush("Outline", p.Outline);
        Brush("Primary", p.Primary);
        Brush("OnPrimary", p.OnPrimary);
        Brush("PrimaryContainer", p.PrimaryContainer);
        Brush("OnPrimaryContainer", p.OnPrimaryContainer);
        Brush("Secondary", p.Secondary);
        Brush("Tertiary", p.Tertiary);
        Brush("Error", p.Error);
        Changed?.Invoke(p);
    }

    private static Color Hex(string s) => (Color)ColorConverter.ConvertFromString(s);

    public static Palette? Named(string name, bool dark)
    {
        // Couleurs : surface, conteneur, haut, plus haut, texte, texte secondaire, contour, primaire, secondaire, tertiaire
        string[]? c = name.ToLowerInvariant() switch
        {
            "mocha" => ["#1e1e2e", "#24243a", "#313244", "#45475a", "#cdd6f4", "#a6adc8", "#6c7086", "#cba6f7", "#89b4fa", "#f5c2e7"],
            "nord" => ["#2e3440", "#353c4a", "#3b4252", "#434c5e", "#eceff4", "#d8dee9", "#616e88", "#88c0d0", "#81a1c1", "#b48ead"],
            "gruvbox" => ["#282828", "#302e2d", "#3c3836", "#504945", "#ebdbb2", "#a89984", "#7c6f64", "#fabd2f", "#83a598", "#d3869b"],
            "rosepine" => ["#191724", "#1f1d2e", "#26233a", "#393552", "#e0def4", "#908caa", "#6e6a86", "#c4a7e7", "#9ccfd8", "#ebbcba"],
            "tokyonight" => ["#1a1b26", "#1f2335", "#292e42", "#3b4261", "#c0caf5", "#a9b1d6", "#565f89", "#7aa2f7", "#bb9af7", "#7dcfff"],
            "caelestia" => ["#0a0f0f", "#121a19", "#1b2524", "#25302f", "#dde4e2", "#bec9c7", "#6f7978", "#9bd0cc", "#b0ccc9", "#d5efff"],
            "macchiato" => ["#24273a", "#292c42", "#363a4f", "#494d64", "#cad3f5", "#a5adcb", "#6e738d", "#c6a0f6", "#8aadf4", "#f5bde6"],
            "frappe" => ["#303446", "#353a4f", "#414559", "#51576d", "#c6d0f5", "#a5adce", "#737994", "#ca9ee6", "#8caaee", "#f4b8e4"],
            "latte" => ["#eff1f5", "#e6e9ef", "#dce0e8", "#ccd0da", "#4c4f69", "#6c6f85", "#9ca0b0", "#8839ef", "#1e66f5", "#ea76cb"],
            "gruvbox-light" => ["#fbf1c7", "#f2e5bc", "#ebdbb2", "#d5c4a1", "#3c3836", "#665c54", "#928374", "#b57614", "#076678", "#8f3f71"],
            "rosepine-moon" => ["#232136", "#2a273f", "#393552", "#44415a", "#e0def4", "#908caa", "#6e6a86", "#c4a7e7", "#9ccfd8", "#ea9a97"],
            "rosepine-dawn" => ["#faf4ed", "#fffaf3", "#f2e9e1", "#dfdad9", "#575279", "#797593", "#9893a5", "#907aa9", "#56949f", "#d7827e"],
            "tokyonight-storm" => ["#24283b", "#292e42", "#2f3549", "#3b4261", "#c0caf5", "#a9b1d6", "#565f89", "#7aa2f7", "#bb9af7", "#7dcfff"],
            "dracula" => ["#282a36", "#2d2f3d", "#343746", "#44475a", "#f8f8f2", "#c5c8d6", "#6272a4", "#bd93f9", "#8be9fd", "#ff79c6"],
            "everforest" => ["#2d353b", "#343f44", "#3d484d", "#475258", "#d3c6aa", "#9da9a0", "#7a8478", "#a7c080", "#83c092", "#d699b6"],
            "kanagawa" => ["#1f1f28", "#252530", "#2a2a37", "#363646", "#dcd7ba", "#c8c093", "#727169", "#7e9cd8", "#957fb8", "#e6c384"],
            "onedark" => ["#282c34", "#2c313a", "#31353f", "#3e4451", "#abb2bf", "#9da5b4", "#5c6370", "#61afef", "#c678dd", "#98c379"],
            "solarized" => ["#002b36", "#06323d", "#073642", "#0e4552", "#eee8d5", "#93a1a1", "#586e75", "#268bd2", "#2aa198", "#d33682"],
            "solarized-light" => ["#fdf6e3", "#f6efdc", "#eee8d5", "#e3dcc8", "#073642", "#586e75", "#93a1a1", "#268bd2", "#2aa198", "#d33682"],
            "ayu" => ["#1f2430", "#242936", "#2a3140", "#343d4f", "#cccac2", "#a6a49e", "#707a8c", "#ffcc66", "#73d0ff", "#d5ff80"],
            "oxocarbon" => ["#161616", "#1c1c1c", "#262626", "#393939", "#f2f4f8", "#dde1e6", "#6f6f6f", "#78a9ff", "#be95ff", "#ff7eb6"],
            "material" => ["#212121", "#262626", "#2c2c2c", "#383838", "#eeffff", "#b0bec5", "#616161", "#82aaff", "#c792ea", "#89ddff"],
            "monochrome" => ["#121212", "#181818", "#212121", "#2c2c2c", "#e6e6e6", "#b3b3b3", "#6b6b6b", "#d9d9d9", "#a6a6a6", "#bfbfbf"],
            _ => null,
        };
        if (c == null) return null;
        var primary = Hex(c[7]);
        string key = name.ToLowerInvariant();
        if (IsLightScheme(key))
        {
            // vraie palette claire : texte clair sur la couleur primaire foncee
            return new Palette(Hex(c[0]), Hex(c[1]), Hex(c[2]), Hex(c[3]), Hex(c[4]), Hex(c[5]), Hex(c[6]),
                primary, Lighten(primary, 0.92), Lighten(primary, 0.75), Darken(primary, 0.55),
                Hex(c[8]), Hex(c[9]), Hex("#d20f39"));
        }
        if (!dark) return FromSeed(Hsl.From(primary).H, Hsl.From(primary).S, dark: false);
        return new Palette(Hex(c[0]), Hex(c[1]), Hex(c[2]), Hex(c[3]), Hex(c[4]), Hex(c[5]), Hex(c[6]),
            primary, Darken(primary, 0.75), Darken(primary, 0.55), Lighten(primary, 0.6),
            Hex(c[8]), Hex(c[9]), Hex("#f38ba8"));
    }

    private static Color Darken(Color c, double k) => Color.FromRgb((byte)(c.R * (1 - k)), (byte)(c.G * (1 - k)), (byte)(c.B * (1 - k)));
    private static Color Lighten(Color c, double k) => Color.FromRgb((byte)(c.R + (255 - c.R) * k), (byte)(c.G + (255 - c.G) * k), (byte)(c.B + (255 - c.B) * k));

    /// <summary>Teinte dominante du fond d'ecran (histogramme ponderé par la saturation).</summary>
    public static Palette? FromWallpaper(string? path, bool dark)
    {
        if (path == null || !File.Exists(path)) return null;
        BitmapSource bmp;
        using (var fs = File.OpenRead(path))
        {
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.DecodePixelWidth = 96;
            img.StreamSource = fs;
            img.EndInit();
            bmp = new FormatConvertedBitmap(img, PixelFormats.Bgra32, null, 0);
        }
        int w = bmp.PixelWidth, h = bmp.PixelHeight, stride = w * 4;
        var px = new byte[stride * h];
        bmp.CopyPixels(px, stride, 0);

        var weight = new double[36];
        var hueSum = new double[36];
        double satSum = 0; int n = 0;
        for (int i = 0; i < px.Length; i += 4)
        {
            var hsl = Hsl.From(Color.FromRgb(px[i + 2], px[i + 1], px[i]));
            double chroma = hsl.S * (1 - Math.Abs(2 * hsl.L - 1));
            if (hsl.L < 0.08 || hsl.L > 0.95) continue;
            int bin = Math.Clamp((int)(hsl.H / 10), 0, 35);
            weight[bin] += chroma + 0.01;
            hueSum[bin] += hsl.H * (chroma + 0.01);
            satSum += hsl.S; n++;
        }
        int best = Array.IndexOf(weight, weight.Max());
        double hue = weight[best] > 0 ? hueSum[best] / weight[best] : 260;
        double sat = n > 0 ? satSum / n : 0.3;
        return FromSeed(hue, sat, dark, App.Config.Appearance.Variant);
    }

    public static Palette FromSeed(double h, double s, bool dark, string variant = "tonalspot")
    {
        // variantes : saturation globale (k), saturation du primaire, decalage des couleurs d'accent
        (double k, double ps, double d2, double d3) = variant switch
        {
            "vibrant" => (1.5, 0.9, 30, 75),
            "expressive" => (1.2, 0.7, 120, 220),
            "fidelity" => (1.0, Math.Clamp(s * 1.4, 0.3, 0.95), 15, 40),
            "rainbow" => (1.3, 0.75, 90, 180),
            "neutral" => (0.4, 0.3, 20, 50),
            "monochrome" => (0.0, 0.0, 0, 0),
            _ => (1.0, Math.Clamp(s * 1.2, 0.35, 0.85), 25, 60),
        };
        Color C(double hue, double sat, double l) => new Hsl((hue % 360 + 360) % 360, Math.Clamp(sat * (sat == ps ? 1 : k), 0, 1), l).ToColor();
        if (dark)
            return new Palette(
                C(h, 0.18, 0.075), C(h, 0.16, 0.11), C(h, 0.14, 0.16), C(h, 0.12, 0.21),
                C(h, 0.25, 0.91), C(h, 0.14, 0.72), C(h, 0.10, 0.45),
                C(h, ps, 0.80), C(h, 0.55, 0.17), C(h, 0.35, 0.30), C(h, 0.65, 0.90),
                C(h + d2, 0.35, 0.76), C(h + d3, 0.45, 0.78), C(0, 0.75, 0.75));
        return new Palette(
            C(h, 0.30, 0.97), C(h, 0.25, 0.93), C(h, 0.22, 0.89), C(h, 0.20, 0.85),
            C(h, 0.25, 0.12), C(h, 0.12, 0.35), C(h, 0.10, 0.55),
            C(h, ps, 0.42), C(h, 0.30, 0.98), C(h, 0.55, 0.86), C(h, 0.60, 0.15),
            C(h + d2, 0.30, 0.40), C(h + d3, 0.40, 0.42), C(0, 0.65, 0.45));
    }

    public readonly record struct Hsl(double H, double S, double L)
    {
        public static Hsl From(Color c)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            double l = (max + min) / 2, d = max - min;
            if (d < 1e-9) return new Hsl(0, 0, l);
            double s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
            double hh = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
            return new Hsl(hh * 60, s, l);
        }

        public Color ToColor()
        {
            double c = (1 - Math.Abs(2 * L - 1)) * S, hp = H / 60, x = c * (1 - Math.Abs(hp % 2 - 1)), m = L - c / 2;
            (double r, double g, double b) = hp switch
            {
                < 1 => (c, x, 0d), < 2 => (x, c, 0d), < 3 => (0d, c, x), < 4 => (0d, x, c), < 5 => (x, 0d, c), _ => (c, 0d, x),
            };
            byte B(double v) => (byte)Math.Clamp(Math.Round((v + m) * 255), 0, 255);
            return Color.FromRgb(B(r), B(g), B(b));
        }
    }
}

public static class Wallpaper
{
    public static readonly string[] Extensions = [".jpg", ".jpeg", ".png", ".bmp", ".webp"];

    public static string? CurrentPath()
    {
        var sb = new StringBuilder(1024);
        if (Native.SystemParametersInfo(Native.SPI_GETDESKWALLPAPER, (uint)sb.Capacity, sb, 0))
        {
            var p = sb.ToString();
            if (p.Length > 0 && File.Exists(p)) return p;
        }
        var t = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper");
        return File.Exists(t) ? t : null;
    }

    public static bool Set(string path)
    {
        if (!File.Exists(path)) return false;
        return Native.SystemParametersInfo(Native.SPI_SETDESKWALLPAPER, 0, path, Native.SPIF_UPDATEINIFILE | Native.SPIF_SENDCHANGE);
    }

    /// <summary>
    /// Change le fond avec un fondu enchaine (Windows le change d'un coup) : l'ancien fond est affiche
    /// au-dessus du bureau, on applique le nouveau hors du fil d'interface (l'appel bloque ~1 s), puis l'ancien s'efface.
    /// </summary>
    public static async Task<bool> SetAnimatedAsync(string path)
    {
        if (!File.Exists(path)) return false;
        var old = CurrentPath();
        var covers = new List<System.Windows.Window>();
        if (old != null && Motion.Scale > 0)
        {
            try
            {
                var img = new System.Windows.Media.Imaging.BitmapImage();
                img.BeginInit();
                img.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                img.DecodePixelWidth = 1920;
                img.UriSource = new Uri(old);
                img.EndInit();
                img.Freeze();
                foreach (var m in Native.Monitors())
                {
                    var w = new Ui.WallpaperCover(img);
                    w.ShowAt(m.Bounds);
                    covers.Add(w);
                }
            }
            catch { foreach (var c in covers) c.Close(); covers.Clear(); }
        }
        bool ok = await Task.Run(() => Set(path));
        await Task.Delay(120); // laisse Windows redessiner le bureau sous le voile
        foreach (var c in covers) ((Ui.WallpaperCover)c).FadeAndClose();
        return ok;
    }

    public static List<string> List(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return [];
            return Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                .Where(f => Extensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch { return []; }
    }
}
