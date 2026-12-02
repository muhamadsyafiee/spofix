using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;

namespace WritingToolkit;

[JsonConverter(typeof(JsonStringEnumConverter<AppearanceTheme>))]
public enum AppearanceTheme { FluentTeal, DarkGrey, EditorialSand }

internal sealed record ThemePalette(
    AppearanceTheme Id, string Name, string Description, bool IsDark,
    Brush Background, Brush Surface, Brush Field, Brush Result, Brush Selection, Brush Text, Brush Muted,
    Brush Border, Brush ControlBorder, Brush Accent, Brush AccentText, FontFamily HeadingFont);

internal static class Appearance
{
    internal static IReadOnlyList<ThemePalette> Palettes { get; } =
    [
        Create(AppearanceTheme.FluentTeal, "Fluent Teal", "White and teal", false,
            "#F4F7F7", "#FFFFFF", "#F5F7F7", "#F0FBF9", "#C7E3DF", "#18272A", "#455A5D", "#C8D9D7", "#748B89", "#006E64", "#FFFFFF"),
        Create(AppearanceTheme.DarkGrey, "Dark Grey", "Charcoal and grey", true,
            "#191B1E", "#202226", "#282B30", "#24272C", "#41474F", "#F1F2F4", "#BBC0C7", "#595F67", "#717984", "#E2E5E9", "#1C1F23"),
        Create(AppearanceTheme.EditorialSand, "Editorial Sand", "Warm sand and clay", false,
            "#F3EADE", "#FFFAF1", "#F5EDDF", "#F5E4D6", "#EED2BF", "#30241B", "#665046", "#D2BAA6", "#927060", "#9D4328", "#FFFAF1", "Georgia")
    ];

    internal static ThemePalette GetPalette(AppearanceTheme theme) =>
        Palettes.FirstOrDefault(palette => palette.Id == theme) ?? Palettes[0];

    internal static void Apply(Application application, AppearanceTheme theme)
    {
        ThemePalette palette = GetPalette(theme);
        bool highContrast = SystemParameters.HighContrast;
        // Use WPF's Fluent control templates so keyboard, focus and popup behavior stay native.
#pragma warning disable WPF0001
        ThemeMode mode = highContrast ? ThemeMode.None : palette.IsDark ? ThemeMode.Dark : ThemeMode.Light;
        if (application.ThemeMode != mode)
            application.ThemeMode = mode;
#pragma warning restore WPF0001

        ResourceDictionary resources = application.Resources;
        resources["SpofixBackground"] = highContrast ? SystemColors.WindowBrush : palette.Background;
        resources["SpofixSurface"] = highContrast ? SystemColors.WindowBrush : palette.Surface;
        resources["SpofixField"] = highContrast ? SystemColors.WindowBrush : palette.Field;
        resources["SpofixResult"] = highContrast ? SystemColors.WindowBrush : palette.Result;
        resources["SpofixText"] = highContrast ? SystemColors.WindowTextBrush : palette.Text;
        resources["SpofixMuted"] = highContrast ? SystemColors.WindowTextBrush : palette.Muted;
        resources["SpofixBorder"] = highContrast ? SystemColors.WindowTextBrush : palette.Border;
        resources["SpofixControlBorder"] = highContrast ? SystemColors.WindowTextBrush : palette.ControlBorder;
        resources["SpofixAccent"] = highContrast ? SystemColors.HighlightBrush : palette.Accent;
        resources["SpofixAccentText"] = highContrast ? SystemColors.HighlightTextBrush : palette.AccentText;
        resources["SpofixHeadingFont"] = palette.HeadingFont;
        resources["TextControlBorderBrushFocused"] = resources["SpofixAccent"];
        resources["TextControlBackgroundFocused"] = resources["SpofixField"];

        Brush selection = highContrast ? SystemColors.HighlightBrush : palette.Selection;
        Brush selectionText = highContrast ? SystemColors.HighlightTextBrush : palette.Text;
        resources["ListBoxItemSelectedBackgroundThemeBrush"] = selection;
        resources["ListBoxItemSelectedBackgroundPointerOverThemeBrush"] = selection;
        resources["ListBoxItemSelectedForegroundThemeBrush"] = selectionText;
        resources["ComboBoxItemBackgroundSelected"] = selection;
        resources["ComboBoxItemForegroundSelected"] = selectionText;
        resources["CheckBoxCheckGlyphForeground"] = resources["SpofixAccentText"];
        resources["CheckBoxCheckGlyphForegroundPressed"] = resources["SpofixAccentText"];
        foreach (string state in new[] { "Checked", "CheckedPointerOver", "CheckedPressed" })
        {
            resources["CheckBoxCheckBackgroundFill" + state] = resources["SpofixAccent"];
            resources["CheckBoxCheckBackgroundStroke" + state] = resources["SpofixAccent"];
        }
    }

    private static ThemePalette Create(AppearanceTheme id, string name, string description, bool isDark,
        string background, string surface, string field, string result, string selection, string text, string muted,
        string border, string controlBorder, string accent, string accentText, string heading = "Segoe UI")
    {
        return new(id, name, description, isDark, ColorBrush(background), ColorBrush(surface), ColorBrush(field),
            ColorBrush(result), ColorBrush(selection), ColorBrush(text), ColorBrush(muted), ColorBrush(border), ColorBrush(controlBorder), ColorBrush(accent),
            ColorBrush(accentText), new FontFamily(heading));
    }

    private static Brush ColorBrush(string value)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        brush.Freeze();
        return brush;
    }
}
