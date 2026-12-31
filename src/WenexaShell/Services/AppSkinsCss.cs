using System.Globalization;
using System.Text;
using System.Windows.Media;
using WenexaShell.Core;

namespace WenexaShell.Services;

/// <summary>
/// Feuilles de style de Spotify et de Discord, calculees depuis la palette du shell (facon Caelestia :
/// cadre sombre, panneaux arrondis un cran plus clairs, couleur principale sur tout ce qui est actif).
/// </summary>
public static partial class AppSkins
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // ------------------------------------------------------------------ outils de couleur

    private static string Hex(Color c) => $"#{c.R:x2}{c.G:x2}{c.B:x2}";
    private static string Rgb(Color c) => $"{c.R},{c.G},{c.B}";
    private static string Rgba(Color c, double a) => $"rgba({c.R},{c.G},{c.B},{a.ToString("0.###", Inv)})";
    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * t), (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));

    private static double Luma(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;
    private static bool IsDark(Palette p) => Luma(p.Surface) < 0.5;
    /// <summary>Survol d'un bouton plein : plus clair sur un theme sombre, plus fonce sur un theme clair.</summary>
    private static Color Hover(Color c, bool dark, double t = 0.12) => Mix(c, dark ? Colors.White : Colors.Black, t);
    private static Color Press(Color c, bool dark, double t = 0.14) => Mix(c, dark ? Colors.Black : Colors.White, t);

    private static (double H, double S, double L) ToHsl(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), l = (max + min) / 2, d = max - min;
        if (d < 1e-9) return (0, 0, l);
        double s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
        double h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        return (h * 60, s, l);
    }

    /// <summary>Triplet "H S% L%" pour les variables -hsl de Discord (utilisees en hsl(var(--x)/1)).</summary>
    private static string HslTriplet(double h, double s, double l) =>
        $"{h.ToString("0.#", Inv)} {(s * 100).ToString("0.#", Inv)}% {(l * 100).ToString("0.##", Inv)}%";

    private static void Var(StringBuilder sb, string name, string value) => sb.Append("  ").Append(name).Append(": ").Append(value).Append(" !important;\n");

    // ================================================================== Spotify

    private sealed record SpotifySet(
        Color Base, Color Highlight, Color Press, Color ElevBase, Color ElevHighlight, Color ElevPress,
        Color Tint, double TintA, Color Text, Color Subdued, Color Accent, Color EssentialSubdued, Color DecorativeSubdued);

    /// <summary>Les 26 variables d'un "jeu" encore de Spotify (encore-base-set, encore-app-frame-set...).</summary>
    private static void EncoreSet(StringBuilder sb, string selectors, SpotifySet s, Palette p, bool keepStatus)
    {
        sb.Append(selectors).Append(" {\n");
        Var(sb, "--background-base", Hex(s.Base));
        Var(sb, "--background-highlight", Hex(s.Highlight));
        Var(sb, "--background-press", Hex(s.Press));
        Var(sb, "--background-elevated-base", Hex(s.ElevBase));
        Var(sb, "--background-elevated-highlight", Hex(s.ElevHighlight));
        Var(sb, "--background-elevated-press", Hex(s.ElevPress));
        Var(sb, "--background-tinted-base", Rgba(s.Tint, s.TintA));
        Var(sb, "--background-tinted-highlight", Rgba(s.Tint, s.TintA + 0.04));
        Var(sb, "--background-tinted-press", Rgba(s.Tint, s.TintA + 0.11));
        Var(sb, "--text-base", Hex(s.Text));
        Var(sb, "--text-subdued", Hex(s.Subdued));
        Var(sb, "--text-bright-accent", Hex(s.Accent));
        Var(sb, "--text-positive", Hex(s.Accent));
        Var(sb, "--essential-base", Hex(s.Text));
        Var(sb, "--essential-subdued", Hex(s.EssentialSubdued));
        Var(sb, "--essential-bright-accent", Hex(s.Accent));
        Var(sb, "--essential-positive", Hex(s.Accent));
        Var(sb, "--decorative-base", Hex(s.Text));
        Var(sb, "--decorative-subdued", Hex(s.DecorativeSubdued));
        if (keepStatus)
        {
            Var(sb, "--text-negative", Hex(p.Error));
            Var(sb, "--essential-negative", Hex(p.Error));
            Var(sb, "--text-announcement", Hex(p.Secondary));
            Var(sb, "--essential-announcement", Hex(p.Secondary));
        }
        sb.Append("}\n");
    }

    private static string EncoreSelectors(string set) =>
        $".encore-dark-theme .encore-{set}-set, .encore-light-theme .encore-{set}-set";

    internal static string SpotifyCss(Palette p)
    {
        bool dark = IsDark(p);
        Color S = p.Surface, C = p.SurfaceContainer, Hi = p.SurfaceHigh, Hh = p.SurfaceHighest;
        Color T = p.OnSurface, M = p.OnSurfaceVariant, O = p.Outline, P = p.Primary, OP = p.OnPrimary;
        Color HhPress = Mix(Hh, T, 0.08);

        var sb = new StringBuilder();
        sb.Append("/* wenexa-skin : couleurs de WenexaShell pour Spotify (genere automatiquement, ne pas modifier) */\n");

        // couleurs de base + variables Spicetify (si l'interface a ete modifiee par Spicetify elle les utilise partout)
        sb.Append(":root, .encore-dark-theme, .encore-light-theme {\n");
        (string, Color)[] wx =
        [
            ("surface", S), ("container", C), ("high", Hi), ("highest", Hh), ("text", T), ("muted", M), ("outline", O),
            ("primary", P), ("on-primary", OP), ("primary-container", p.PrimaryContainer), ("on-primary-container", p.OnPrimaryContainer),
            ("secondary", p.Secondary), ("tertiary", p.Tertiary), ("error", p.Error),
        ];
        foreach (var (n, c) in wx) { Var(sb, "--wx-" + n, Hex(c)); Var(sb, "--wx-rgb-" + n, Rgb(c)); }
        // les verts de Spotify ecrits en dur dans ses feuilles sont remplaces par var(--wenexa-accent, #vert)
        Var(sb, "--wenexa-accent", Hex(P));
        Var(sb, "--wenexa-accent-hover", Hex(Hover(P, dark)));
        Var(sb, "--wenexa-accent-press", Hex(Press(P, dark)));
        void Spice(string n, Color c) { Var(sb, "--spice-" + n, Hex(c)); Var(sb, "--spice-rgb-" + n, Rgb(c)); }
        Spice("text", T); Spice("subtext", M); Spice("main", C); Spice("main-elevated", Hi);
        Spice("sidebar", S); Spice("player", S); Spice("card", Hi); Spice("shadow", Colors.Black);
        Spice("selected-row", M); Spice("button", P); Spice("button-active", P); Spice("button-disabled", O);
        Spice("tab-active", Hi); Spice("notification", P); Spice("notification-error", p.Error); Spice("misc", O);
        Spice("highlight", Hi); Spice("highlight-elevated", Hh);
        Var(sb, "--encore-focus-outline-color", Hex(P));
        Var(sb, "--generic-tooltip-background-color", Hex(Hh));
        // paroles : fond et couleurs tires de la pochette -> couleurs du theme
        Var(sb, "--lyrics-color-background", Hex(Mix(C, P, 0.18)));
        Var(sb, "--lyrics-color-active", Hex(T));
        Var(sb, "--lyrics-color-inactive", Rgba(M, 0.55));
        Var(sb, "--lyrics-color-passed", Hex(P));
        sb.Append("}\n");

        // jeu de base : vue principale, cartes, menus
        EncoreSet(sb, ":root, .encore-dark-theme, .encore-light-theme, .encore-dark-theme .encore-base-set, .encore-light-theme .encore-base-set",
            new SpotifySet(C, Hi, Hh, Hi, Hh, HhPress, T, 0.10, T, M, P, O, Hh), p, true);
        sb.Append($".encore-dark-theme > *, .encore-light-theme > *, .encore-dark-theme .encore-base-set > *, .encore-light-theme .encore-base-set > * {{ --parents-essential-base: {Hex(T)} !important; }}\n");

        // cadre de l'appli : fond autour des panneaux, barre du haut, barre de lecture
        EncoreSet(sb, EncoreSelectors("app-frame"), new SpotifySet(S, C, Hi, C, Hi, Hh, T, 0.12, T, M, P, O, Hi), p, false);
        sb.Append($"{EncoreSelectors("app-frame").Replace("-set", "-set > *")} {{ --parents-essential-base: {Hex(T)} !important; }}\n");

        // boutons verts (lecture, suivre, s'abonner...) -> couleur principale
        var accent = new SpotifySet(P, Hover(P, dark), Press(P, dark), Hover(P, dark), Hover(P, dark), Press(P, dark), P, 1, OP, OP, OP, OP, Press(P, dark));
        EncoreSet(sb, EncoreSelectors("bright-accent") + ", " + EncoreSelectors("positive"), accent, p, false);
        sb.Append($"{(EncoreSelectors("bright-accent") + ", " + EncoreSelectors("positive")).Replace("-set", "-set > *")} {{ --parents-essential-base: {Hex(OP)} !important; }}\n");
        EncoreSet(sb, EncoreSelectors("positive-subdued"),
            new SpotifySet(p.PrimaryContainer, Hover(p.PrimaryContainer, dark), Press(p.PrimaryContainer, dark), p.PrimaryContainer, Hover(p.PrimaryContainer, dark),
                Press(p.PrimaryContainer, dark), p.OnPrimaryContainer, 0.12, p.OnPrimaryContainer, p.OnPrimaryContainer, p.OnPrimaryContainer, p.OnPrimaryContainer, p.PrimaryContainer), p, false);
        // fonds "sourds" (barre laterale, lecteur plein ecran) et blocs inverses (bulles, puces blanches)
        EncoreSet(sb, EncoreSelectors("muted-accent") + ", " + EncoreSelectors("inverted-dark"),
            new SpotifySet(S, C, Hi, C, Hi, Hh, T, 0.10, T, M, P, O, Hi), p, false);
        EncoreSet(sb, EncoreSelectors("inverted") + ", " + EncoreSelectors("inverted-light"),
            new SpotifySet(T, Mix(T, S, 0.08), Mix(T, S, 0.16), Mix(T, S, 0.08), Mix(T, S, 0.12), Mix(T, S, 0.16), S, 0.10, S, Mix(S, T, 0.35), Press(P, !dark, 0.35), Mix(S, T, 0.45), Mix(T, S, 0.2)), p, false);
        EncoreSet(sb, EncoreSelectors("announcement"),
            new SpotifySet(p.Secondary, Hover(p.Secondary, dark), Press(p.Secondary, dark), Hover(p.Secondary, dark), Hover(p.Secondary, dark), Press(p.Secondary, dark), S, 0.12, S, S, S, S, Press(p.Secondary, dark)), p, false);

        string sf = Hex(S), ct = Hex(C), hi = Hex(Hi), hh = Hex(Hh), tx = Hex(T), mu = Hex(M), pr = Hex(P), op = Hex(OP);
        sb.Append($$"""
            /* cadre facon Caelestia : fond profond, panneaux arrondis un cran plus clairs */
            html, body, .Root, .Root__top-container { background-color: {{sf}} !important; }
            .Root__globalNav, .Root__now-playing-bar, [data-testid="now-playing-bar"] { background-color: {{sf}} !important; }
            .Root__main-view { background-color: {{ct}} !important; border-radius: 16px !important; overflow: hidden !important;
              box-shadow: inset 0 0 0 1px {{Rgba(O, 0.18)}} !important; }
            .Root__nav-bar > *, .Root__right-sidebar > * { border-radius: 16px !important; }
            .Root__nav-bar, .Root__right-sidebar { --background-base: {{ct}} !important; }
            /* en-tetes : plus de degrade pris sur la pochette, une teinte du theme a la place */
            [data-testid="entity-header"], [data-testid="action-bar"], [data-testid="overscroll-background"] {
              --background-color: {{Hex(Mix(C, P, 0.22))}} !important; --extracted-entity-color: {{Hex(Mix(C, P, 0.22))}} !important; }
            /* boutons de lecture */
            [data-testid="play-button"] > span, [data-testid="play-button"] [class*="ButtonInner"], .encore-bright-accent-set[data-encore-id="buttonPrimary"] {
              background-color: {{pr}} !important; color: {{op}} !important; }
            [data-testid="control-button-playpause"] { background-color: {{pr}} !important; color: {{op}} !important; border-radius: 50% !important; }
            [data-testid="control-button-playpause"]:hover { background-color: {{Hex(Hover(P, dark))}} !important; }
            [data-testid="control-button-playpause"] svg, [data-testid="play-button"] svg { fill: {{op}} !important; color: {{op}} !important; }
            /* barres de progression et de volume : toujours a la couleur principale */
            .progress-bar, [data-testid="progress-bar"], [data-testid="playback-progressbar"] .progress-bar, [data-testid="volume-bar"] .progress-bar {
              --fg-color: {{pr}} !important; --is-active-fg-color: {{pr}} !important; --mg-color: {{Rgba(P, 0.55)}} !important;
              --bg-color: {{Rgba(T, 0.18)}} !important; --progress-bar-bg-color: {{Rgba(T, 0.18)}} !important;
              --progress-bar-color: {{pr}} !important; --progress-bar-height: 5px !important; }
            /* lignes selectionnees, onglets et puces actives */
            [role="row"][aria-selected="true"] > div { background-color: {{Rgba(P, 0.16)}} !important; }
            button[role="checkbox"][aria-checked="true"], button[aria-pressed="true"][data-encore-id="chip"] {
              background-color: {{pr}} !important; color: {{op}} !important; }
            /* menus contextuels et infobulles */
            ul[role="menu"] {
              background-color: {{hi}} !important; color: {{tx}} !important; border-radius: 14px !important;
              border: 1px solid {{Rgba(O, 0.28)}} !important; box-shadow: 0 12px 32px rgba(0,0,0,.45) !important; }
            [role="menuitem"]:hover, [role="menuitem"]:focus-visible, [role="menuitemradio"]:hover { background-color: {{Rgba(T, 0.08)}} !important; border-radius: 8px !important; }
            [role="menuitemradio"][aria-checked="true"], [role="menuitemcheckbox"][aria-checked="true"] { color: {{pr}} !important; }
            [role="tooltip"] { background-color: {{hh}} !important; color: {{tx}} !important; border-radius: 10px !important; }
            /* recherche et champs */
            input[type="search"], form[role="search"] input, [data-testid="search-input"] {
              background-color: {{hi}} !important; color: {{tx}} !important; border-radius: 999px !important; }
            input::placeholder { color: {{mu}} !important; }
            /* liens, titres actifs */
            a:focus-visible, button:focus-visible { outline-color: {{pr}} !important; }
            ::selection { background: {{Hex(p.PrimaryContainer)}}; color: {{Hex(p.OnPrimaryContainer)}}; }
            /* barres de defilement fines et arrondies */
            .os-scrollbar-handle, ::-webkit-scrollbar-thumb { background-color: {{Rgba(M, 0.35)}} !important; border-radius: 8px !important; }
            .os-scrollbar-handle:hover, ::-webkit-scrollbar-thumb:hover { background-color: {{Rgba(M, 0.55)}} !important; }
            ::-webkit-scrollbar-track, .os-scrollbar-track { background: transparent !important; }

            """);
        return sb.ToString();
    }

    // ================================================================== Discord

    // clarte (en %) de --neutral-1 a --neutral-100 et de --blurple-1 a --blurple-100 dans Discord (fin 2026) :
    // on garde l'echelle de Discord mais avec la teinte du theme, pour que tout ce qu'on ne couvre pas suive aussi
    private static readonly double[] NeutralL =
    [
        100.0, 98.4, 97.1, 95.5, 94.1, 92.5, 91.4, 89.8, 88.4, 86.9, 85.5, 83.9, 82.7, 81.2, 79.8, 78.2, 77.1, 75.5, 74.1, 72.5,
        71.4, 70.0, 68.4, 67.3, 65.7, 64.3, 63.1, 61.6, 60.4, 59.0, 57.6, 56.3, 55.1, 53.5, 52.4, 51.0, 49.6, 48.2, 47.1, 45.9,
        44.3, 43.1, 42.0, 40.6, 39.4, 38.2, 36.9, 35.5, 34.3, 33.1, 32.4, 31.8, 31.2, 30.6, 29.8, 29.2, 28.4, 28.0, 27.3, 26.5,
        25.9, 25.3, 24.7, 23.9, 23.5, 22.7, 22.2, 21.6, 21.0, 20.4, 19.6, 19.2, 18.4, 18.0, 17.3, 16.7, 16.3, 15.5, 15.1, 14.3,
        13.7, 13.3, 12.5, 12.2, 11.4, 11.0, 10.4, 9.8, 9.2, 8.8, 8.0, 7.5, 6.9, 5.9, 5.1, 4.3, 3.1, 2.2, 1.0, 0.0,
    ];

    private static readonly double[] BlurpleL =
    [
        95.1, 94.5, 93.7, 92.9, 92.4, 91.6, 91.0, 90.2, 89.6, 89.0, 88.2, 87.6, 86.9, 86.3, 85.7, 85.1, 84.5, 83.7, 83.1, 82.5,
        82.0, 81.4, 80.8, 80.2, 79.6, 79.0, 78.2, 77.8, 77.1, 76.5, 75.7, 74.9, 74.5, 73.7, 73.3, 72.5, 72.0, 71.4, 70.8, 70.2,
        69.4, 69.0, 68.4, 67.8, 67.3, 66.9, 66.3, 65.9, 65.1, 64.7, 63.1, 61.6, 60.0, 58.6, 57.1, 55.7, 54.3, 52.7, 51.4, 50.0,
        48.6, 47.3, 46.1, 44.7, 43.3, 42.2, 40.8, 39.6, 38.2, 37.1, 35.7, 34.5, 33.5, 32.4, 31.2, 29.8, 28.6, 27.5, 26.3, 25.3,
        24.1, 22.9, 21.8, 21.0, 19.8, 18.8, 17.6, 16.7, 15.7, 14.5, 13.7, 12.5, 11.6, 10.6, 9.2, 8.0, 6.7, 4.9, 2.5, 0.0,
    ];

    /// <summary>Nuance de la couleur principale qui remplace le "blurple" de Discord au rang n (50 = la couleur elle-meme).</summary>
    private static Color AccentStep(Color primary, double origL)
    {
        const double baseL = 64.7;
        return origL >= baseL
            ? Mix(primary, Colors.White, Math.Clamp((origL - baseL) / (100 - baseL), 0, 1) * 0.9)
            : Mix(primary, Colors.Black, Math.Clamp((baseL - origL) / baseL, 0, 1));
    }

    internal static string DiscordCss(Palette p)
    {
        bool dark = IsDark(p);
        Color S = p.Surface, C = p.SurfaceContainer, Hi = p.SurfaceHigh, Hh = p.SurfaceHighest;
        Color S2 = Mix(S, C, 0.5), CHi = Mix(C, Hi, 0.5), HiHh = Mix(Hi, Hh, 0.5);
        Color T = p.OnSurface, M = p.OnSurfaceVariant, O = p.Outline, P = p.Primary, OP = p.OnPrimary;
        Color Sub = Mix(M, T, 0.3), Err = p.Error;

        var sb = new StringBuilder();
        sb.Append("/* wenexa-skin : couleurs de WenexaShell pour Discord (genere automatiquement, ne pas modifier) */\n");

        // 1) echelles de base de Discord, reteintees (gris -> teinte de la surface, blurple -> couleur principale)
        sb.Append(":root, .visual-refresh {\n");
        var (nh, ns, _) = ToHsl(S);
        ns = Math.Min(ns, 0.30);
        for (int i = 0; i < NeutralL.Length; i++)
            Var(sb, $"--neutral-{i + 1}-hsl", HslTriplet(nh, ns, NeutralL[i] / 100));
        for (int i = 0; i < BlurpleL.Length; i++)
        {
            var (bh, bs, bl) = ToHsl(AccentStep(P, BlurpleL[i]));
            Var(sb, $"--blurple-{i + 1}-hsl", HslTriplet(bh, bs, bl));
        }
        // ancienne echelle "brand" (100 a 900) : 500 = couleur principale
        foreach (var n in new[] { 100, 130, 160, 200, 230, 260, 300, 330, 345, 360, 400, 430, 460, 500, 530, 560, 600, 630, 660, 700, 730, 760, 800, 830, 860, 900 })
        {
            var step = n <= 500 ? Mix(P, Colors.White, (500 - n) / 500.0 * 0.9) : Mix(P, Colors.Black, (n - 500) / 500.0 * 0.95);
            var (bh, bs, bl) = ToHsl(step);
            Var(sb, $"--brand-{n}-hsl", HslTriplet(bh, bs, bl));
            Var(sb, $"--brand-{n}", Hex(step));
        }
        Var(sb, "--brand-experiment", Hex(P));
        Var(sb, "--brand-experiment-560", Hex(Press(P, true)));
        Var(sb, "--radius-xs", "6px"); Var(sb, "--radius-sm", "10px"); Var(sb, "--radius-md", "14px"); Var(sb, "--radius-lg", "18px");
        sb.Append("}\n");

        // 2) variables "semantiques" : themes sombre, plus sombre, minuit et clair (pas les profils personnalises)
        sb.Append(":root, .visual-refresh, .theme-dark:not(.custom-user-profile-theme), .theme-darker:not(.custom-user-profile-theme), "
                  + ".theme-midnight:not(.custom-user-profile-theme), .theme-light:not(.custom-user-profile-theme) {\n");
        string s = Hex(S), s2 = Hex(S2), c = Hex(C), chi = Hex(CHi), hi = Hex(Hi), hihh = Hex(HiHh), hh = Hex(Hh);
        string t = Hex(T), m = Hex(M), sub = Hex(Sub), o = Hex(O), pr = Hex(P), op = Hex(OP), err = Hex(Err);
        string hov = Hex(Hover(P, dark)), prs = Hex(Press(P, dark));
        (string, string)[] vars =
        [
            ("--wx-surface", s), ("--wx-container", c), ("--wx-high", hi), ("--wx-highest", hh),
            ("--wx-text", t), ("--wx-muted", m), ("--wx-primary", pr), ("--wx-on-primary", op),
            // fonds (refonte 2025)
            ("--app-frame-background", s), ("--app-frame-border", Rgba(O, 0.18)),
            ("--background-base-lowest", s), ("--background-base-lower", s2), ("--background-base-low", c),
            ("--background-surface-high", hi), ("--background-surface-higher", hihh), ("--background-surface-highest", hh),
            ("--chat-background", c), ("--chat-background-default", c), ("--home-background", c),
            ("--channel-background-default", s2), ("--panel-bg", s2), ("--bg-surface-raised", hi), ("--bg-surface-overlay", hi),
            ("--card-background-default", chi), ("--card-border-default", Rgba(O, 0.2)), ("--card-secondary-bg", Rgba(T, 0.05)),
            ("--modal-background", c), ("--modal-footer-background", s2), ("--background-scrim", Rgba(Colors.Black, 0.6)),
            ("--bg-overlay-chat", c), ("--bg-overlay-app-frame", s), ("--bg-overlay-floating", hi), ("--bg-overlay-1", s), ("--bg-overlay-2", s2),
            ("--bg-overlay-3", c), ("--bg-overlay-4", chi), ("--bg-overlay-5", hi), ("--bg-overlay-6", hh),
            ("--bg-overlay-hover", Rgba(T, 0.06)), ("--bg-overlay-active", Rgba(T, 0.10)), ("--bg-overlay-selected", Rgba(P, 0.16)),
            ("--bg-base-primary", c), ("--bg-base-secondary", s2), ("--bg-base-tertiary", s),
            ("--bg-mod-faint", Rgba(T, 0.04)), ("--bg-mod-subtle", Rgba(T, 0.06)), ("--bg-mod-strong", Rgba(T, 0.12)),
            ("--background-mod-muted", Rgba(T, 0.04)), ("--background-mod-subtle", Rgba(T, 0.06)),
            ("--background-mod-normal", Rgba(T, 0.10)), ("--background-mod-strong", Rgba(T, 0.16)),
            // anciennes variables (themes classiques)
            ("--background-primary", c), ("--background-secondary", s2), ("--background-secondary-alt", chi),
            ("--background-tertiary", s), ("--background-floating", hi), ("--background-nested-floating", hh), ("--background-accent", hh),
            ("--background-code", s2), ("--channeltextarea-background", hi), ("--chat-input-container-background", hi),
            ("--input-background", hi), ("--input-background-default", hi), ("--deprecated-text-input-bg", hi),
            ("--background-modifier-hover", Rgba(T, 0.06)), ("--background-modifier-active", Rgba(T, 0.10)),
            ("--background-modifier-selected", Rgba(P, 0.16)), ("--background-modifier-accent", Rgba(O, 0.3)),
            // survol / selection
            ("--interactive-background-default", "transparent"), ("--interactive-background-hover", Rgba(T, 0.06)),
            ("--interactive-background-active", Rgba(T, 0.10)), ("--interactive-background-selected", Rgba(P, 0.16)),
            ("--interactive-accent-background-default", Rgba(P, 0.12)), ("--interactive-accent-background-hover", Rgba(P, 0.18)),
            ("--interactive-accent-background-active", Rgba(P, 0.24)), ("--interactive-accent-background-selected", Rgba(P, 0.24)),
            ("--message-background-hover", Rgba(T, 0.035)), ("--background-message-hover", Rgba(T, 0.035)),
            ("--message-highlight-background-default", Rgba(P, 0.10)), ("--message-highlight-background-hover", Rgba(P, 0.14)),
            ("--message-mentioned-background-default", Rgba(p.Tertiary, 0.10)), ("--message-mentioned-background-hover", Rgba(p.Tertiary, 0.14)),
            ("--background-mentioned", Rgba(p.Tertiary, 0.10)), ("--background-mentioned-hover", Rgba(p.Tertiary, 0.14)),
            ("--background-message-highlight", Rgba(P, 0.10)), ("--background-message-highlight-hover", Rgba(P, 0.14)),
            ("--info-mention-background", Rgba(p.Tertiary, 0.10)),
            ("--user-profile-background-hover", Rgba(T, 0.06)), ("--user-profile-toolbar-background", hi), ("--user-profile-overlay-background", Rgba(S, 0.65)),
            ("--reaction-background-default", Rgba(T, 0.06)), ("--reaction-background-hover", Rgba(T, 0.10)),
            ("--reaction-background-reacted-default", Rgba(P, 0.18)), ("--reaction-background-reacted-hover", Rgba(P, 0.24)),
            ("--reaction-border-reacted-default", pr), ("--reaction-text-reacted-default", pr),
            ("--togglebutton-background-selected", Rgba(P, 0.18)), ("--togglebutton-background-selected-hover", Rgba(P, 0.24)),
            ("--togglebutton-border-selected", pr),
            // mentions (puce @nom)
            ("--mention-background", Hex(p.PrimaryContainer)), ("--mention-foreground", Hex(p.OnPrimaryContainer)),
            // textes
            ("--text-default", t), ("--text-normal", t), ("--text-strong", t), ("--header-primary", t),
            ("--text-muted", m), ("--header-secondary", m), ("--channels-default", m), ("--chat-text-muted", m),
            ("--text-subtle", sub), ("--channel-text-area-placeholder", m), ("--input-placeholder-text-default", m), ("--input-text-default", t),
            ("--text-link", pr), ("--text-brand", pr), ("--text-danger", err), ("--text-feedback-critical", err),
            ("--interactive-normal", m), ("--interactive-hover", Hex(Mix(M, T, 0.6))), ("--interactive-active", t), ("--interactive-muted", o),
            ("--interactive-text-default", m), ("--interactive-text-hover", Hex(Mix(M, T, 0.6))), ("--interactive-text-active", t),
            ("--interactive-icon-default", m), ("--interactive-icon-hover", t), ("--interactive-icon-active", t),
            ("--icon-default", t), ("--icon-strong", t), ("--icon-muted", m), ("--icon-subtle", sub), ("--channel-icon", m),
            ("--icon-link", pr), ("--icon-brand", pr), ("--icon-feedback-critical", err), ("--input-icon-default", m),
            // couleur principale : boutons, curseurs, onglets
            ("--background-brand", pr), ("--control-brand-foreground", pr), ("--control-brand-foreground-new", pr),
            ("--control-primary-background-default", pr), ("--control-primary-background-hover", hov), ("--control-primary-background-active", prs),
            ("--control-primary-text-default", op), ("--control-primary-text-hover", op), ("--control-primary-text-active", op),
            ("--control-primary-icon-default", op), ("--control-primary-icon-hover", op), ("--control-primary-icon-active", op),
            ("--control-primary-border-default", "transparent"), ("--control-primary-border-hover", "transparent"), ("--control-primary-border-active", "transparent"),
            ("--control-secondary-background-default", hi), ("--control-secondary-background-hover", hh), ("--control-secondary-background-active", Hex(Mix(Hh, T, 0.08))),
            ("--control-secondary-text-default", t), ("--control-secondary-text-hover", t), ("--control-secondary-text-active", t),
            ("--control-secondary-icon-default", t), ("--control-secondary-icon-hover", t), ("--control-secondary-icon-active", t),
            ("--control-secondary-border-default", Rgba(O, 0.3)), ("--control-secondary-border-hover", Rgba(O, 0.45)), ("--control-secondary-border-active", Rgba(O, 0.55)),
            ("--button-filled-brand-background", pr), ("--button-filled-brand-background-hover", hov), ("--button-filled-brand-background-active", prs),
            ("--button-filled-brand-text", op), ("--button-filled-brand-text-hover", op), ("--button-filled-brand-inverted-text", pr),
            ("--button-outline-brand-border", pr), ("--button-outline-brand-text", pr), ("--button-outline-brand-background-hover", Rgba(P, 0.12)),
            ("--button-outline-brand-border-active", pr), ("--button-secondary-background", hi), ("--button-secondary-background-hover", hh),
            ("--redesign-button-tertiary-background", hi), ("--redesign-button-tertiary-text", t),
            ("--redesign-button-tertiary-pressed-background", hh), ("--redesign-button-tertiary-pressed-text", t),
            ("--tabs-indicator-default", pr), ("--tab-item-color", m), ("--spine-default", Rgba(O, 0.4)),
            ("--status-danger", err), ("--button-danger-background", err),
            // bordures, champs
            ("--border-faint", Rgba(O, 0.12)), ("--border-muted", Rgba(O, 0.15)), ("--border-subtle", Rgba(O, 0.22)),
            ("--border-normal", Rgba(O, 0.35)), ("--border-strong", Rgba(O, 0.55)), ("--border-focus", pr), ("--chat-border", Rgba(O, 0.2)),
            ("--input-border-default", Rgba(O, 0.35)), ("--input-border-hover", Rgba(O, 0.55)), ("--input-border-active", pr),
            // barres de defilement
            ("--scrollbar-thin-thumb", Rgba(M, 0.32)), ("--scrollbar-thin-track", "transparent"),
            ("--scrollbar-auto-thumb", Rgba(M, 0.32)), ("--scrollbar-auto-track", "transparent"),
            ("--scrollbar-auto-scrollbar-color-thumb", Rgba(M, 0.32)), ("--scrollbar-auto-scrollbar-color-track", "transparent"),
        ];
        foreach (var (n, v) in vars) Var(sb, n, v);
        sb.Append("}\n");

        // 3) quelques regles directes, la ou Discord n'utilise pas de variable
        sb.Append($$"""
            ::selection { background: {{Hex(p.PrimaryContainer)}}; color: {{Hex(p.OnPrimaryContainer)}}; }
            ::-webkit-scrollbar-thumb { background-color: {{Rgba(M, 0.32)}} !important; border-radius: 8px !important; border: 2px solid transparent !important; background-clip: padding-box !important; }
            ::-webkit-scrollbar-thumb:hover { background-color: {{Rgba(M, 0.5)}} !important; }
            ::-webkit-scrollbar-track { background: transparent !important; }
            [class*="channelTextArea_"] [class*="scrollableContainer_"] { border-radius: 14px !important; }
            [class*="menu_"][role="menu"] { border-radius: 14px !important; border: 1px solid {{Rgba(O, 0.22)}} !important; }
            a[class*="anchor_"] { color: {{pr}}; }

            """);
        return sb.ToString();
    }
}
