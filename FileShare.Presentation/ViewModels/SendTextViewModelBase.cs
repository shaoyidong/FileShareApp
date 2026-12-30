using CommunityToolkit.Mvvm.ComponentModel;
using Shyd.Prism.Localization;
using Shyd.Prism.Mvvm;

namespace FileShare.Presentation.ViewModels;

/// <summary>「发送文本」弹窗 ViewModel 的跨端公共逻辑（文本、接收方描述与初始化）。</summary>
public abstract partial class SendTextViewModelBase : ViewModelBase
{
    /// <summary>用户输入的文本。</summary>
    [ObservableProperty]
    public partial string Text { get; set; } = string.Empty;

    /// <summary>状态栏展示的接收方描述。</summary>
    [ObservableProperty]
    public partial string TargetText { get; set; } = string.Empty;

    /// <summary>按接收方设备名刷新状态栏描述。</summary>
    public void Initialize(string? targetDeviceName)
    {
        TargetText = string.IsNullOrWhiteSpace(targetDeviceName)
            ? Loc.Get("接收方：未选择设备")
            : Loc.F("接收方：{0}", targetDeviceName);
    }
}
