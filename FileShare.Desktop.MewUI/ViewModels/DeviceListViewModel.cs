using FileShare.Core.Models;
using FileShare.Core.Services;
using FileShare.Desktop.MewUI.Helpers;
using FileShare.LocalSend;
using FileShare.Presentation;
using FileShare.Presentation.Helpers;
using FileShare.Presentation.Services;
using Microsoft.Extensions.Logging;
using FileShare.Presentation.Abstractions;
using FileShare.Presentation.ViewModels;

namespace FileShare.Desktop.MewUI.ViewModels;

/// <inheritdoc cref="DeviceListViewModelBase{TItem}" />
public sealed class DeviceListViewModel : DeviceListViewModelBase<DeviceItemViewModel>
{
    public DeviceListViewModel(
        IFileShareServiceManager serviceManager,
        IAppSettingsService settingsService,
        ILocalSendInteropHost? localSendHost,
        IShellContext shell,
        UiThreadDispatcher uiDispatcher,
        string localDeviceId,
        ILogger<DeviceListViewModel> logger)
        : base(serviceManager, settingsService, localSendHost, shell, uiDispatcher, localDeviceId, logger)
    {
    }

    protected override DeviceItemViewModel CreateDeviceItem(DeviceInfo device, bool isFavorite = false, bool isLocalSend = false) =>
        new(device, isFavorite, isLocalSend);

    protected override IUiTimer CreateUiTimer() => new MewUiTimer();
}
