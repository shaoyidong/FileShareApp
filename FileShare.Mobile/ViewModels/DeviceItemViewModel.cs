using FileShare.Mobile.Localization;
using FileShare.Presentation.ViewModels;
using DeviceInfo = FileShare.Core.Models.DeviceInfo;

namespace FileShare.Mobile.ViewModels;

/// <summary>移动端设备列表项：复用共享展示逻辑，仅保留移动端“电脑/设备”文案口径。</summary>
public sealed class DeviceItemViewModel : DeviceItemViewModelBase
{
    public DeviceItemViewModel(DeviceInfo device, bool isFavorite = false, bool isLocalSend = false)
        : base(device, isFavorite, isLocalSend)
    {
    }

    public override string DeviceTypeText => Device.DeviceType switch
    {
        FileShare.Core.Models.DeviceType.Mobile => L.Get("手机"),
        FileShare.Core.Models.DeviceType.Tablet => L.Get("平板"),
        FileShare.Core.Models.DeviceType.Desktop => L.Get("电脑"),
        _ => L.Get("设备")
    };
}