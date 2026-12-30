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
using FileShare.Presentation.Abstractions;
using FileShare.Presentation.Helpers;
using FileShare.Presentation.Services;
using FileShare.LocalSend;
using Microsoft.Extensions.Logging;
using Shyd.Prism.Localization;
using Shyd.Prism.Mvvm;

namespace FileShare.Presentation.ViewModels;

/// <summary>
/// 发送子视图模型（三端共享）：文件 / 文件夹 / 文本 / 剪贴板发送。
/// 不再维护待发送队列与暂停 / 重排等操作；选择多个文件时按设置中的
/// <see cref="AppSettings.ParallelTransfers"/> 并发发送，进度与结果直接显示在正常传输列表中。
/// </summary>
public abstract class SendViewModelBase : ViewModelBase
{
    private readonly IFileShareServiceManager _serviceManager;
    private readonly IPickerService _pickerService;
    private readonly IClipboardService _clipboardService;
    private readonly ILocalSendInteropHost? _localSendHost;
    private readonly IAppSettingsService _settingsService;
    private readonly IShellStatusContext _shell;
    private readonly UiThreadDispatcher _uiDispatcher;
    private readonly ILogger _logger;
    private readonly Lock _statsLock = new();
    private int _activeBatches;

    public ICommand SendFileCommand { get; }
    public ICommand SendFilesCommand { get; }
    public ICommand SendFolderCommand { get; }
    public ICommand SendTextCommand { get; }
    public ICommand SendClipboardCommand { get; }

    protected SendViewModelBase(
        IFileShareServiceManager serviceManager,
        IPickerService pickerService,
        IClipboardService clipboardService,
        ILocalSendInteropHost? localSendHost,
        IAppSettingsService settingsService,
        IShellStatusContext shell,
        UiThreadDispatcher uiDispatcher,
        ILogger logger)
    {
        _serviceManager = serviceManager;
        _pickerService = pickerService;
        _clipboardService = clipboardService;
        _localSendHost = localSendHost;
        _settingsService = settingsService;
        _shell = shell;
        _uiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));
        _logger = logger;

        SendFileCommand = new AsyncRelayCommand(SendFileFromPickerAsync);
        SendFilesCommand = new AsyncRelayCommand(SendFilesFromPickerAsync);
        SendFolderCommand = new AsyncRelayCommand(SendFolderFromPickerAsync);
        SendTextCommand = new AsyncRelayCommand(SendTextFromDialogAsync);
        SendClipboardCommand = new AsyncRelayCommand(SendClipboardAsync);
    }

    protected IShellStatusContext ShellContext => _shell;

    /// <summary>UI 线程调度器。</summary>
    protected UiThreadDispatcher UiDispatcher => _uiDispatcher;

    protected IFileShareServiceManager ServiceManager => _serviceManager;

    protected ILogger Logger => _logger;

    /// <summary>当前发送目标设备（各端从自己的设备列表读取）。</summary>
    protected abstract DeviceInfo? SelectedDevice { get; }

    /// <summary>当前目标对应的 LocalSend 对端（没有则走自有协议）。</summary>
    protected abstract LocalSendPeer? SelectedLocalSendPeer { get; }

    /// <summary>未选择设备时尝试自动选中唯一设备（桌面端拖拽场景使用）。</summary>
    protected virtual bool TryAutoSelectSingleDevice() => false;

    /// <summary>发送批次开始前触发（移动端用来启动前台服务）。</summary>
    protected virtual Task OnSendStartingAsync() => Task.CompletedTask;

    /// <summary>发送批次结束后触发（移动端用来停前台服务）。</summary>
    protected virtual void OnSendFinished()
    {
    }

    /// <summary>弹出文本编辑对话框并返回用户输入的文本；取消或窗口不可用时返回 null。</summary>
    protected abstract Task<string?> ShowSendTextDialogAsync(string targetDeviceName);

    /// <summary>同时发送的文件数量（1~4，来自设置）。</summary>
    protected int Parallelism => Math.Clamp(_settingsService.Current.ParallelTransfers, 1, 4);

    /// <summary>单文件发送（保留旧入口）。</summary>
    private async Task SendFileFromPickerAsync()
    {
        var target = SelectedDevice;
        if (target is null)
        {
            _shell.StatusMessage = Loc.Get("请先选择目标设备");
            return;
        }

        var files = await _pickerService.OpenFilePickerAsync(Loc.Get("选择要发送的文件"), allowMultiple: false);
        if (files.Count == 0)
        {
            return;
        }

        var filePath = files[0];
        await RunBatchAsync(async () =>
        {
            try
            {
                _shell.StatusMessage = Loc.F("准备发送文件: {0}", Path.GetFileName(filePath));
                bool success;
                var peer = SelectedLocalSendPeer;
                if (peer is not null && _localSendHost is not null)
                {
                    var result = await _localSendHost.SendFileAsync(peer, filePath).ConfigureAwait(true);
                    success = result.Success;
                }
                else
                {
                    success = await _serviceManager.SendFileAsync(filePath, target).ConfigureAwait(true);
                }

                if (success)
                {
                    _shell.StatusMessage = Loc.Get("文件发送成功");
                    _logger.LogInformation("文件发送成功: {Path} 到设备 {Device}", filePath, target.DeviceName);
                }
                else
                {
                    _shell.StatusMessage = Loc.Get("文件发送失败");
                    _logger.LogError("文件发送失败: {Path} 到设备 {Device}", filePath, target.DeviceName);
                }
            }
            catch (Exception ex)
            {
                _shell.StatusMessage = Loc.F("发送文件失败: {0}", ex.Message);
                _logger.LogError(ex, "发送文件失败: {Path} 到设备 {Device}", filePath, target.DeviceName);
            }
        }).ConfigureAwait(true);
    }

    /// <summary>多文件发送（一次选择多个文件）。</summary>
    private async Task SendFilesFromPickerAsync()
    {
        if (SelectedDevice is null)
        {
            _shell.StatusMessage = Loc.Get("请先选择目标设备");
            return;
        }

        var files = await _pickerService.OpenFilePickerAsync(Loc.Get("选择要发送的文件（可多选）"), allowMultiple: true);
        if (files.Count == 0)
        {
            return;
        }

        var paths = files.Where(File.Exists).ToList();
        if (paths.Count == 0)
        {
            _shell.StatusMessage = Loc.Get("没有可发送的文件");
            return;
        }

        await SendPathsAsync(paths).ConfigureAwait(true);
    }

    /// <summary>把一批本地路径发送到当前选中的设备（普通文件，不保留目录结构）。</summary>
    public async Task SendPathsAsync(IReadOnlyList<string> paths)
    {
        var existing = paths.Where(File.Exists).ToList();
        if (existing.Count == 0)
        {
            _shell.StatusMessage = Loc.Get("没有可发送的文件");
            return;
        }

        await SendItemsAsync(existing.Select(path => new SendItem(path, null)).ToList()).ConfigureAwait(true);
    }

    /// <summary>发送整个文件夹（保留目录结构）。</summary>
    private async Task SendFolderFromPickerAsync()
    {
        if (SelectedDevice is null)
        {
            _shell.StatusMessage = Loc.Get("请先选择目标设备");
            return;
        }

        var folderPath = await _pickerService.OpenFolderPickerAsync(Loc.Get("选择要发送的文件夹"));
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            return;
        }

        await SendFolderPathAsync(folderPath).ConfigureAwait(true);
    }

    /// <summary>发送指定文件夹（保留目录结构；移动端选择文件夹后复用）。</summary>
    public async Task SendFolderPathAsync(string folderPath)
    {
        var target = SelectedDevice;
        if (target is null)
        {
            _shell.StatusMessage = Loc.Get("请先选择目标设备");
            return;
        }

        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            _shell.StatusMessage = Loc.Get("文件夹为空，无需发送");
            return;
        }

        var peer = SelectedLocalSendPeer;
        if (peer is not null && _localSendHost is not null)
        {
            if (!TryEnumerateFolder(folderPath, out var items))
            {
                return;
            }

            await RunBatchAsync(async () =>
            {
                _shell.StatusMessage = Loc.F("正在发送文件夹（{0} 个文件）...", items.Count);
                await SendLocalSendItemsAsync(peer, items).ConfigureAwait(true);
            }).ConfigureAwait(true);
            return;
        }

        await RunBatchAsync(async () =>
        {
            try
            {
                _shell.StatusMessage = Loc.F("正在发送文件夹: {0}", Path.GetFileName(folderPath));
                var success = await _serviceManager
                    .SendFolderAsync(folderPath, target, null, Parallelism)
                    .ConfigureAwait(true);
                _shell.StatusMessage = success ? Loc.Get("文件发送成功") : Loc.Get("文件发送失败");
                if (!success)
                {
                    _logger.LogError("发送文件夹失败: {Path} 到设备 {Device}", folderPath, target.DeviceName);
                }
            }
            catch (Exception ex)
            {
                _shell.StatusMessage = Loc.F("发送文件夹失败: {0}", ex.Message);
                _logger.LogError(ex, "发送文件夹失败: {Path} 到设备 {Device}", folderPath, target.DeviceName);
            }
        }).ConfigureAwait(true);
    }

    private bool TryEnumerateFolder(string folderPath, out List<SendItem> items)
    {
        try
        {
            var root = new DirectoryInfo(folderPath);
            var files = root.EnumerateFiles("*", SearchOption.AllDirectories)
                .Select(file => file.FullName)
                .ToList();

            if (files.Count == 0)
            {
                _shell.StatusMessage = Loc.Get("文件夹为空，无需发送");
                items = new List<SendItem>();
                return false;
            }

            items = files.Select(path => new SendItem(
                    path,
                    Path.Combine(root.Name, Path.GetRelativePath(folderPath, path)).Replace('\\', '/')))
                .ToList();
            return true;
        }
        catch (Exception ex)
        {
            _shell.StatusMessage = Loc.F("读取文件夹失败: {0}", ex.Message);
            _logger.LogError(ex, "读取文件夹失败: {Path}", folderPath);
            items = new List<SendItem>();
            return false;
        }
    }

    private async Task SendItemsAsync(IReadOnlyList<SendItem> items)
    {
        var target = SelectedDevice;
        if (target is null)
        {
            _shell.StatusMessage = Loc.Get("请先选择目标设备");
            return;
        }

        var peer = SelectedLocalSendPeer;
        if (peer is not null && _localSendHost is not null)
        {
            await RunBatchAsync(async () =>
            {
                _shell.StatusMessage = items.Count == 1
                    ? Loc.F("正在发送: {0}", items[0].DisplayName)
                    : Loc.F("正在发送 {0} 个文件...", items.Count);
                await SendLocalSendItemsAsync(peer, items).ConfigureAwait(true);
            }).ConfigureAwait(true);
            return;
        }

        if (items.Count == 1)
        {
            await RunBatchAsync(async () =>
            {
                var item = items[0];
                _shell.StatusMessage = Loc.F("准备发送文件: {0}", item.DisplayName);
                try
                {
                    var success = await _serviceManager.SendFileAsync(item.Path, target).ConfigureAwait(true);
                    _shell.StatusMessage = success ? Loc.Get("文件发送成功") : Loc.Get("文件发送失败");
                    if (!success)
                    {
                        _logger.LogError("发送文件失败: {Path} 到设备 {Device}", item.Path, target.DeviceName);
                    }
                }
                catch (Exception ex)
                {
                    _shell.StatusMessage = Loc.F("发送文件失败: {0}", ex.Message);
                    _logger.LogError(ex, "发送文件失败: {Path} 到设备 {Device}", item.Path, target.DeviceName);
                }
            }).ConfigureAwait(true);
            return;
        }

        await RunBatchAsync(async () =>
        {
            _shell.StatusMessage = Loc.F("正在发送 {0} 个文件...", items.Count);
            try
            {
                var success = await _serviceManager
                    .SendFilesAsync(items.Select(item => item.Path).ToList(), target, null, Parallelism)
                    .ConfigureAwait(true);
                _shell.StatusMessage = success
                    ? Loc.F("{0} 个文件发送成功", items.Count)
                    : Loc.Get("文件发送失败");
            }
            catch (Exception ex)
            {
                _shell.StatusMessage = Loc.F("发送文件失败: {0}", ex.Message);
                _logger.LogError(ex, "批量发送文件失败");
            }
        }).ConfigureAwait(true);
    }

    /// <summary>
    /// 按设置的同时发送数量把文件并发发往 LocalSend 对端（HTTP v2）。
    /// 每个文件独立完成并更新传输列表，不再经过待发送队列。
    /// </summary>
    private async Task SendLocalSendItemsAsync(LocalSendPeer peer, IReadOnlyList<SendItem> items)
    {
        var parallelism = Parallelism;
        using var gate = new SemaphoreSlim(parallelism, parallelism);
        var sent = 0;
        var failed = 0;
        string? lastError = null;

        async Task SendOneAsync(SendItem item)
        {
            await gate.WaitAsync().ConfigureAwait(true);
            try
            {
                var result = await _localSendHost!
                    .SendFileAsync(peer, item.Path, item.RelativePath)
                    .ConfigureAwait(true);
                if (result.Success)
                {
                    lock (_statsLock)
                    {
                        sent++;
                    }
                }
                else
                {
                    lock (_statsLock)
                    {
                        failed++;
                        lastError = result.Error;
                    }

                    _logger.LogWarning("LocalSend 发送失败: {Path} - {Error}", item.Path, result.Error);
                }
            }
            catch (Exception ex)
            {
                lock (_statsLock)
                {
                    failed++;
                    lastError = ex.Message;
                }

                _logger.LogError(ex, "LocalSend 发送异常: {Path}", item.Path);
            }
            finally
            {
                gate.Release();
            }
        }

        await Task.WhenAll(items.Select(SendOneAsync)).ConfigureAwait(true);

        if (items.Count == 1)
        {
            _shell.StatusMessage = failed == 0
                ? Loc.Get("文件发送成功")
                : string.IsNullOrEmpty(lastError)
                    ? Loc.Get("文件发送失败")
                    : Loc.F("发送失败: {0}", lastError!);
            return;
        }

        _shell.StatusMessage = failed == 0
            ? Loc.F("{0} 个文件发送成功", sent)
            : Loc.F("发送完成：成功 {0} 个，失败 {1} 个", sent, failed);
    }

    private async Task RunBatchAsync(Func<Task> action)
    {
        var isFirst = Interlocked.Increment(ref _activeBatches) == 1;
        if (isFirst)
        {
            await OnSendStartingAsync().ConfigureAwait(true);
        }

        try
        {
            await action().ConfigureAwait(true);
        }
        finally
        {
            if (Interlocked.Decrement(ref _activeBatches) == 0)
            {
                OnSendFinished();
            }
        }
    }

    /// <summary>发送文本（对端收到一条可复制的文本消息，不落盘）。</summary>
    protected async Task SendTextWithBatchAsync(string text)
    {
        await RunBatchAsync(() => SendTextCoreAsync(text)).ConfigureAwait(true);
    }

    private async Task SendTextFromDialogAsync()
    {
        if (SelectedDevice is not { } target)
        {
            _shell.StatusMessage = Loc.Get("请先选择目标设备");
            return;
        }

        var text = await ShowSendTextDialogAsync(target.DeviceName);
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        await SendTextWithBatchAsync(text).ConfigureAwait(true);
    }

    /// <summary>
    /// 发送系统剪贴板：优先文件 → 图片（截图转 PNG）→ 文本兜底（作为文本消息）。
    /// </summary>
    public async Task SendClipboardAsync()
    {
        if (SelectedDevice is null)
        {
            _shell.StatusMessage = Loc.Get("请先选择目标设备");
            return;
        }

        try
        {
            var content = await _clipboardService.ReadAsync().ConfigureAwait(true);
            if (content is null)
            {
                _shell.StatusMessage = Loc.Get("剪贴板不可用");
                return;
            }

            switch (content.Kind)
            {
                case ClipboardContentKind.Files:
                    _shell.StatusMessage = Loc.F("剪贴板中有 {0} 个文件，正在发送...", content.FilePaths.Count);
                    await SendPathsAsync(content.FilePaths).ConfigureAwait(true);
                    return;

                case ClipboardContentKind.Image when content.ImagePath is { } imagePath:
                    try
                    {
                        _shell.StatusMessage = Loc.Get("正在发送剪贴板图片...");
                        await SendPathsAsync(new[] { imagePath }).ConfigureAwait(true);
                    }
                    finally
                    {
                        TryDeleteQuietly(imagePath);
                    }
                    return;

                case ClipboardContentKind.Text when !string.IsNullOrWhiteSpace(content.Text):
                    await SendTextCoreAsync(content.Text).ConfigureAwait(true);
                    return;

                default:
                    _shell.StatusMessage = Loc.Get("剪贴板中没有可发送的内容");
                    return;
            }
        }
        catch (Exception ex)
        {
            _shell.StatusMessage = Loc.F("读取剪贴板失败: {0}", ex.Message);
            _logger.LogWarning(ex, "读取剪贴板失败");
        }
    }

    private static void TryDeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex)
        {
            // 临时文件清理失败不影响发送结果，仅记录调试信息
            System.Diagnostics.Debug.WriteLine($"临时文件清理失败: {path} {ex.Message}");
        }
    }

    /// <summary>
    /// 把文本发给当前选中的设备：LocalSend 走 Preview 信号，自有协议走原生文本消息类型。
    /// </summary>
    protected async Task SendTextCoreAsync(string text)
    {
        var target = SelectedDevice;
        if (target is null)
        {
            return;
        }

        try
        {
            _shell.StatusMessage = Loc.F("正在发送文本（{0} 字符）...", text.Length);
            bool success;
            string? error = null;
            if (SelectedLocalSendPeer is { } localSendPeer && _localSendHost is not null)
            {
                var result = await _localSendHost.SendMessageAsync(localSendPeer, text).ConfigureAwait(true);
                success = result.Success;
                error = result.Error;
            }
            else
            {
                success = await _serviceManager.SendTextMessageAsync(text, target).ConfigureAwait(true);
            }

            _shell.StatusMessage = success
                ? Loc.Get("文本已发送")
                : string.IsNullOrEmpty(error)
                    ? Loc.Get("文本发送失败")
                    : Loc.F("发送失败: {0}", error!);
        }
        catch (Exception ex)
        {
            _shell.StatusMessage = Loc.F("发送文本失败: {0}", ex.Message);
            _logger.LogError(ex, "发送文本失败");
        }
    }

    /// <summary>处理拖拽进来的文件/文件夹（由 MainView 的 DragDrop 事件调用）。</summary>
    public async Task HandleDroppedPathsAsync(IReadOnlyList<string> paths)
    {
        if (paths is null || paths.Count == 0)
        {
            return;
        }

        if (SelectedDevice is null && !TryAutoSelectSingleDevice())
        {
            _shell.StatusMessage = Loc.Get("请先在左侧选择目标设备，再拖入文件");
            return;
        }

        var files = paths.Where(File.Exists).ToList();
        var folders = paths.Where(Directory.Exists).ToList();
        if (files.Count == 0 && folders.Count == 0)
        {
            _shell.StatusMessage = Loc.Get("拖入的内容无法识别");
            return;
        }

        if (files.Count > 0)
        {
            await SendPathsAsync(files).ConfigureAwait(true);
        }

        foreach (var folder in folders)
        {
            await SendFolderPathAsync(folder).ConfigureAwait(true);
        }
    }

    private sealed record SendItem(string Path, string? RelativePath)
    {
        public string DisplayName => RelativePath ?? System.IO.Path.GetFileName(Path);
    }
}