using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace SearchWin.Design;

/// <summary>
/// Light, dark, or following the Windows system appearance.
/// </summary>
public enum AppearanceMode
{
    Light,
    Dark,
    System
}

/// <summary>
/// A color token defined as a light and dark pair.
/// </summary>
public readonly record struct ColorPair(Color Light, Color Dark)
{
    public Color Resolve(bool isDark) => isDark ? Dark : Light;
}

/// <summary>
/// Every color in SearchWin lives here as a light/dark pair (SPEC §4).
/// No other file defines colors or inspects the active theme.
/// </summary>
public static class Palette
{
    public static readonly ColorPair Ground = Pair(1.00, 0.11);
    public static readonly ColorPair Ink = Pair(0.09, 0.93);
    public static readonly ColorPair Muted = Pair(0.55, 0.58);
    public static readonly ColorPair Faint = Pair(0.83, 0.32);
    public static readonly ColorPair Hairline = Pair(0.91, 0.20);
    public static readonly ColorPair Wash = Pair(0.937, 0.175);
    public static readonly ColorPair Hover = Pair(0.965, 0.15);
    public static readonly ColorPair Frame = Pair(0.955, 0.075);

    public static readonly ColorPair Safe = Tint(
        (0.08, 0.50, 0.24),
        (0.29, 0.87, 0.50));

    public static readonly ColorPair Unsafe = Tint(
        (0.71, 0.33, 0.04),
        (0.98, 0.75, 0.14));

    public static readonly ColorPair Refused = Tint(
        (0.85, 0.20, 0.20, 0.55),
        (0.95, 0.35, 0.35, 0.55));

    public static readonly ColorPair Placeholder = Tint(
        (0.09, 0.09, 0.09, 0.35),
        (0.93, 0.93, 0.93, 0.35));

    public static readonly ColorPair Scrim = Tint(
        (1.00, 1.00, 1.00, 0.74),
        (0.11, 0.11, 0.11, 0.74));

    public static readonly ColorPair Transparent = new(
        Color.FromArgb(0, 0, 0, 0),
        Color.FromArgb(0, 0, 0, 0));

    public static readonly ColorPair SelectionHighlight = Tint(
        (0.09, 0.09, 0.09, 0.12),
        (0.93, 0.93, 0.93, 0.18));

    // Find-on-page highlights, injected into pages as CSS (page_find.js).
    public static readonly ColorPair FindMatch = Tint(
        (1.00, 0.84, 0.00, 0.45),
        (1.00, 0.84, 0.00, 0.35));

    public static readonly ColorPair FindCurrent = Tint(
        (1.00, 0.55, 0.00, 0.85),
        (1.00, 0.60, 0.10, 0.85));

    public static readonly ColorPair FindCurrentText = Tint(
        (0.0, 0.0, 0.0),
        (0.0, 0.0, 0.0));

    // Reading mode (Assets/Scripts/reader.css). The dark ground is the window's own; the text a shade
    // softer than Ink, there being a lot of it.
    public static readonly ColorPair ReaderGround = Pair(1.00, 0.11);
    public static readonly ColorPair ReaderInk = Pair(0.09, 0.88);
    public static readonly ColorPair ReaderQuiet = Pair(0.64, 0.54);
    public static readonly ColorPair ReaderAside = Pair(0.33, 0.66);
    public static readonly ColorPair ReaderRule = Pair(0.91, 0.20);
    public static readonly ColorPair ReaderCode = Pair(0.96, 0.165);

    // Hide Elements picker outline (Assets/Scripts/curtain_picker.js).
    public static readonly ColorPair PickerOutline = Tint(
        (0.09, 0.09, 0.09, 0.90),
        (0.93, 0.93, 0.93, 0.90));

    public static readonly ColorPair PickerFill = Tint(
        (0.09, 0.09, 0.09, 0.07),
        (0.93, 0.93, 0.93, 0.10));

    // Spaces (SPEC §4): the colour a space's icon wears and the faint wash it lays over the chrome.
    // Index 0 is "none", the grey every space had before icons.
    private static readonly (double R, double G, double B)[] SpaceRgb =
    [
        (0.45, 0.47, 0.52),
        (0.26, 0.52, 0.96),
        (0.20, 0.66, 0.45),
        (0.96, 0.62, 0.20),
        (0.90, 0.33, 0.40),
        (0.62, 0.40, 0.90)
    ];

    public const int SpaceColourCount = 6;

    private const double SpaceWashLight = 0.10;
    private const double SpaceWashDark = 0.16;

    public static int ClampSpaceColour(int colour) => Math.Clamp(colour, 0, SpaceRgb.Length - 1);

    /// <summary>The full colour of a space's icon.</summary>
    public static ColorPair SpaceTint(int colour)
    {
        var c = SpaceRgb[ClampSpaceColour(colour)];
        return Tint((c.R, c.G, c.B), (c.R, c.G, c.B));
    }

    /// <summary>The faint wash a space lays over the column and frame. "None" washes nothing.</summary>
    public static ColorPair SpaceWash(int colour)
    {
        var index = ClampSpaceColour(colour);
        if (index == 0) return Transparent;
        var c = SpaceRgb[index];
        return Tint((c.R, c.G, c.B, SpaceWashLight), (c.R, c.G, c.B, SpaceWashDark));
    }

    /// <summary>The outline of the focused pane of a split.</summary>
    public static readonly ColorPair PaneFocus = Tint(
        (0.09, 0.09, 0.09, 0.55),
        (0.93, 0.93, 0.93, 0.55));

    private static ColorPair Pair(double lightWhite, double darkWhite) =>
        new(FromWhite(lightWhite), FromWhite(darkWhite));

    private static ColorPair Tint((double r, double g, double b) light, (double r, double g, double b) dark) =>
        new(FromRgb(light.r, light.g, light.b, 1.0), FromRgb(dark.r, dark.g, dark.b, 1.0));

    private static ColorPair Tint((double r, double g, double b, double a) light, (double r, double g, double b, double a) dark) =>
        new(FromRgb(light.r, light.g, light.b, light.a), FromRgb(dark.r, dark.g, dark.b, dark.a));

    private static Color FromWhite(double white) => FromRgb(white, white, white, 1.0);

    private static Color FromRgb(double r, double g, double b, double a) =>
        Color.FromArgb(
            ToByte(a),
            ToByte(r),
            ToByte(g),
            ToByte(b));

    private static byte ToByte(double unit) =>
        (byte)Math.Clamp((int)Math.Round(unit * 255.0), 0, 255);

    /// <summary>
    /// CSS colors for the page find highlights in the given appearance.
    /// </summary>
    public static (string Match, string Current, string CurrentText) FindCss(AppearanceMode mode)
    {
        var dark = ResolveIsDark(mode);
        return (ToCss(FindMatch.Resolve(dark)), ToCss(FindCurrent.Resolve(dark)), ToCss(FindCurrentText.Resolve(dark)));
    }

    private static string ToCss(Color c) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"rgba({c.R}, {c.G}, {c.B}, {c.A / 255.0:0.##})");

    public static string ToCss(ColorPair pair, bool dark) => ToCss(pair.Resolve(dark));

    private static string Vars(bool dark, params (string Name, ColorPair Pair)[] items) =>
        string.Concat(items.Select(i => $"--{i.Name}:{ToCss(i.Pair, dark)};"));

    /// <summary>
    /// The custom properties reading mode's stylesheet uses. Light by default, dark when the page's
    /// color scheme is dark (the profile's PreferredColorScheme follows Appearance) or when the
    /// reader's corner toggle puts data-searchwin-look on the root element.
    /// </summary>
    public static string ReaderCssVariables()
    {
        string Block(bool dark) =>
            $"color-scheme:{(dark ? "dark" : "light")};" +
            Vars(dark,
                ("r-ground", ReaderGround), ("r-ink", ReaderInk), ("r-quiet", ReaderQuiet),
                ("r-aside", ReaderAside), ("r-rule", ReaderRule), ("r-code", ReaderCode)) +
            (dark ? "--r-picture:brightness(.92);" : "--r-picture:none;");

        return $":root{{{Block(false)}}}" +
               $"@media (prefers-color-scheme:dark){{:root:not([data-searchwin-look=light]){{{Block(true)}}}}}" +
               $":root[data-searchwin-look=dark]{{{Block(true)}}}" +
               $":root[data-searchwin-look=light]{{{Block(false)}}}";
    }

    /// <summary>
    /// The custom properties the app's own pages (search://settings) use, following prefers-color-scheme.
    /// </summary>
    public static string PageCssVariables()
    {
        string Block(bool dark) =>
            $"color-scheme:{(dark ? "dark" : "light")};" +
            Vars(dark,
                ("ground", Ground), ("ink", Ink), ("muted", Muted), ("faint", Faint),
                ("hairline", Hairline), ("wash", Wash), ("hover", Hover), ("frame", Frame),
                ("safe", Safe), ("unsafe", Unsafe));

        return $":root{{{Block(false)}}}@media (prefers-color-scheme:dark){{:root{{{Block(true)}}}}}";
    }

    /// <summary>
    /// Colors for the Hide Elements picker as a JSON object with a light and a dark set; the script
    /// picks one by the page's prefers-color-scheme when picking starts.
    /// </summary>
    public static string PickerColorsJson()
    {
        string Set(bool dark) =>
            $"{{\"outline\":\"{ToCss(PickerOutline, dark)}\",\"fill\":\"{ToCss(PickerFill, dark)}\"," +
            $"\"tagText\":\"{ToCss(Ground, dark)}\",\"tagBack\":\"{ToCss(Ink, dark)}\"}}";
        return $"{{\"light\":{Set(false)},\"dark\":{Set(true)}}}";
    }

    /// <summary>
    /// The two lightness levels Darken this site works between (dark ground, dark ink, as 0 to 1), taken from
    /// the palette so the page matches the window.
    /// </summary>
    public static string DuskLevelsJson() =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{{\"ground\":{Ground.Dark.R / 255.0:0.###},\"ink\":{Ink.Dark.R / 255.0:0.###}}}");

    public static bool IsSystemDark()
    {
        try
        {
            var ui = new UISettings();
            var bg = ui.GetColorValue(UIColorType.Background);
            // Dark background has low luminance
            return (0.299 * bg.R + 0.587 * bg.G + 0.114 * bg.B) < 128.0;
        }
        catch
        {
            return false;
        }
    }

    public static bool ResolveIsDark(AppearanceMode mode) => mode switch
    {
        AppearanceMode.Dark => true,
        AppearanceMode.Light => false,
        _ => IsSystemDark()
    };

    public static ElementTheme ResolveElementTheme(AppearanceMode mode) => mode switch
    {
        AppearanceMode.Dark => ElementTheme.Dark,
        AppearanceMode.Light => ElementTheme.Light,
        _ => ElementTheme.Default
    };

    /// <summary>
    /// Updates brush resources in the given dictionary so XAML bindings stay theme-reactive
    /// without checking the theme or hard-coding colors outside Design/.
    /// </summary>
    public static void ApplyResources(ResourceDictionary resources, AppearanceMode mode)
    {
        var dark = ResolveIsDark(mode);
        SetBrush(resources, "PaletteGroundBrush", Ground.Resolve(dark));
        SetBrush(resources, "PaletteInkBrush", Ink.Resolve(dark));
        SetBrush(resources, "PaletteMutedBrush", Muted.Resolve(dark));
        SetBrush(resources, "PaletteFaintBrush", Faint.Resolve(dark));
        SetBrush(resources, "PaletteHairlineBrush", Hairline.Resolve(dark));
        SetBrush(resources, "PaletteWashBrush", Wash.Resolve(dark));
        SetBrush(resources, "PaletteHoverBrush", Hover.Resolve(dark));
        SetBrush(resources, "PaletteFrameBrush", Frame.Resolve(dark));
        SetBrush(resources, "PaletteSafeBrush", Safe.Resolve(dark));
        SetBrush(resources, "PaletteUnsafeBrush", Unsafe.Resolve(dark));
        SetBrush(resources, "PaletteRefusedBrush", Refused.Resolve(dark));
        SetBrush(resources, "PalettePlaceholderBrush", Placeholder.Resolve(dark));
        SetBrush(resources, "PaletteScrimBrush", Scrim.Resolve(dark));
        SetBrush(resources, "PaletteSelectionBrush", SelectionHighlight.Resolve(dark));
        SetBrush(resources, "PaletteTransparentBrush", Transparent.Resolve(dark));
        SetBrush(resources, "PalettePaneFocusBrush", PaneFocus.Resolve(dark));
        if (!resources.ContainsKey("PaletteSpaceWashBrush"))
            SetBrush(resources, "PaletteSpaceWashBrush", Transparent.Resolve(dark));
    }

    /// <summary>Sets the wash of the space on screen (a faint tint over the chrome, never the page).</summary>
    public static void ApplySpace(ResourceDictionary resources, int colour, AppearanceMode mode) =>
        SetBrush(resources, "PaletteSpaceWashBrush", SpaceWash(colour).Resolve(ResolveIsDark(mode)));

    /// <summary>A brush in a space's colour, for its icon.</summary>
    public static SolidColorBrush SpaceBrush(int colour, AppearanceMode mode) =>
        new(SpaceTint(colour).Resolve(ResolveIsDark(mode)));

    private static void SetBrush(ResourceDictionary resources, string key, Color color)
    {
        if (resources.TryGetValue(key, out var existing) && existing is SolidColorBrush brush)
        {
            brush.Color = color;
        }
        else
        {
            resources[key] = new SolidColorBrush(color);
        }
    }
}
