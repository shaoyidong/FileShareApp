using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using FileShare.Core.Models;
using FileShare.Core.Services;
using FileShare.Desktop.MewUI.Helpers;
using FileShare.Desktop.MewUI.Services;
using FileShare.LocalSend;
using FileShare.Presentation;
using FileShare.Presentation.Helpers;
using FileShare.Presentation.Services;
using Microsoft.Extensions.Logging;
using FileShare.Presentation.Abstractions;
using FileShare.Presentation.Models;
using FileShare.Presentation.ViewModels;

namespace FileShare.Desktop.MewUI.ViewModels;

/// <inheritdoc cref="DesktopTransferListViewModelBase" />
public sealed class TransferListViewModel : DesktopTransferListViewModelBase
{
    private readonly IAppDialogService _dialogs;

    public TransferListViewModel(
        IFileShareServiceManager serviceManager,
        IPickerService pickerService,
        IMessageBoxService messageBoxService,
        IAppDialogService dialogs,
        IClipboardService clipboardService,
        IAppSettingsService settingsService,
        IToastService? toastService,
        IAppHost? appLifetime,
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
            appLifetime is null ? null : new MewDesktopAppHost(appLifetime),
            localSendHost,
            deviceList,
            shell,
            uiDispatcher,
            messenger,
            localDeviceId,
            logger)
    {
        _dialogs = dialogs;
    }

    protected override void ShowReceivedMessageCard(string senderName, string message) =>
        _dialogs.ShowReceivedMessage(senderName, message);

    protected override Task<ReceiveRequestResult?> ShowReceiveRequestDialogCoreAsync(
        FileTransferInfo info,
        string senderName,
        string? saveDirectory) =>
        _dialogs.ShowReceiveRequestAsync(info, senderName, saveDirectory);
}
