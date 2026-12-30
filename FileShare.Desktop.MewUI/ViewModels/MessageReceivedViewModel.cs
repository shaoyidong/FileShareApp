using FileShare.Presentation;
using FileShare.Presentation.Services;
using FileShare.Presentation.ViewModels;

namespace FileShare.Desktop.MewUI.ViewModels;

/// <summary>收到文本消息弹窗 ViewModel：共享逻辑见 <see cref="MessageReceivedViewModelBase"/>。</summary>
public sealed class MessageReceivedViewModel : MessageReceivedViewModelBase
{
    public MessageReceivedViewModel(IClipboardService clipboardService) : base(clipboardService)
    {
    }
}
