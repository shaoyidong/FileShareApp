using FileShare.Presentation.Dialogs;
using System;
using CommunityToolkit.Mvvm.Input;
using FileShare.Presentation;
using FileShare.Presentation.Services;
using Shyd.Prism.Dialogs;
using Shyd.Prism.Localization;
using Shyd.Prism.Mvvm;
using FileShare.Presentation.ViewModels;

namespace FileShare.Desktop.ViewModels;

/// <summary>
/// 收到文本消息展示弹窗 ViewModel（非模态、不抢焦点）：展示与复制逻辑见
/// <see cref="MessageReceivedViewModelBase"/>，这里负责 Avalonia 对话框生命周期。
/// </summary>
public sealed partial class MessageReceivedViewModel : MessageReceivedViewModelBase, IDialogAware, IDialogAwareWindowOptions
{
    /// <inheritdoc />
    public string Title => Loc.Get("收到文本消息");

    /// <inheritdoc />
    public event Action<IDialogResult>? RequestClose;

    public RelayCommand CloseCommand { get; }

    /// <summary>设计器 / 单元测试使用的无参构造。</summary>
    public MessageReceivedViewModel() : this(NullClipboardService.Instance)
    {
    }

    public MessageReceivedViewModel(IClipboardService clipboardService) : base(clipboardService)
    {
        CloseCommand = new RelayCommand(() => RequestClose?.Invoke(
            new DialogResult(ButtonResult.Cancel)));
    }

    /// <inheritdoc />
    public bool CanCloseDialog() => true;

    /// <inheritdoc />
    public void OnDialogClosed()
    {
    }

    /// <inheritdoc />
    public void OnDialogOpened(IDialogParameters parameters)
    {
        parameters.TryGetValue<string>(DialogContracts.MessageReceived.SenderName, out var senderName);
        parameters.TryGetValue<string>(DialogContracts.MessageReceived.Message, out var message);
        Initialize(senderName, message);
    }

    /// <inheritdoc />
    public void ConfigureWindowOptions(DialogWindowOptions options)
    {
        // 消息窗不抢焦点：宿主窗口以非激活方式显示（沿用原 MessageReceivedWindow.ShowActivated=False）
        options.ShowActivated = false;
    }
}
