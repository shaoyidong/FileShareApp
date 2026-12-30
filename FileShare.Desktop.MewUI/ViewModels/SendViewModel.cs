using System.Threading.Tasks;
using FileShare.Core.Models;
using FileShare.Core.Services;
using FileShare.Desktop.MewUI.Services;
using FileShare.LocalSend;
using FileShare.Presentation.Abstractions;
using FileShare.Presentation.Helpers;
using FileShare.Presentation.Services;
using FileShare.Presentation.ViewModels;
using Microsoft.Extensions.Logging;
using Shyd.Prism.Localization;

namespace FileShare.Desktop.MewUI.ViewModels;

/// <summary>MewUI 桌面端发送子视图模型：读写当前选中设备，并弹出发送文本对话框。</summary>
public sealed class SendViewModel : SendViewModelBase
{
    private readonly IAppDialogService _dialogs;
    private readonly IAppHost? _appLifetime;
    private readonly DeviceListViewModel _deviceList;

    public SendViewModel(
        IFileShareServiceManager serviceManager,
        IPickerService pickerService,
        IAppDialogService dialogs,
        IClipboardService clipboardService,
        IAppHost? appLifetime,
        ILocalSendInteropHost? localSendHost,
        DeviceListViewModel deviceList,
        IShellContext shell,
        UiThreadDispatcher uiDispatcher,
        IAppSettingsService settingsService,
        ILogger<SendViewModel> logger)
        : base(serviceManager, pickerService, clipboardService, localSendHost, settingsService, shell, uiDispatcher, logger)
    {
        _dialogs = dialogs;
        _appLifetime = appLifetime;
        _deviceList = deviceList ?? throw new System.ArgumentNullException(nameof(deviceList));
    }

    protected override DeviceInfo? SelectedDevice => _deviceList.SelectedDevice;

    protected override LocalSendPeer? SelectedLocalSendPeer => _deviceList.SelectedLocalSendPeer;

    protected override bool TryAutoSelectSingleDevice()
    {
        if (_deviceList.Devices.Count != 1)
        {
            return false;
        }

        _deviceList.SelectedItem = _deviceList.Devices[0];
        return true;
    }

    protected override Task<string?> ShowSendTextDialogAsync(string targetDeviceName) =>
        ShowSendTextDialogCoreAsync(targetDeviceName);

    private async Task<string?> ShowSendTextDialogCoreAsync(string targetDeviceName)
    {
        if (_appLifetime?.MainWindow is null)
        {
            ShellContext.StatusMessage = Loc.Get("当前窗口不可用，无法打开文本编辑框");
            return null;
        }

        return await _dialogs.ShowSendTextAsync(targetDeviceName);
    }
}