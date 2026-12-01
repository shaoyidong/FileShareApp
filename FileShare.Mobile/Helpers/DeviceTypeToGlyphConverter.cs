using System.Globalization;
using Fonts;
using DeviceType = FileShare.Core.Models.DeviceType;

namespace FileShare.Mobile.Helpers;

/// <summary>设备类型 → Fluent 图标字形。</summary>
public class DeviceTypeToGlyphConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        DeviceType.Mobile => FluentUI.phone_24_regular,
        DeviceType.Tablet => FluentUI.tablet_24_regular,
        DeviceType.Desktop => FluentUI.desktop_24_regular,
        _ => FluentUI.laptop_multiple_24_regular
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
