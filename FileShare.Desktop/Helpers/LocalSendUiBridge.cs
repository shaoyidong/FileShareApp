using FileShare.Presentation.Dialogs;
using System;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using CommunityToolkit.Mvvm.Messaging;
using FileShare.Core.Models;
using FileShare.Core.Services;
using FileShare.Desktop.Helpers;
using FileShare.LocalSend;
using FileShare.Presentation.Helpers;
using FileShare.Presentation.Services;
using Shyd.Prism.Dialogs;
using FileShare.Presentation.Models;

namespace FileShare.Desktop.Helpers;

/// <summary>Avalonia 桌面端 <see cref="ILocalSendUiBridge"/> 实现：只保留对话框适配。</summary>
public sealed class LocalSendUiBridge : LocalSendUiBridgeBase
{
    private readonly IDialogService _dialogs;
    private readonly IClassicDesktopStyleApplicationLifetime _appLifetime;

    public LocalSendUiBridge(
        IToastService toastService,
        IAppSettingsService settingsService,
        IDialogService dialogs,
        IMessenger messenger,
        IClassicDesktopStyleApplicationLifetime appLifetime,
        UiThreadDispatcher uiDispatcher)
        : base(
            toastService,
            settingsService,
            messenger,
            new AvaloniaDesktopAppHost(appLifetime ?? throw new ArgumentNullException(nameof(appLifetime))),
            uiDispatcher)
    {
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _appLifetime = appLifetime;
    }

    protected override void ShowReceivedMessageCard(string senderName, string message)
    {
        _dialogs.Show(DialogContracts.MessageReceived.Name, new DialogParameters
        {
            [DialogContracts.MessageReceived.SenderName] = senderName,
            [DialogContracts.MessageReceived.Message] = message
        });
    }

    protected override async Task<ReceiveRequestResult?> ShowReceiveConfirmDialogAsync(
        ExternalReceiveRequest request,
        FileTransferInfo transfer)
    {
        var result = await _dialogs.ShowDialogAsync(DialogContracts.ReceiveRequest.Name, new DialogParameters
        {
            [DialogContracts.ReceiveRequest.Transfer] = transfer,
            [DialogContracts.ReceiveRequest.SaveDirectory] = request.SaveDirectory,
            [DialogContracts.ReceiveRequest.SenderName] = request.SenderName
        }, new DialogOptions { Owner = _appLifetime?.MainWindow, Timeout = TimeSpan.FromSeconds(60) }).ConfigureAwait(false);

        result.Parameters.TryGetValue<ReceiveRequestResult?>(
            DialogContracts.ReceiveRequest.Result, out var choice);
        return choice;
    }
}
