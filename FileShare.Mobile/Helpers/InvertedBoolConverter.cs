using System.Globalization;

namespace FileShare.Mobile.Helpers;

/// <summary>布尔取反转换器（用于空状态显示）。</summary>
public class InvertedBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is not true;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is not true;
}
