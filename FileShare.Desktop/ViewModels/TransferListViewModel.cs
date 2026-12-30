using FileShare.Presentation.Dialogs;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using CommunityToolkit.Mvvm.Messaging;
using FileShare.Core.Models;
using FileShare.Core.Services;
using FileShare.Desktop.Helpers;
using FileShare.LocalSend;
using FileShare.Presentation;
using FileShare.Presentation.Helpers;
using FileShare.Presentation.Services;
using Microsoft.Extensions.Logging;
using Shyd.Prism.Dialogs;
using FileShare.Presentation.ViewModels;
using FileShare.Presentation.Abstractions;
using FileShare.Presentation.Models;

namespace FileShare.Desktop.ViewModels;

/// <inheritdoc cref="DesktopTransferListViewModelBase" />
public sealed class TransferListViewModel : DesktopTransferListViewModelBase
{
    private readonly IDialogService _dialogs;
    private readonly IClassicDesktopStyleApplicationLifetime? _appLifetime;

    public TransferListViewModel(
        IFileShareServiceManager serviceManager,
        IPickerService pickerService,
        IMessageBoxService messageBoxService,
        IDialogService dialogs,
        IClipboardService clipboardService,
        IAppSettingsService settingsService,
        IToastService? toastService,
        IClassicDesktopStyleApplicationLifetime? appLifetime,
        ILocalSendInteropHost? localSendHost,
        DeviceListViewModel deviceList,
        IShellContext shell,
        UiThreadDispatcher uiDispatcher,
        IMessenger messenger,
        string localDeviceId,
        ILogger<TransferListViewModel> logger)
        : base(
            serviceManager,
            pickerService,
            messageBoxService,
            clipboardService,
            settingsService,
            toastService,
            new AvaloniaDesktopAppHost(appLifetime),
            localSendHost,
            deviceList,
            shell,
            uiDispatcher,
            messenger,
            localDeviceId,
            logger)
    {
        _dialogs = dialogs;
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

    protected override async Task<ReceiveRequestResult?> ShowReceiveRequestDialogCoreAsync(
        FileTransferInfo info,
        string senderName,
        string? saveDirectory)
    {
        var result = await _dialogs.ShowDialogAsync(DialogContracts.ReceiveRequest.Name, new DialogParameters
        {
            [DialogContracts.ReceiveRequest.Transfer] = info,
            [DialogContracts.ReceiveRequest.SaveDirectory] = saveDirectory,
            [DialogContracts.ReceiveRequest.SenderName] = senderName
        }, new DialogOptions { Owner = _appLifetime?.MainWindow });

        result.Parameters.TryGetValue<ReceiveRequestResult?>(
            DialogContracts.ReceiveRequest.Result, out var choice);
        return choice;
    }
}
