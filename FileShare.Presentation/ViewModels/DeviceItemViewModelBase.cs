using FileShare.Core.Models;
using Shyd.Prism.Localization;
using Shyd.Prism.Mvvm;

namespace FileShare.Presentation.ViewModels;

/// <summary>
/// 设备列表项的共享逻辑：在 Core 模型之外附加收藏 / 离线等纯界面状态。
/// 各端项目保留同名派生类型，兼容 XAML 绑定与项目命名空间。
/// </summary>
public partial class DeviceItemViewModelBase : ViewModelBase
{
    public DeviceItemViewModelBase(DeviceInfo device, bool isFavorite = false, bool isLocalSend = false)
    {
        Device = device;
        IsFavorite = isFavorite;
        IsLocalSend = isLocalSend;
    }

    /// <summary>是否通过 LocalSend 协议发现的第三方设备（发送走 HTTP）。</summary>
    public bool IsLocalSend { get; }

    /// <summary>底层设备模型。</summary>
    public DeviceInfo Device { get; }

    public string DeviceId => Device.DeviceId;

    public string DeviceName => string.IsNullOrWhiteSpace(Device.DeviceName) ? Device.IpAddress : Device.DeviceName;

    public string IpAddress => Device.IpAddress;

    /// <summary>设备类型说明。</summary>
    public virtual string DeviceTypeText => Device.DeviceType switch
    {
        DeviceType.Mobile => Loc.Get("手机"),
        DeviceType.Tablet => Loc.Get("平板"),
        _ => Loc.Get("桌面")
    };

    /// <summary>设备类型对应的 Fluent 图标字形。</summary>
    public string DeviceTypeGlyph => Device.DeviceType switch
    {
        DeviceType.Mobile => FluentUI.phone_24_regular,
        DeviceType.Tablet => FluentUI.tablet_24_regular,
        _ => FluentUI.desktop_24_regular
    };

    /// <summary>第二行副标题：类型 · IP · 加密标记。</summary>
    public string MetaText => $"{DeviceTypeText} · {Device.IpAddress}"
                             + (Device.SupportsTls ? Loc.Get(" · 加密") : string.Empty);

    /// <summary>收藏与协议无关：LocalSend 设备同样按 DeviceId 收藏。</summary>
    public bool CanFavorite => true;

    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    public partial bool IsFavorite { get; set; }

    public bool IsNotFavorite => !IsFavorite;

    partial void OnIsFavoriteChanged(bool value)
    {
        OnPropertyChanged(nameof(IsNotFavorite));
    }

    /// <summary>收藏后排到列表最前面，便于下次快速找到。</summary>
    public void RefreshDisplay()
    {
        OnPropertyChanged(nameof(DeviceName));
        OnPropertyChanged(nameof(IpAddress));
        OnPropertyChanged(nameof(DeviceTypeText));
        OnPropertyChanged(nameof(DeviceTypeGlyph));
        OnPropertyChanged(nameof(MetaText));
        OnPropertyChanged(nameof(CanFavorite));
    }
}
