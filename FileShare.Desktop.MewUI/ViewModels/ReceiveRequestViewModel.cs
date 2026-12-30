using FileShare.Core.Models;
using FileShare.Presentation;
using FileShare.Presentation.Models;
using FileShare.Presentation.ViewModels;

namespace FileShare.Desktop.MewUI.ViewModels;

/// <summary>接收文件确认弹窗 ViewModel：共享字段与初始化见 <see cref="ReceiveRequestViewModelBase"/>。</summary>
public sealed class ReceiveRequestViewModel : ReceiveRequestViewModelBase
{
    /// <summary>弹窗关闭后的用户选择（null 表示直接关窗）。</summary>
    public ReceiveRequestResult? Choice { get; private set; }

    public void Accept() => Choice = new ReceiveRequestResult(true, AlwaysAccept);

    public void Decline() => Choice = new ReceiveRequestResult(false, false);
}
