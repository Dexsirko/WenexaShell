using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows.Media;
using Microsoft.Win32;
using WenexaShell.Core;

namespace WenexaShell.Services;

/// <summary>Themes "Wenexa" pour VS Code, les IDE JetBrains et le mode clair / sombre des applis (Explorateur).</summary>
public static partial class ThemeSync
{
    private static string H(Color c) => "#" + Hex(c);
    private static string Ha(Color c, byte a) => "#" + Hex(c) + a.ToString("x2");

    // ------------------------------------------------------------------ Explorateur (mode des applis)

    private static string AppsModeBackup => Path.Combine(Paths.DataDir, "backup", "appsmode.json");

    /// <summary>Explorateur, Bloc-notes, Parametres... en sombre ou en clair comme le shell (valeur d'origine sauvegardee).</summary>
    private static void ApplyAppsMode(bool dark)
    {
        using var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        if (!File.Exists(AppsModeBackup))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(AppsModeBackup)!);
            File.WriteAllText(AppsModeBackup, JsonSerializer.Serialize(new { AppsUseLightTheme = k.GetValue("AppsUseLightTheme") as int? }));
        }
        int want = dark ? 0 : 1;
        if (k.GetValue("AppsUseLightTheme") is int cur && cur == want) return;
        k.SetValue("AppsUseLightTheme", want, RegistryValueKind.DWord);
        Broadcast();
    }

    // ------------------------------------------------------------------ VS Code

    public static IEnumerable<string> VsCodeUserDirs()
    {
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        foreach (var name in new[] { "Code", "Code - Insiders", "VSCodium", "Cursor" })
        {
            var d = Path.Combine(roaming, name, "User");
            if (Directory.Exists(d)) yield return d;
        }
    }

    private static string? VsCodeCli()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return new[]
        {
            Path.Combine(local, @"Programs\Microsoft VS Code\bin\code.cmd"),
            Path.Combine(pf, @"Microsoft VS Code\bin\code.cmd"),
        }.FirstOrDefault(File.Exists);
    }

    private const string VsExtId = "wenexa.wenexa-theme";

    /// <summary>Extension de theme "Wenexa" : installee une fois, puis son fichier de couleurs est reecrit a chaque changement.</summary>
    private static void ApplyVsCode(Palette p, bool dark)
    {
        if (!VsCodeUserDirs().Any()) return;
        string theme = VsCodeTheme(p, dark);
        var extRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".vscode", "extensions");
        var installed = Directory.Exists(extRoot) ? Directory.GetDirectories(extRoot, VsExtId + "-*").FirstOrDefault() : null;
        if (installed == null)
        {
            // premiere fois : un vrai paquet .vsix installe par la ligne de commande de VS Code
            var cli = VsCodeCli();
            if (cli == null) return;
            var vsix = Path.Combine(Paths.DataDir, "wenexa-theme.vsix");
            BuildVsix(vsix, theme, dark);
            RunHidden("cmd.exe", $"/c \"\"{cli}\" --install-extension \"{vsix}\" --force\"");
            installed = Directory.Exists(extRoot) ? Directory.GetDirectories(extRoot, VsExtId + "-*").FirstOrDefault() : null;
        }
        if (installed != null)
        {
            var file = Path.Combine(installed, "themes", "wenexa-color-theme.json");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            if (!File.Exists(file) || File.ReadAllText(file) != theme) File.WriteAllText(file, theme);
            // sombre / clair : VS Code lit uiTheme dans package.json
            var pkg = Path.Combine(installed, "package.json");
            if (File.Exists(pkg))
            {
                var txt = File.ReadAllText(pkg);
                var fixedTxt = Regex.Replace(txt, "\"uiTheme\"\\s*:\\s*\"[^\"]*\"", $"\"uiTheme\": \"{(dark ? "vs-dark" : "vs")}\"");
                if (fixedTxt != txt) File.WriteAllText(pkg, fixedTxt);
            }
        }
        foreach (var dir in VsCodeUserDirs()) SelectVsCodeTheme(Path.Combine(dir, "settings.json"));
    }

    /// <summary>Choisit le theme dans settings.json sans toucher au reste (commentaires compris).</summary>
    private static void SelectVsCodeTheme(string settings)
    {
        string text = File.Exists(settings) ? File.ReadAllText(settings) : "{\n}";
        string updated;
        var re = new Regex("\"workbench\\.colorTheme\"\\s*:\\s*\"[^\"]*\"");
        if (re.IsMatch(text)) updated = re.Replace(text, "\"workbench.colorTheme\": \"Wenexa\"", 1);
        else
        {
            int i = text.IndexOf('{');
            if (i < 0) return;
            bool empty = text[(i + 1)..].Trim().TrimEnd('}').Trim().Length == 0;
            updated = text[..(i + 1)] + "\n    \"workbench.colorTheme\": \"Wenexa\"" + (empty ? "" : ",") + text[(i + 1)..];
        }
        if (updated == text) return;
        var bak = Path.Combine(Paths.DataDir, "backup", "vscode-settings-" + Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(settings))!) + ".json");
        if (File.Exists(settings) && !File.Exists(bak)) { Directory.CreateDirectory(Path.GetDirectoryName(bak)!); File.Copy(settings, bak); }
        File.WriteAllText(settings, updated);
    }

    private static void BuildVsix(string path, string theme, bool dark)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path)) File.Delete(path);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        void Add(string name, string content)
        {
            using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
            w.Write(content);
        }
        Add("[Content_Types].xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension=".json" ContentType="application/json" />
              <Default Extension=".vsixmanifest" ContentType="text/xml" />
              <Default Extension=".md" ContentType="text/markdown" />
            </Types>
            """);
        Add("extension.vsixmanifest", """
            <?xml version="1.0" encoding="utf-8"?>
            <PackageManifest Version="2.0.0" xmlns="http://schemas.microsoft.com/developer/vsx-schema/2011">
              <Metadata>
                <Identity Language="en-US" Id="wenexa-theme" Version="1.0.0" Publisher="wenexa" />
                <DisplayName>Wenexa</DisplayName>
                <Description xml:space="preserve">Couleurs de WenexaShell, mises a jour avec ton fond d'ecran.</Description>
                <Categories>Themes</Categories>
                <Properties>
                  <Property Id="Microsoft.VisualStudio.Code.Engine" Value="^1.60.0" />
                  <Property Id="Microsoft.VisualStudio.Code.ExtensionKind" Value="ui" />
                </Properties>
              </Metadata>
              <Installation><InstallationTarget Id="Microsoft.VisualStudio.Code" /></Installation>
              <Dependencies />
              <Assets><Asset Type="Microsoft.VisualStudio.Code.Manifest" Path="extension/package.json" Addressable="true" /></Assets>
            </PackageManifest>
            """);
        Add("extension/package.json", $$"""
            {
              "name": "wenexa-theme",
              "displayName": "Wenexa",
              "description": "Couleurs de WenexaShell",
              "version": "1.0.0",
              "publisher": "wenexa",
              "engines": { "vscode": "^1.60.0" },
              "categories": ["Themes"],
              "contributes": {
                "themes": [ { "label": "Wenexa", "uiTheme": "{{(dark ? "vs-dark" : "vs")}}", "path": "./themes/wenexa-color-theme.json" } ]
              }
            }
            """);
        Add("extension/themes/wenexa-color-theme.json", theme);
        Add("extension/README.md", "Theme genere par WenexaShell.");
    }

    private static string VsCodeTheme(Palette p, bool dark)
    {
        var colors = new JsonObject
        {
            ["focusBorder"] = Ha(p.Primary, 0x99),
            ["foreground"] = H(p.OnSurface),
            ["descriptionForeground"] = H(p.OnSurfaceVariant),
            ["selection.background"] = Ha(p.Primary, 0x55),
            ["textLink.foreground"] = H(p.Primary),
            ["button.background"] = H(p.Primary), ["button.foreground"] = H(p.OnPrimary), ["button.hoverBackground"] = H(Shade(p.Primary, dark ? 0.78 : 0.45)),
            ["button.secondaryBackground"] = H(p.SurfaceHigh), ["button.secondaryForeground"] = H(p.OnSurface),
            ["badge.background"] = H(p.Primary), ["badge.foreground"] = H(p.OnPrimary),
            ["activityBar.background"] = H(p.Surface), ["activityBar.foreground"] = H(p.Primary), ["activityBar.inactiveForeground"] = H(p.Outline),
            ["activityBar.activeBorder"] = H(p.Primary), ["activityBarBadge.background"] = H(p.Primary), ["activityBarBadge.foreground"] = H(p.OnPrimary),
            ["sideBar.background"] = H(p.Surface), ["sideBar.foreground"] = H(p.OnSurfaceVariant), ["sideBarTitle.foreground"] = H(p.OnSurface),
            ["sideBarSectionHeader.background"] = H(p.Surface), ["sideBar.border"] = H(p.Surface),
            ["editor.background"] = H(p.SurfaceContainer), ["editor.foreground"] = H(p.OnSurface),
            ["editorLineNumber.foreground"] = H(p.Outline), ["editorLineNumber.activeForeground"] = H(p.Primary),
            ["editorCursor.foreground"] = H(p.Primary), ["editor.selectionBackground"] = Ha(p.Primary, 0x40),
            ["editor.lineHighlightBackground"] = Ha(p.SurfaceHigh, 0x80), ["editor.findMatchBackground"] = Ha(p.Tertiary, 0x55),
            ["editorIndentGuide.background1"] = H(p.SurfaceHigh), ["editorIndentGuide.activeBackground1"] = H(p.Outline),
            ["editorWidget.background"] = H(p.SurfaceHigh), ["editorSuggestWidget.background"] = H(p.SurfaceHigh),
            ["editorSuggestWidget.selectedBackground"] = H(p.PrimaryContainer), ["editorHoverWidget.background"] = H(p.SurfaceHigh),
            ["editorGroupHeader.tabsBackground"] = H(p.Surface), ["editorGroup.border"] = H(p.Surface),
            ["tab.activeBackground"] = H(p.SurfaceContainer), ["tab.inactiveBackground"] = H(p.Surface), ["tab.activeForeground"] = H(p.OnSurface),
            ["tab.inactiveForeground"] = H(p.Outline), ["tab.activeBorderTop"] = H(p.Primary), ["tab.border"] = H(p.Surface),
            ["titleBar.activeBackground"] = H(p.Surface), ["titleBar.activeForeground"] = H(p.OnSurface), ["titleBar.inactiveBackground"] = H(p.Surface),
            ["statusBar.background"] = H(p.Surface), ["statusBar.foreground"] = H(p.OnSurfaceVariant), ["statusBar.border"] = H(p.Surface),
            ["statusBarItem.remoteBackground"] = H(p.Primary), ["statusBarItem.remoteForeground"] = H(p.OnPrimary),
            ["panel.background"] = H(p.Surface), ["panel.border"] = H(p.SurfaceHigh), ["panelTitle.activeBorder"] = H(p.Primary),
            ["terminal.background"] = H(p.Surface), ["terminal.foreground"] = H(p.OnSurface), ["terminalCursor.foreground"] = H(p.Primary),
            ["input.background"] = H(p.SurfaceHigh), ["input.foreground"] = H(p.OnSurface), ["input.border"] = H(p.SurfaceHigh),
            ["dropdown.background"] = H(p.SurfaceHigh), ["quickInput.background"] = H(p.SurfaceHigh),
            ["list.activeSelectionBackground"] = H(p.PrimaryContainer), ["list.activeSelectionForeground"] = H(p.OnPrimaryContainer),
            ["list.hoverBackground"] = H(p.SurfaceHigh), ["list.inactiveSelectionBackground"] = H(p.SurfaceHigh), ["list.highlightForeground"] = H(p.Primary),
            ["scrollbarSlider.background"] = Ha(p.Outline, 0x55), ["scrollbarSlider.hoverBackground"] = Ha(p.Outline, 0x88),
            ["menu.background"] = H(p.SurfaceHigh), ["menu.selectionBackground"] = H(p.PrimaryContainer),
            ["notifications.background"] = H(p.SurfaceHigh), ["widget.shadow"] = "#00000055",
            ["gitDecoration.modifiedResourceForeground"] = H(p.Secondary), ["gitDecoration.untrackedResourceForeground"] = H(p.Tertiary),
        };
        JsonObject Tok(string[] scopes, Color c, string? style = null)
        {
            var settings = new JsonObject { ["foreground"] = H(c) };
            if (style != null) settings["fontStyle"] = style;
            return new JsonObject { ["scope"] = new JsonArray(scopes.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray()), ["settings"] = settings };
        }
        var tokens = new JsonArray
        {
            Tok(["comment", "punctuation.definition.comment"], p.Outline, "italic"),
            Tok(["keyword", "storage", "storage.type", "keyword.control"], p.Primary),
            Tok(["string", "string.quoted"], p.Tertiary),
            Tok(["constant.numeric", "constant.language", "constant.character"], Shade(p.Secondary, dark ? 0.78 : 0.4)),
            Tok(["entity.name.function", "support.function", "meta.function-call"], p.Secondary),
            Tok(["entity.name.type", "entity.name.class", "support.type", "support.class"], Shade(p.Tertiary, dark ? 0.8 : 0.4)),
            Tok(["variable", "variable.other"], p.OnSurface),
            Tok(["variable.parameter"], p.OnSurfaceVariant, "italic"),
            Tok(["entity.name.tag"], p.Primary),
            Tok(["entity.other.attribute-name"], p.Secondary),
            Tok(["keyword.operator", "punctuation"], p.OnSurfaceVariant),
            Tok(["invalid"], p.Error),
        };
        var theme = new JsonObject
        {
            ["name"] = "Wenexa",
            ["type"] = dark ? "dark" : "light",
            ["colors"] = colors,
            ["tokenColors"] = tokens,
        };
        return theme.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    // ------------------------------------------------------------------ JetBrains (IntelliJ, PyCharm, Rider...)

    public static IEnumerable<string> JetBrainsConfigDirs()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "JetBrains");
        if (!Directory.Exists(root)) yield break;
        foreach (var d in Directory.GetDirectories(root))
        {
            var name = Path.GetFileName(d);
            if (Regex.IsMatch(name, @"^(IntelliJIdea|IdeaIC|PyCharm|PyCharmCE|WebStorm|Rider|CLion|GoLand|PhpStorm|RubyMine|DataGrip|RustRover|AndroidStudio)\d")) yield return d;
        }
    }

    /// <summary>Jeu de couleurs de l'editeur "Wenexa" (.icls), choisi par defaut.</summary>
    private static void ApplyJetBrains(Palette p, bool dark)
    {
        string X(Color c) => Hex(c);
        string icls = $$"""
            <scheme name="Wenexa" version="142" parent_scheme="{{(dark ? "Darcula" : "Default")}}">
              <metaInfo><property name="created">WenexaShell</property><property name="ide">idea</property></metaInfo>
              <colors>
                <option name="CARET_COLOR" value="{{X(p.Primary)}}" />
                <option name="CARET_ROW_COLOR" value="{{X(p.SurfaceHigh)}}" />
                <option name="GUTTER_BACKGROUND" value="{{X(p.SurfaceContainer)}}" />
                <option name="LINE_NUMBERS_COLOR" value="{{X(p.Outline)}}" />
                <option name="LINE_NUMBER_ON_CARET_ROW_COLOR" value="{{X(p.Primary)}}" />
                <option name="SELECTION_BACKGROUND" value="{{X(p.PrimaryContainer)}}" />
                <option name="SELECTION_FOREGROUND" value="{{X(p.OnPrimaryContainer)}}" />
                <option name="INDENT_GUIDE" value="{{X(p.SurfaceHigh)}}" />
                <option name="SELECTED_INDENT_GUIDE" value="{{X(p.Outline)}}" />
                <option name="CONSOLE_BACKGROUND_KEY" value="{{X(p.Surface)}}" />
                <option name="TEARLINE_COLOR" value="{{X(p.SurfaceHigh)}}" />
              </colors>
              <attributes>
                <option name="TEXT"><value><option name="FOREGROUND" value="{{X(p.OnSurface)}}" /><option name="BACKGROUND" value="{{X(p.SurfaceContainer)}}" /></value></option>
                <option name="DEFAULT_KEYWORD"><value><option name="FOREGROUND" value="{{X(p.Primary)}}" /><option name="FONT_TYPE" value="1" /></value></option>
                <option name="DEFAULT_STRING"><value><option name="FOREGROUND" value="{{X(p.Tertiary)}}" /></value></option>
                <option name="DEFAULT_NUMBER"><value><option name="FOREGROUND" value="{{X(Shade(p.Secondary, dark ? 0.78 : 0.4))}}" /></value></option>
                <option name="DEFAULT_LINE_COMMENT"><value><option name="FOREGROUND" value="{{X(p.Outline)}}" /><option name="FONT_TYPE" value="2" /></value></option>
                <option name="DEFAULT_BLOCK_COMMENT"><value><option name="FOREGROUND" value="{{X(p.Outline)}}" /><option name="FONT_TYPE" value="2" /></value></option>
                <option name="DEFAULT_DOC_COMMENT"><value><option name="FOREGROUND" value="{{X(p.Outline)}}" /><option name="FONT_TYPE" value="2" /></value></option>
                <option name="DEFAULT_FUNCTION_DECLARATION"><value><option name="FOREGROUND" value="{{X(p.Secondary)}}" /></value></option>
                <option name="DEFAULT_FUNCTION_CALL"><value><option name="FOREGROUND" value="{{X(p.Secondary)}}" /></value></option>
                <option name="DEFAULT_CLASS_NAME"><value><option name="FOREGROUND" value="{{X(Shade(p.Tertiary, dark ? 0.8 : 0.4))}}" /></value></option>
                <option name="DEFAULT_INTERFACE_NAME"><value><option name="FOREGROUND" value="{{X(Shade(p.Tertiary, dark ? 0.8 : 0.4))}}" /></value></option>
                <option name="DEFAULT_CONSTANT"><value><option name="FOREGROUND" value="{{X(Shade(p.Secondary, dark ? 0.78 : 0.4))}}" /></value></option>
                <option name="DEFAULT_PARAMETER"><value><option name="FOREGROUND" value="{{X(p.OnSurfaceVariant)}}" /><option name="FONT_TYPE" value="2" /></value></option>
                <option name="DEFAULT_OPERATION_SIGN"><value><option name="FOREGROUND" value="{{X(p.OnSurfaceVariant)}}" /></value></option>
                <option name="DEFAULT_METADATA"><value><option name="FOREGROUND" value="{{X(p.Tertiary)}}" /></value></option>
                <option name="ERRORS_ATTRIBUTES"><value><option name="EFFECT_COLOR" value="{{X(p.Error)}}" /><option name="EFFECT_TYPE" value="2" /></value></option>
              </attributes>
            </scheme>
            """;
        foreach (var dir in JetBrainsConfigDirs())
        {
            var colorsDir = Path.Combine(dir, "colors");
            Directory.CreateDirectory(colorsDir);
            var file = Path.Combine(colorsDir, "Wenexa.icls");
            if (!File.Exists(file) || File.ReadAllText(file) != icls) File.WriteAllText(file, icls);
            var options = Path.Combine(dir, "options");
            Directory.CreateDirectory(options);
            var global = Path.Combine(options, "colors.scheme.xml");
            const string xml = """
                <application>
                  <component name="EditorColorsManagerImpl">
                    <global_color_scheme name="Wenexa" />
                  </component>
                </application>
                """;
            if (!File.Exists(global) || !File.ReadAllText(global).Contains("name=\"Wenexa\""))
            {
                var bak = Path.Combine(Paths.DataDir, "backup", "jetbrains-" + Path.GetFileName(dir) + "-colors.scheme.xml");
                if (File.Exists(global) && !File.Exists(bak)) { Directory.CreateDirectory(Path.GetDirectoryName(bak)!); File.Copy(global, bak); }
                File.WriteAllText(global, xml);
            }
        }
    }
}
