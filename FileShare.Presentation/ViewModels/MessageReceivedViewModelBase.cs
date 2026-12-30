using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileShare.Presentation.Services;
using Shyd.Prism.Localization;
using Shyd.Prism.Mvvm;

namespace FileShare.Presentation.ViewModels;

/// <summary>收到文本消息弹窗 ViewModel 的跨端公共逻辑（展示与复制全文）。</summary>
public abstract partial class MessageReceivedViewModelBase : ViewModelBase
{
    private readonly IClipboardService _clipboardService;

    [ObservableProperty]
    public partial string SenderText { get; set; } = string.Empty;

    /// <summary>收到的消息全文。</summary>
    [ObservableProperty]
    public partial string Message { get; set; } = string.Empty;

    /// <summary>复制操作的结果提示（成功 / 剪贴板不可用 / 失败原因）。</summary>
    [ObservableProperty]
    public partial string CopyHintText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsCopyHintVisible { get; set; }

    public AsyncRelayCommand CopyCommand { get; }

    protected MessageReceivedViewModelBase(IClipboardService clipboardService)
    {
        _clipboardService = clipboardService ?? throw new ArgumentNullException(nameof(clipboardService));
        CopyCommand = new AsyncRelayCommand(CopyAsync);
    }

    /// <summary>按发送者与消息内容刷新界面状态。</summary>
    public void Initialize(string? senderName, string? message)
    {
        Message = message ?? string.Empty;
        SenderText = string.IsNullOrWhiteSpace(senderName)
            ? Loc.Get("收到文本消息")
            : Loc.F("收到来自 {0} 的文本消息", senderName);

        CopyHintText = string.Empty;
        IsCopyHintVisible = false;
    }

    /// <summary>复制全文；结果通过 <see cref="CopyHintText"/> 展示。</summary>
    private async Task CopyAsync()
    {
        if (string.IsNullOrEmpty(Message))
        {
            return;
        }

        try
        {
            CopyHintText = await _clipboardService.SetTextAsync(Message)
                ? Loc.Get("已复制文本消息")
                : Loc.Get("剪贴板不可用");
        }
        catch (Exception ex)
        {
            CopyHintText = Loc.F("复制失败: {0}", ex.Message);
        }

        IsCopyHintVisible = true;
    }
}
