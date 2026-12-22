using System.Windows.Media;

namespace MuroPlayer.Settings;

/// <summary>Безопасный разбор цветов из строк (настройки, файлы проектов).</summary>
public static class ColorUtil
{
    public static Color? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            return (Color)ColorConverter.ConvertFromString(text.Trim());
        }
        catch
        {
            return null;
        }
    }

    public static Color ParseOr(string? text, Color fallback) => TryParse(text) ?? fallback;

    public static Color ParseOr(string? text, string fallbackHex) =>
        TryParse(text) ?? TryParse(fallbackHex) ?? Colors.Gray;

    public static SolidColorBrush FrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public static SolidColorBrush ParseBrushOr(string? text, Color fallback) =>
        FrozenBrush(ParseOr(text, fallback));

    public static SolidColorBrush ParseBrushOr(string? text, string fallbackHex) =>
        FrozenBrush(ParseOr(text, fallbackHex));
}
