using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using FileShare.Core.Models;
using FileShare.Core.Services;
using FileShare.LocalSend;
using FileShare.Mobile.Localization;
using FileShare.Mobile.Services;
using FileShare.Presentation.Helpers;
using FileShare.Presentation.Services;
using FileShare.Presentation.ViewModels;
using Microsoft.Extensions.Logging;

using DeviceInfo = FileShare.Core.Models.DeviceInfo;

namespace FileShare.Mobile.ViewModels;

/// <summary>
/// 移动端发送子视图模型：在共享 <see cref="SendViewModelBase"/> 之上扩展媒体选择器与系统分享入口，
/// 多文件按设置中的并发数直接发送到普通传输列表，不再维护待发送队列。
/// </summary>
public sealed class SendViewModel : SendViewModelBase
{
    /// <summary><see cref="SendMediaCommand"/> 的图片参数。</summary>
    public const string MediaPhoto = "photo";

    /// <summary><see cref="SendMediaCommand"/> 的视频参数。</summary>
    public const string MediaVideo = "video";

    private readonly IAlertService _alertService;
    private readonly IFileTransferForegroundService _foregroundService;
    private readonly IMobilePickerService _filePickerService;
    private readonly DeviceListViewModel _deviceList;
    private readonly TransferListViewModel _transferList;
    private readonly IMobileShellContext _shell;

    public SendViewModel(
        IFileShareServiceManager serviceManager,
        IAlertService alertService,
        IFileTransferForegroundService foregroundService,
        IMobilePickerService filePickerService,
        IClipboardService clipboardService,
        ILocalSendInteropHost? localSendHost,
        IAppSettingsService settingsService,
        DeviceListViewModel deviceList,
        TransferListViewModel transferList,
        IMobileShellContext shell,
        UiThreadDispatcher uiDispatcher,
        ILogger<SendViewModel> logger)
        : base(serviceManager, filePickerService, clipboardService, localSendHost, settingsService, shell, uiDispatcher, logger)
    {
        _alertService = alertService;
        _foregroundService = foregroundService;
        _filePickerService = filePickerService;
        _deviceList = deviceList;
        _transferList = transferList;
        _shell = shell;

        SendMediaCommand = new AsyncRelayCommand<string?>(SendMediaAsync);
    }

    /// <summary>选择多个文件并直接按并发设置发送（复用共享基类的 <see cref="SendViewModelBase.SendFilesCommand"/>）。</summary>
    public ICommand SendMultipleFilesCommand => SendFilesCommand;

    /// <summary>发送图片或视频（参数使用 <see cref="MediaPhoto"/> / <see cref="MediaVideo"/>）。</summary>
    public ICommand SendMediaCommand { get; }

    protected override DeviceInfo? SelectedDevice => _deviceList.SelectedDevice;

    protected override LocalSendPeer? SelectedLocalSendPeer =>
        _deviceList.SelectedDevice is { } device ? _deviceList.GetLocalSendPeer(device) : null;

    protected override async Task<string?> ShowSendTextDialogAsync(string targetDeviceName) =>
        await _alertService.DisplayPromptAsync(
            L.Get("发送文本"),
            L.F("发送给 {0}：输入要发送的文本", targetDeviceName),
            L.Get("发送"),
            L.Get("取消"));

    protected override async Task OnSendStartingAsync()
    {
        await _foregroundService.StartServiceAsync().ConfigureAwait(true);
    }

    protected override void OnSendFinished()
    {
        _transferList.StopForegroundServiceIfNoTasksRunning();
    }

    /// <summary>发送图片 / 视频：走系统相册多选网格。</summary>
    private Task SendMediaAsync(string? mediaKind) =>
        string.Equals(mediaKind, MediaVideo, StringComparison.OrdinalIgnoreCase)
            ? SendPickedAsync(_filePickerService.PickVideosAsync, "发送媒体失败", "发送视频失败")
            : SendPickedAsync(_filePickerService.PickPhotosAsync, "发送媒体失败", "发送图片失败");

    /// <summary>
    /// 发送系统「分享 / 打开方式」传入的待发送内容（先文件后设备流程）：
    /// 文件走与普通发送一致的路径（LocalSend 对端走 HTTP，自有设备走 TCP），纯文本走文本消息。
    /// </summary>
    internal async Task SendExternalShareAsync(DeviceInfo device, PendingShare pending)
    {
        try
        {
            if (pending.HasFiles)
            {
                var existingFiles = pending.Files.Where(file => File.Exists(file.Path)).ToList();
                var paths = existingFiles.Select(file => file.Path).ToList();
                if (paths.Count == 0)
                {
                    await _alertService.DisplayToastAsync(L.Get("文件已不可用")).ConfigureAwait(false);
                    return;
                }

                var summary = paths.Count == 1
                    ? L.F("正在发送文件: {0}", existingFiles[0].DisplayName)
                    : L.F("正在发送 {0} 个文件...", paths.Count);
                UiDispatcher.Run(() => _shell.StatusMessage = summary);

                // 复用共享发送主流程：LocalSend 对端走 HTTP，自有设备走 TCP，按并发设置发送。
                await SendPathsAsync(paths).ConfigureAwait(false);
                return;
            }

            var text = pending.Text;
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            // 复用共享文本发送流程（LocalSend Preview / 自有协议文本消息）。
            await SendTextWithBatchAsync(text).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            UiDispatcher.Run(() => _shell.StatusMessage = L.F("发送失败: {0}", ex.Message));
            await _alertService.DisplayToastAsync(ex.Message).ConfigureAwait(false);
            Logger.LogError(ex, "发送外部分享内容失败");
        }
        finally
        {
            _transferList.StopForegroundServiceIfNoTasksRunning();
        }
    }

    private async Task<bool> EnsureSelectedDeviceAsync()
    {
        if (_deviceList.SelectedDevice is not null)
        {
            return true;
        }

        await _alertService.DisplayToastAsync(L.Get("请先选择目标设备"));
        return false;
    }

    private async Task SendPickedAsync(
        Func<Task<IReadOnlyList<string>>> pickAsync,
        string errorTitle,
        string logTitle)
    {
        if (!await EnsureSelectedDeviceAsync())
        {
            return;
        }

        try
        {
            var paths = await pickAsync();
            if (paths.Count == 0)
            {
                return;
            }

            await SendPathsAsync(paths);
        }
        catch (Exception ex)
        {
            await HandleSendErrorAsync(errorTitle, logTitle, ex);
        }
    }

    private async Task HandleSendErrorAsync(string errorTitle, string logTitle, Exception ex)
    {
        UiDispatcher.Run(() => _shell.StatusMessage = L.F("{0}: {1}", errorTitle, ex.Message));
        await _alertService.DisplayToastAsync(ex.Message);
        Logger.LogError(ex, "{Title}", logTitle);
    }
}