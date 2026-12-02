using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;

namespace WritingToolkit;

[JsonConverter(typeof(JsonStringEnumConverter<AppearanceTheme>))]
public enum AppearanceTheme { FluentTeal, DarkGrey, EditorialSand }

internal sealed record ThemePalette(
    AppearanceTheme Id, string Name, string Description, bool IsDark,
    Brush Background, Brush Surface, Brush Field, Brush Result, Brush Text, Brush Muted,
    Brush Border, Brush Accent, Brush AccentText, FontFamily HeadingFont);

internal static class Appearance
{
    internal static IReadOnlyList<ThemePalette> Palettes { get; } =
    [
        Create(AppearanceTheme.FluentTeal, "Fluent Teal", "White and teal", false,
            "#F4F7F7", "#FFFFFF", "#F5F7F7", "#F0FBF9", "#18272A", "#455A5D", "#C8D9D7", "#006E64", "#FFFFFF"),
        Create(AppearanceTheme.DarkGrey, "Dark Grey", "Charcoal and grey", true,
            "#191B1E", "#202226", "#282B30", "#24272C", "#F1F2F4", "#BBC0C7", "#595F67", "#E2E5E9", "#1C1F23"),
        Create(AppearanceTheme.EditorialSand, "Editorial Sand", "Warm sand and clay", false,
            "#F3EADE", "#FFFAF1", "#F5EDDF", "#F5E4D6", "#30241B", "#665046", "#D2BAA6", "#9D4328", "#FFFAF1", "Georgia")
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
        resources["SpofixAccent"] = highContrast ? SystemColors.HighlightBrush : palette.Accent;
        resources["SpofixAccentText"] = highContrast ? SystemColors.HighlightTextBrush : palette.AccentText;
        resources["SpofixHeadingFont"] = palette.HeadingFont;
        resources["TextControlBorderBrushFocused"] = resources["SpofixAccent"];
        resources["TextControlBackgroundFocused"] = resources["SpofixField"];
    }

    private static ThemePalette Create(AppearanceTheme id, string name, string description, bool isDark,
        string background, string surface, string field, string result, string text, string muted,
        string border, string accent, string accentText, string heading = "Segoe UI")
    {
        return new(id, name, description, isDark, ColorBrush(background), ColorBrush(surface), ColorBrush(field),
            ColorBrush(result), ColorBrush(text), ColorBrush(muted), ColorBrush(border), ColorBrush(accent),
            ColorBrush(accentText), new FontFamily(heading));
    }

    private static Brush ColorBrush(string value)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        brush.Freeze();
        return brush;
    }
}
