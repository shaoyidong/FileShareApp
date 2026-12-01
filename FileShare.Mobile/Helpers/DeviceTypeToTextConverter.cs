using System.Globalization;
using FileShare.Mobile.Localization;
using DeviceType = FileShare.Core.Models.DeviceType;

namespace FileShare.Mobile.Helpers;

/// <summary>设备类型 → 中文文案。</summary>
public class DeviceTypeToTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        DeviceType.Mobile => L.Get("手机"),
        DeviceType.Tablet => L.Get("平板"),
        DeviceType.Desktop => L.Get("电脑"),
        _ => L.Get("设备")
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
