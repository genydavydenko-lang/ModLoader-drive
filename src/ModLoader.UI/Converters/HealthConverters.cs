using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using ModLoader.Core.Models;

namespace ModLoader.UI.Converters;

/// <summary>Maps a source health state to a status color.</summary>
public sealed class HealthToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush Ok = Create(0x3F, 0xB9, 0x50);
    private static readonly SolidColorBrush Degraded = Create(0xD2, 0x99, 0x22);
    private static readonly SolidColorBrush Blocked = Create(0xF0, 0x88, 0x3E);
    private static readonly SolidColorBrush Error = Create(0xF8, 0x51, 0x49);
    private static readonly SolidColorBrush Unknown = Create(0x6E, 0x76, 0x81);

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is SourceHealth health
            ? health switch
            {
                SourceHealth.Ok => Ok,
                SourceHealth.Degraded => Degraded,
                SourceHealth.Blocked => Blocked,
                SourceHealth.Error => Error,
                _ => Unknown
            }
            : Unknown;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;

    private static SolidColorBrush Create(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}

/// <summary>Human-readable text for a source health state.</summary>
public static class SourceHealthText
{
    public static string Describe(SourceHealth health) => health switch
    {
        SourceHealth.Ok => "Доступен",
        SourceHealth.Degraded => "Нет материалов",
        SourceHealth.Blocked => "Заблокирован",
        SourceHealth.Error => "Ошибка",
        _ => "Не проверялся"
    };
}
