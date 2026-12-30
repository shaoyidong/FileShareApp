using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using FileShare.Core.Models;
using FileShare.Core.Services;
using FileShare.Desktop.MewUI.Services;
using FileShare.LocalSend;
using FileShare.Presentation.Helpers;
using FileShare.Presentation.Services;
using FileShare.Presentation.Models;

namespace FileShare.Desktop.MewUI.Helpers;

/// <summary>MewUI 端 <see cref="ILocalSendUiBridge"/> 实现：只保留对话框适配。</summary>
public sealed class LocalSendUiBridge : LocalSendUiBridgeBase
{
    private readonly IAppDialogService _dialogs;

    public LocalSendUiBridge(
        IToastService toastService,
        IAppSettingsService settingsService,
        IAppDialogService dialogs,
        IMessenger messenger,
        IAppHost appHost,
        UiThreadDispatcher uiDispatcher)
        : base(
            toastService,
            settingsService,
            messenger,
            new MewDesktopAppHost(appHost ?? throw new ArgumentNullException(nameof(appHost))),
            uiDispatcher)
    {
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
    }

    protected override void ShowReceivedMessageCard(string senderName, string message) =>
        _dialogs.ShowReceivedMessage(senderName, message);

    protected override Task<ReceiveRequestResult?> ShowReceiveConfirmDialogAsync(
        ExternalReceiveRequest request,
        FileTransferInfo transfer) =>
        _dialogs.ShowReceiveRequestAsync(transfer, request.SenderName, request.SaveDirectory);
}
