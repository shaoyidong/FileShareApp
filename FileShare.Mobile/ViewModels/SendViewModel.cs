using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileShare.Core.Services;
using FileShare.LocalSend;
using FileShare.Mobile.Helpers;
using FileShare.Mobile.Localization;
using FileShare.Mobile.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.Storage;

using DeviceInfo = FileShare.Core.Models.DeviceInfo;

namespace FileShare.Mobile.ViewModels;

/// <summary>
/// 首页发送能力：文件 / 多文件 / 媒体 / 文件夹 / 文本（LocalSend 对端走 HTTP v2，自有设备走 TCP）。
/// </summary>
public class SendViewModel : ObservableObject
{
    private readonly IFileShareServiceManager _serviceManager;
    private readonly IAlertService _alertService;
    private readonly IFileTransferForegroundService _foregroundService;
    private readonly IPickerService _filePickerService;
    private readonly ILocalSendInteropHost? _localSendHost;
    private readonly DeviceListViewModel _deviceList;
    private readonly TransferListViewModel _transferList;
    private readonly IMobileShellContext _shell;
    private readonly ILogger _logger;

    public ICommand SendFileCommand { get; }
    public ICommand SendMultipleFilesCommand { get; }
    public ICommand SendMediaCommand { get; }
    public ICommand SendFolderCommand { get; }
    public ICommand SendTextCommand { get; }

    public SendViewModel(
        IFileShareServiceManager serviceManager,
        IAlertService alertService,
        IFileTransferForegroundService foregroundService,
        IPickerService filePickerService,
        ILocalSendInteropHost? localSendHost,
        DeviceListViewModel deviceList,
        TransferListViewModel transferList,
        IMobileShellContext shell,
        ILogger<SendViewModel> logger)
    {
        _serviceManager = serviceManager;
        _alertService = alertService;
        _foregroundService = foregroundService;
        _filePickerService = filePickerService;
        _localSendHost = localSendHost;
        _deviceList = deviceList;
        _transferList = transferList;
        _shell = shell;
        _logger = logger;

        SendFileCommand = new AsyncRelayCommand(SendFileAsync);
        SendMultipleFilesCommand = new AsyncRelayCommand(SendMultipleFilesAsync);
        SendMediaCommand = new AsyncRelayCommand(SendMediaAsync);
        SendFolderCommand = new AsyncRelayCommand(SendFolderAsync);
        SendTextCommand = new AsyncRelayCommand(() => SendTextAsync());
    }

    internal async Task SendFileAsync()
    {
        var selectedDevice = _deviceList.SelectedDevice;
        if (selectedDevice == null)
        {
            await _alertService.DisplayToastAsync(L.Get("请先选择目标设备")).ConfigureAwait(false);
            return;
        }

        try
        {
            await _foregroundService.StartServiceAsync();
            // 打开文件选择器
            var result = await _filePickerService.PickFileAsync(new PickOptions
            {
                PickerTitle = L.Get("选择要发送的文件"),

            }).ConfigureAwait(false);

            if (result != null)
            {
                _shell.RunOnUiThread(() =>
                {
                    _shell.StatusMessage = L.F("正在发送文件: {0}", result.FileName);
                });

                var localSendPeer = _deviceList.GetLocalSendPeer(selectedDevice);
                if (localSendPeer is not null)
                {
                    await SendFilesToLocalSendPeerAsync(localSendPeer, new[] { result.FullPath }).ConfigureAwait(false);
                    return;
                }

                await _serviceManager.SendFileAsync(result.FullPath, selectedDevice).ConfigureAwait(false);
                _logger.LogInformation("文件发送成功: {FilePath} 到设备 {DeviceName}", result.FullPath, selectedDevice.DeviceName);
            }
        }
        catch (Exception ex)
        {
            _shell.StatusMessage = L.F("发送文件失败: {0}", ex.Message);
            await _alertService.DisplayToastAsync(ex.Message).ConfigureAwait(false);
            _logger.LogError(ex, "发送文件失败到设备 {DeviceName}", selectedDevice.DeviceName);
        }
        finally
        {
            _transferList.StopForegroundServiceIfNoTasksRunning();
        }
    }

    /// <summary>一次选择多个文件发送（顺序发送）。</summary>
    internal async Task SendMultipleFilesAsync()
    {
        var selectedDevice = _deviceList.SelectedDevice;
        if (selectedDevice == null)
        {
            await _alertService.DisplayToastAsync(L.Get("请先选择目标设备")).ConfigureAwait(false);
            return;
        }

        try
        {
            var files = await _filePickerService.PickFilesAsync(new PickOptions
            {
                PickerTitle = L.Get("选择要发送的文件（可多选）")
            }).ConfigureAwait(false);

            if (files.Count == 0)
            {
                return;
            }

            await _foregroundService.StartServiceAsync().ConfigureAwait(false);

            _shell.RunOnUiThread(() => _shell.StatusMessage = L.F("正在发送 {0} 个文件...", files.Count));

            var paths = files.Select(file => file.FullPath).Where(path => !string.IsNullOrEmpty(path)).ToList();
            var localSendPeer = _deviceList.GetLocalSendPeer(selectedDevice);
            if (localSendPeer is not null)
            {
                await SendFilesToLocalSendPeerAsync(localSendPeer, paths).ConfigureAwait(false);
                return;
            }

            await _serviceManager.SendFilesAsync(paths, selectedDevice).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _shell.StatusMessage = L.F("发送文件失败: {0}", ex.Message);
            await _alertService.DisplayToastAsync(ex.Message).ConfigureAwait(false);
            _logger.LogError(ex, "批量发送文件失败");
        }
        finally
        {
            _transferList.StopForegroundServiceIfNoTasksRunning();
        }
    }

    /// <summary>
    /// 发送媒体：系统选择器只显示图片 / 视频（类似 LocalSend 移动端的「发送媒体」），
    /// 支持多选，选中后按普通文件顺序发送。
    /// </summary>
    internal async Task SendMediaAsync()
    {
        var selectedDevice = _deviceList.SelectedDevice;
        if (selectedDevice == null)
        {
            await _alertService.DisplayToastAsync(L.Get("请先选择目标设备")).ConfigureAwait(false);
            return;
        }

        try
        {
            var files = await _filePickerService.PickFilesAsync(new PickOptions
            {
                PickerTitle = L.Get("选择要发送的图片或视频（可多选）"),
                FileTypes = MediaFileTypes.ImagesAndVideos
            }).ConfigureAwait(false);

            if (files.Count == 0)
            {
                return;
            }

            await _foregroundService.StartServiceAsync().ConfigureAwait(false);

            _shell.RunOnUiThread(() => _shell.StatusMessage = L.F("正在发送 {0} 个媒体文件...", files.Count));

            var paths = files.Select(file => file.FullPath).Where(path => !string.IsNullOrEmpty(path)).ToList();
            var localSendPeer = _deviceList.GetLocalSendPeer(selectedDevice);
            if (localSendPeer is not null)
            {
                await SendFilesToLocalSendPeerAsync(localSendPeer, paths).ConfigureAwait(false);
                return;
            }

            await _serviceManager.SendFilesAsync(paths, selectedDevice).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _shell.StatusMessage = L.F("发送媒体失败: {0}", ex.Message);
            await _alertService.DisplayToastAsync(ex.Message).ConfigureAwait(false);
            _logger.LogError(ex, "发送媒体失败");
        }
        finally
        {
            _transferList.StopForegroundServiceIfNoTasksRunning();
        }
    }

    /// <summary>选择文件夹并递归发送（保留目录结构）。</summary>
    internal async Task SendFolderAsync()
    {
        var selectedDevice = _deviceList.SelectedDevice;
        if (selectedDevice == null)
        {
            await _alertService.DisplayToastAsync(L.Get("请先选择目标设备")).ConfigureAwait(false);
            return;
        }

        try
        {
            var folder = await _filePickerService.PickFolderAsync(L.Get("选择要发送的文件夹")).ConfigureAwait(false);

            if (string.IsNullOrEmpty(folder))
            {
                await _alertService.DisplayToastAsync(L.Get("当前平台不支持直接选择文件夹，可用「发送多个文件」")).ConfigureAwait(false);
                return;
            }

            await _foregroundService.StartServiceAsync().ConfigureAwait(false);

            _shell.RunOnUiThread(() => _shell.StatusMessage = L.F("正在发送文件夹: {0}", Path.GetFileName(folder)));

            var localSendPeer = _deviceList.GetLocalSendPeer(selectedDevice);
            if (localSendPeer is not null)
            {
                var folderFiles = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories);
                await SendFilesToLocalSendPeerAsync(localSendPeer, folderFiles, folder).ConfigureAwait(false);
                return;
            }

            await _serviceManager.SendFolderAsync(folder, selectedDevice).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _shell.StatusMessage = L.F("发送文件夹失败: {0}", ex.Message);
            await _alertService.DisplayToastAsync(ex.Message).ConfigureAwait(false);
            _logger.LogError(ex, "发送文件夹失败");
        }
        finally
        {
            _transferList.StopForegroundServiceIfNoTasksRunning();
        }
    }

    /// <summary>
    /// 发送系统「分享 / 打开方式」传入的待发送内容（先文件后设备流程）：
    /// 文件走与普通发送一致的路径（LocalSend 对端走 HTTP，自有设备走 TCP），纯文本走文本消息。
    /// </summary>
    internal async Task SendExternalShareAsync(DeviceInfo device, PendingShare pending)
    {
        try
        {
            await _foregroundService.StartServiceAsync().ConfigureAwait(false);

            if (pending.HasFiles)
            {
                var existingFiles = pending.Files.Where(file => File.Exists(file.Path)).ToList();
                var paths = existingFiles.Select(file => file.Path).ToList();
                if (paths.Count == 0)
                {
                    await _alertService.DisplayToastAsync(L.Get("文件已不可用")).ConfigureAwait(false);
                    return;
                }

                _shell.RunOnUiThread(() => _shell.StatusMessage = paths.Count == 1
                    ? L.F("正在发送文件: {0}", existingFiles[0].DisplayName)
                    : L.F("正在发送 {0} 个文件...", paths.Count));

                var localSendPeer = _deviceList.GetLocalSendPeer(device);
                if (localSendPeer is not null)
                {
                    await SendFilesToLocalSendPeerAsync(localSendPeer, paths).ConfigureAwait(false);
                    return;
                }

                if (paths.Count == 1)
                {
                    await _serviceManager.SendFileAsync(paths[0], device).ConfigureAwait(false);
                }
                else
                {
                    await _serviceManager.SendFilesAsync(paths, device).ConfigureAwait(false);
                }

                return;
            }

            var text = pending.Text;
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            _shell.RunOnUiThread(() => _shell.StatusMessage = L.F("正在发送文本（{0} 字符）...", text.Length));

            var peer = _deviceList.GetLocalSendPeer(device);
            if (peer is not null)
            {
                var lsResult = await _localSendHost!
                    .SendMessageAsync(peer, text)
                    .ConfigureAwait(false);
                _shell.RunOnUiThread(() => _shell.StatusMessage = lsResult.Success
                    ? L.Get("文本已发送")
                    : L.Get("文本发送失败"));
                return;
            }

            var success = await _serviceManager.SendTextMessageAsync(text, device).ConfigureAwait(false);
            _shell.RunOnUiThread(() => _shell.StatusMessage = success
                ? L.Get("文本已发送")
                : L.Get("文本发送失败"));
        }
        catch (Exception ex)
        {
            _shell.RunOnUiThread(() => _shell.StatusMessage = L.F("发送失败: {0}", ex.Message));
            await _alertService.DisplayToastAsync(ex.Message).ConfigureAwait(false);
            _logger.LogError(ex, "发送外部分享内容失败");
        }
        finally
        {
            _transferList.StopForegroundServiceIfNoTasksRunning();
        }
    }

    /// <summary>发送文本（对端收到一条可复制的文本消息，不落盘）。</summary>
    internal async Task SendTextAsync(string? presetText = null)
    {
        var selectedDevice = _deviceList.SelectedDevice;
        if (selectedDevice == null)
        {
            await _alertService.DisplayToastAsync(L.Get("请先选择目标设备")).ConfigureAwait(false);
            return;
        }

        var text = presetText;
        if (string.IsNullOrWhiteSpace(text))
        {
            text = await _alertService.DisplayPromptAsync(
                L.Get("发送文本"),
                L.Get("输入要发送的文本，将以文本消息发送"),
                L.Get("发送"),
                L.Get("取消")).ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        try
        {
            await _foregroundService.StartServiceAsync().ConfigureAwait(false);
            _shell.RunOnUiThread(() => _shell.StatusMessage = L.F("正在发送文本（{0} 字符）...", text.Length));

            var localSendPeer = _deviceList.GetLocalSendPeer(selectedDevice);
            if (localSendPeer is not null)
            {
                var lsResult = await _localSendHost!
                    .SendMessageAsync(localSendPeer, text)
                    .ConfigureAwait(false);
                _shell.RunOnUiThread(() => _shell.StatusMessage = lsResult.Success
                    ? L.Get("文本已发送")
                    : L.Get("文本发送失败"));
                return;
            }

            var success = await _serviceManager.SendTextMessageAsync(text, selectedDevice).ConfigureAwait(false);
            _shell.RunOnUiThread(() => _shell.StatusMessage = success
                ? L.Get("文本已发送")
                : L.Get("文本发送失败"));
        }
        catch (Exception ex)
        {
            _shell.StatusMessage = L.F("发送文本失败: {0}", ex.Message);
            await _alertService.DisplayToastAsync(ex.Message).ConfigureAwait(false);
            _logger.LogError(ex, "发送文本失败");
        }
        finally
        {
            _transferList.StopForegroundServiceIfNoTasksRunning();
        }
    }

    /// <summary>把文件按 LocalSend 协议发送（不存在的文件跳过）。</summary>
    private async Task SendFilesToLocalSendPeerAsync(
        LocalSendPeer peer, IEnumerable<string> paths, string? relativeRoot = null)
    {
        var sent = 0;
        var failed = 0;

        foreach (var path in paths)
        {
            if (!File.Exists(path))
            {
                continue;
            }

            var relative = relativeRoot is null
                ? null
                : Path.GetRelativePath(relativeRoot, path).Replace('\\', '/');

            var result = await _localSendHost!
                .SendFileAsync(peer, path, relative)
                .ConfigureAwait(false);

            if (result.Success)
            {
                sent++;
            }
            else
            {
                failed++;
                _logger.LogWarning("LocalSend 发送失败: {Path} - {Error}", path, result.Error);
            }
        }

        _shell.RunOnUiThread(() => _shell.StatusMessage = failed == 0
            ? L.F("已发送 {0} 个文件到 {1}", sent, peer.Alias)
            : L.F("发送完成: 成功 {0}，失败 {1}", sent, failed));
    }
}
