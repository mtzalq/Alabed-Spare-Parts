namespace Alabed.Grid.Presentation;

/// <summary>
/// The complete set of design tokens a grid skin must define. Names are the canonical
/// UI tokens from design tokens v2 (DEF-17): GridHeaderBg/GridHeaderText, GridRowAlt,
/// GridSelectionBg/GridSelectionText, GridFooterBg/GridFooterText, GridBorder. The UI lane
/// defines them; the grid copies them and defines none of its own. Card is the row background (odd rows); colors may be
/// ARGB (#AARRGGBB) where the UI spec uses alpha. Per-skin values come from design tokens v3. AlabedGrid styles bind these as WPF DynamicResources; a skin is one
/// ResourceDictionary defining every token.
/// </summary>
public sealed record GridSkinTokens(
    string GridHeaderBg,
    string GridHeaderText,
    string Card,
    string GridRowAlt,
    string GridSelectionBg,
    string GridSelectionText,
    string GridFooterBg,
    string GridFooterText,
    string GridBorder,
    string FontFamily,
    double FontSize,
    double RowHeight,
    string CellPadding,
    string Density);


/// <summary>Named skin: a key, an Arabic display name, and its full token set.</summary>
public sealed record GridSkin(string Key, string DisplayName, GridSkinTokens Tokens);

/// <summary>
/// Catalog of the skins shipped with the app. ONE key dictionary (tokens v3): warm, denim,
/// glass, navy, plus the fixed print skin. Grid values per skin are from the v3 table.
/// </summary>
public static class SkinCatalog
{
    private const string AppFont = "Cairo";
    private const double GridFontSize = 13;

    /// <summary>Footer rule: zebra background plus a top line in the header color, this thick (DIPs).</summary>
    public const double FooterTopBorderThickness = 2;

    /// <summary>دفاتر: warm cream default.</summary>
    public static readonly GridSkin Warm = new("warm", "دفاتر", new GridSkinTokens(
        GridHeaderBg: "#5A2D15", GridHeaderText: "#F5ECE2",
        Card: "#8CFFFFFF",                 // rgba(255,255,255,.55)
        GridRowAlt: "#F9F2E6",
        GridSelectionBg: "#F3E3CB", GridSelectionText: "#3D2B17",
        GridFooterBg: "#F9F2E6", GridFooterText: "#3D2B17",
        GridBorder: "#E7D9C4",
        FontFamily: AppFont, FontSize: GridFontSize, RowHeight: 32, CellPadding: "8,10", Density: "افتراضي"));

    /// <summary>جينز: blue denim with cream stitching. Selection and footer values from UI (contrast-checked).</summary>
    public static readonly GridSkin Denim = new("denim", "جينز", new GridSkinTokens(
        GridHeaderBg: "#2F4A75", GridHeaderText: "#F0EAD6",
        Card: "#8CFFFFFF",
        GridRowAlt: "#F3ECD9",
        GridSelectionBg: "#2F4A75", GridSelectionText: "#F8F1DE",
        GridFooterBg: "#F3ECD9", GridFooterText: "#2E3D5C",
        GridBorder: "#C9B586",
        FontFamily: AppFont, FontSize: GridFontSize, RowHeight: 32, CellPadding: "8,10", Density: "افتراضي"));

    public static readonly GridSkin LightGlass = new("glass", "زجاجي فاتح", new GridSkinTokens(
        GridHeaderBg: "#33566E", GridHeaderText: "#FFFFFF",
        Card: "#FFFFFF",
        GridRowAlt: "#B2EEF3F8",           // rgba(238,243,248,.7)
        GridSelectionBg: "#33566E", GridSelectionText: "#FFFFFF",
        GridFooterBg: "#EEF3F8", GridFooterText: "#22303E",
        GridBorder: "#E6FFFFFF",           // rgba(255,255,255,.9)
        FontFamily: AppFont, FontSize: GridFontSize, RowHeight: 32, CellPadding: "8,10", Density: "افتراضي"));

    /// <summary>كحلي كلاسيك: dense (28px, 5,10 padding).</summary>
    public static readonly GridSkin Navy = new("navy", "كحلي كلاسيك", new GridSkinTokens(
        GridHeaderBg: "#2A4A7F", GridHeaderText: "#FFFFFF",
        Card: "#FFFFFF",
        GridRowAlt: "#F4F7FB",
        GridSelectionBg: "#1F3864", GridSelectionText: "#FFFFFF",
        GridFooterBg: "#F4F7FB", GridFooterText: "#1C2733",
        GridBorder: "#C9D2DE",
        FontFamily: AppFont, FontSize: GridFontSize, RowHeight: 28, CellPadding: "5,10", Density: "مضغوط"));

    /// <summary>Fixed print look: always white, whatever the screen skin (DEF-21).</summary>
    public static readonly GridSkin Print = new("print", "الطباعة", new GridSkinTokens(
        GridHeaderBg: "#3A3A3A", GridHeaderText: "#FFFFFF",
        Card: "#FFFFFF", GridRowAlt: "#F2F2F2",
        GridSelectionBg: "#FFFFFF", GridSelectionText: "#000000",
        GridFooterBg: "#E6E6E6", GridFooterText: "#000000",
        GridBorder: "#9A9A9A",
        FontFamily: AppFont, FontSize: 11, RowHeight: 24, CellPadding: "3,6", Density: "طباعة"));

    /// <summary>Invoice-entry grid padding is the same in every skin (tokens v3): 3,10 with 24px rows.</summary>
    public const string InvoiceGridPadding = "3,10";
    public const double InvoiceGridRowHeight = 24;

    public static readonly IReadOnlyList<GridSkin> All = new[] { Warm, Denim, LightGlass, Navy, Print };

    /// <summary>Every screen skin (print excluded) offered in settings.</summary>
    public static IEnumerable<GridSkin> ScreenSkins => All.Where(s => s.Key != "print");

    public static GridSkin Get(string? key) => All.FirstOrDefault(s => s.Key == key) ?? Warm;
}
