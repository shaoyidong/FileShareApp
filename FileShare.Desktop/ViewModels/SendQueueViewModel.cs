using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Controls.ApplicationLifetimes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileShare.Core.Models;
using FileShare.Core.Services;
using FileShare.Desktop.Services;
using FileShare.LocalSend;
using Microsoft.Extensions.Logging;
using Shyd.Prism.Dialogs;
using Shyd.Prism.Localization;

namespace FileShare.Desktop.ViewModels;

/// <summary>
/// 发送子视图模型：待发送队列、暂停/恢复/取消、文件/文件夹/文本/剪贴板发送。
/// </summary>
public sealed partial class SendQueueViewModel : ObservableObject
{
    private readonly IFileShareServiceManager _serviceManager;
    private readonly IPlatformDialogService _dialogService;
    private readonly IDialogService _dialogs;
    private readonly IClipboardService _clipboardService;
    private readonly IClassicDesktopStyleApplicationLifetime? _appLifetime;
    private readonly ILocalSendInteropHost? _localSendHost;
    private readonly DeviceListViewModel _deviceList;
    private readonly IShellContext _shell;
    private readonly ILogger _logger;

    private TransferQueueControl? _sendQueue;

    [ObservableProperty]
    public partial bool IsSending { get; set; }

    [ObservableProperty]
    public partial bool IsSendPaused { get; set; }

    /// <summary>待发送队列（可重排）。</summary>
    public ObservableCollection<SendQueueItemViewModel> Items { get; } = new();

    /// <summary>队列是否有待发送项。</summary>
    public bool HasQueue => Items.Count > 0;

    /// <summary>队列数量文本。</summary>
    public string QueueCountText => Loc.F("待发送 {0} 项", Items.Count);

    public ICommand SendFileCommand { get; }
    public ICommand SendFilesCommand { get; }
    public ICommand SendFolderCommand { get; }
    public ICommand SendTextCommand { get; }
    public ICommand SendClipboardCommand { get; }
    public ICommand PauseSendCommand { get; }
    public ICommand ResumeSendCommand { get; }
    public ICommand CancelSendCommand { get; }
    public ICommand MoveQueueUpCommand { get; }
    public ICommand MoveQueueDownCommand { get; }
    public ICommand RemoveQueueItemCommand { get; }
    public ICommand ClearQueueCommand { get; }

    public SendQueueViewModel(
        IFileShareServiceManager serviceManager,
        IPlatformDialogService dialogService,
        IDialogService dialogs,
        IClipboardService clipboardService,
        IClassicDesktopStyleApplicationLifetime? appLifetime,
        ILocalSendInteropHost? localSendHost,
        DeviceListViewModel deviceList,
        IShellContext shell,
        ILogger<SendQueueViewModel> logger)
    {
        _serviceManager = serviceManager;
        _dialogService = dialogService;
        _dialogs = dialogs;
        _clipboardService = clipboardService;
        _appLifetime = appLifetime;
        _localSendHost = localSendHost;
        _deviceList = deviceList;
        _shell = shell;
        _logger = logger;

        Items.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasQueue));
            OnPropertyChanged(nameof(QueueCountText));
        };

        SendFileCommand = new AsyncRelayCommand(async () => await SendFileAsync());
        SendFilesCommand = new AsyncRelayCommand(async () => await SendFilesAsync());
        SendFolderCommand = new AsyncRelayCommand(async () => await SendFolderAsync());
        SendTextCommand = new AsyncRelayCommand(async () => await SendTextAsync());
        SendClipboardCommand = new AsyncRelayCommand(async () => await SendClipboardAsync());
        PauseSendCommand = new RelayCommand(PauseSending);
        ResumeSendCommand = new RelayCommand(ResumeSending);
        CancelSendCommand = new RelayCommand(CancelSending);
        MoveQueueUpCommand = new RelayCommand<SendQueueItemViewModel>(item => MoveQueueItem(item, -1));
        MoveQueueDownCommand = new RelayCommand<SendQueueItemViewModel>(item => MoveQueueItem(item, 1));
        RemoveQueueItemCommand = new RelayCommand<SendQueueItemViewModel>(RemoveQueueItem);
        ClearQueueCommand = new RelayCommand(ClearQueue);
    }

    /// <summary>
    /// 单文件发送（保留旧入口）。
    /// </summary>
    private async Task SendFileAsync()
    {
        if (_deviceList.SelectedDevice is null)
        {
            _shell.StatusMessage = Loc.Get("请先选择目标设备");
            return;
        }

        var target = _deviceList.SelectedDevice;
        var files = await _dialogService.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
        {
            Title = Loc.Get("选择要发送的文件"),
            AllowMultiple = false
        });

        if (files.Count == 0)
        {
            return;
        }

        var filePath = files[0].Path.LocalPath;

        try
        {
            _shell.StatusMessage = Loc.F("准备发送文件: {0}", Path.GetFileName(filePath));
            var success = await _serviceManager.SendFileAsync(filePath, target);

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
    }

    /// <summary>
    /// 多文件发送（对应 LocalSend 的「一次拖入/选择多个文件」）。
    /// </summary>
    private async Task SendFilesAsync()
    {
        if (_deviceList.SelectedDevice is null)
        {
            _shell.StatusMessage = Loc.Get("请先选择目标设备");
            return;
        }

        var files = await _dialogService.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
        {
            Title = Loc.Get("选择要发送的文件（可多选）"),
            AllowMultiple = true
        });

        if (files.Count == 0)
        {
            return;
        }

        var paths = files.Select(file => file.Path.LocalPath).Where(File.Exists).ToList();
        if (paths.Count == 0)
        {
            _shell.StatusMessage = Loc.Get("没有可发送的文件");
            return;
        }

        EnqueueFiles(paths);
        await StartQueueIfIdleAsync();
    }

    /// <summary>
    /// 把文件加入发送队列（文件夹会展开为其中的文件，保留相对路径）。
    /// </summary>
    private void EnqueueFiles(IEnumerable<string> filePaths, string? folderRoot = null, string? folderName = null)
    {
        foreach (var path in filePaths)
        {
            string? relativePath = null;
            if (!string.IsNullOrEmpty(folderRoot) && !string.IsNullOrEmpty(folderName))
            {
                relativePath = Path.Combine(folderName, Path.GetRelativePath(folderRoot, path));
            }

            Items.Add(new SendQueueItemViewModel(path, relativePath));
        }
    }

    private void EnqueueFolder(string folderPath)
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
                return;
            }

            EnqueueFiles(files, folderPath, root.Name);
            _shell.StatusMessage = Loc.F("已加入队列：{0} 个文件", files.Count);
        }
        catch (Exception ex)
        {
            _shell.StatusMessage = Loc.F("读取文件夹失败: {0}", ex.Message);
            _logger.LogError(ex, "读取文件夹失败: {Path}", folderPath);
        }
    }

    private void MoveQueueItem(SendQueueItemViewModel? item, int offset)
    {
        if (item is null)
        {
            return;
        }

        var index = Items.IndexOf(item);
        var target = index + offset;

        if (index < 0 || target < 0 || target >= Items.Count)
        {
            return;
        }

        Items.Move(index, target);
    }

    private void RemoveQueueItem(SendQueueItemViewModel? item)
    {
        if (item is not null)
        {
            Items.Remove(item);
        }
    }

    private void ClearQueue()
    {
        if (IsSending)
        {
            _shell.StatusMessage = Loc.Get("正在发送，请先暂停或取消后再清空队列");
            return;
        }

        Items.Clear();
        _shell.StatusMessage = Loc.Get("已清空发送队列");
    }

    /// <summary>
    /// 按当前队列顺序逐项发送（暂停后可调整顺序，重排立即生效）。
    /// </summary>
    private async Task StartQueueIfIdleAsync()
    {
        if (IsSending || Items.Count == 0)
        {
            return;
        }

        var target = _deviceList.SelectedDevice;
        if (target is null)
        {
            _shell.StatusMessage = Loc.Get("请先选择目标设备，选择后可继续发送队列");
            return;
        }

        var total = Items.Count;
        var index = 0;
        var failed = 0;
        var queue = BeginSendQueue();

        try
        {
            while (Items.Count > 0)
            {
                if (queue.IsCancelled)
                {
                    break;
                }

                var item = Items[0];
                index++;
                _shell.StatusMessage = Loc.F("正在发送 ({0}/{1}): {2}", index, total, item.DisplayName);

                bool success;
                try
                {
                    success = await SendSingleToTargetAsync(item.Path, item.RelativePath, queue, null);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "发送文件失败: {Path}", item.Path);
                    success = false;
                }

                if (!success)
                {
                    failed++;
                }

                Items.Remove(item);
            }

            _shell.StatusMessage = queue.IsCancelled
                ? Loc.Get("已取消发送（剩余项目仍在队列中）")
                : failed == 0
                    ? Loc.F("{0} 个文件发送成功", total)
                    : Loc.F("发送完成：成功 {0} 个，失败 {1} 个", total - failed, failed);
        }
        finally
        {
            EndSendQueue();
        }
    }

    /// <summary>
    /// 开始一批发送：创建队列控制器，返回给 SendFilesAsync / SendFolderAsync。
    /// </summary>
    private TransferQueueControl BeginSendQueue()
    {
        EndSendQueue();

        _sendQueue = new TransferQueueControl();
        IsSending = true;
        IsSendPaused = false;
        return _sendQueue;
    }

    /// <summary>结束一批发送并释放队列控制器。</summary>
    private void EndSendQueue()
    {
        _sendQueue?.Dispose();
        _sendQueue = null;
        IsSending = false;
        IsSendPaused = false;
    }

    private void PauseSending()
    {
        if (_sendQueue is null || _sendQueue.IsPaused)
        {
            return;
        }

        _sendQueue.Pause();
        IsSendPaused = true;
        _shell.StatusMessage = Loc.Get("已暂停：当前文件传完后暂停，点击「继续」恢复");
    }

    private void ResumeSending()
    {
        if (_sendQueue is null || !_sendQueue.IsPaused)
        {
            return;
        }

        _sendQueue.Resume();
        IsSendPaused = false;
        _shell.StatusMessage = Loc.Get("已继续发送");
    }

    private void CancelSending()
    {
        if (_sendQueue is null)
        {
            return;
        }

        _sendQueue.Cancel();
        _shell.StatusMessage = Loc.Get("正在取消发送...");
    }

    /// <summary>
    /// 发送整个文件夹（保留目录结构）。
    /// </summary>
    private async Task SendFolderAsync()
    {
        if (_deviceList.SelectedDevice is null)
        {
            _shell.StatusMessage = Loc.Get("请先选择目标设备");
            return;
        }

        var folders = await _dialogService.OpenFolderPickerAsync(new Avalonia.Platform.Storage.FolderPickerOpenOptions
        {
            Title = Loc.Get("选择要发送的文件夹"),
            AllowMultiple = false
        });

        if (folders.Count == 0)
        {
            return;
        }

        var uri = folders[0].Path;
        var folderPath = uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeFile ? uri.LocalPath : uri.OriginalString;

        EnqueueFolder(folderPath);
        await StartQueueIfIdleAsync();
    }

    /// <summary>
    /// 发送文本（对端收到一条可复制的文本消息，不落盘）。
    /// </summary>
    private async Task SendTextAsync()
    {
        if (_deviceList.SelectedDevice is null)
        {
            _shell.StatusMessage = Loc.Get("请先选择目标设备");
            return;
        }

        var target = _deviceList.SelectedDevice;

        if (_appLifetime?.MainWindow is null)
        {
            _shell.StatusMessage = Loc.Get("当前窗口不可用，无法打开文本编辑框");
            return;
        }

        // 按名称打开（仿 Prism 的 ShowDialog("DialogView")，非泛型；泛型 ShowDialogAsync<TViewModel> 等价）
        var result = await _dialogs.ShowDialogAsync(
            SendTextViewModel.DialogKeys.DialogName,
            new DialogParameters
            {
                [SendTextViewModel.DialogKeys.TargetDeviceName] = target.DeviceName
            });

        result.Parameters.TryGetValue<string>(SendTextViewModel.DialogKeys.Text, out var text);
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        await SendTextCoreAsync(text);
    }

    /// <summary>
    /// 发送系统剪贴板：优先文件 → 图片（截图转 PNG）→ 文本兜底（作为文本消息）。
    /// </summary>
    private async Task SendClipboardAsync()
    {
        if (_deviceList.SelectedDevice is null)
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
                // ① 文件（或文件夹）：走现有批量发送队列
                case ClipboardContentKind.Files:
                    _shell.StatusMessage = Loc.F("剪贴板中有 {0} 个文件，正在发送...", content.FilePaths.Count);
                    await SendPathsAsync(content.FilePaths);
                    return;

                // ② 图片：截图通常在剪贴板里是位图，由服务另存为 PNG 后发送
                case ClipboardContentKind.Image when content.ImagePath is { } imagePath:
                    try
                    {
                        _shell.StatusMessage = Loc.Get("正在发送剪贴板图片...");
                        await SendPathsAsync(new[] { imagePath });
                    }
                    finally
                    {
                        TryDeleteQuietly(imagePath);
                    }
                    return;

                // ③ 文本兜底：作为原生文本消息发送
                case ClipboardContentKind.Text when !string.IsNullOrWhiteSpace(content.Text):
                    await SendTextCoreAsync(content.Text);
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

    /// <summary>把一批本地路径加入发送队列并等待发送完成。</summary>
    private async Task SendPathsAsync(IReadOnlyList<string> paths)
    {
        var existing = paths.Where(File.Exists).ToList();
        if (existing.Count == 0)
        {
            _shell.StatusMessage = Loc.Get("没有可发送的文件");
            return;
        }

        EnqueueFiles(existing);
        await StartQueueIfIdleAsync();
    }

    /// <summary>
    /// 把文本发给当前选中的设备：LocalSend 走 Preview 信号，自有协议走原生文本消息类型。
    /// </summary>
    private async Task SendTextCoreAsync(string text)
    {
        var target = _deviceList.SelectedDevice;
        if (target is null)
        {
            return;
        }

        try
        {
            _shell.StatusMessage = Loc.F("正在发送文本（{0} 字符）...", text.Length);
            bool success;
            string? error = null;
            if (_deviceList.SelectedLocalSendPeer is { } localSendPeer && _localSendHost is not null)
            {
                var result = await _localSendHost.SendMessageAsync(localSendPeer, text);
                success = result.Success;
                error = result.Error;
            }
            else
            {
                success = await _serviceManager.SendTextMessageAsync(text, target);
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

    /// <summary>
    /// 处理拖拽进来的文件/文件夹（由 MainView 的 DragDrop 事件调用）。
    /// </summary>
    internal async Task HandleDroppedPathsAsync(IReadOnlyList<string> paths)
    {
        if (paths is null || paths.Count == 0)
        {
            return;
        }

        // 未选设备但只发现了一台时，自动选中，省一次点击
        if (_deviceList.SelectedDevice is null)
        {
            if (_deviceList.Devices.Count == 1)
            {
                _deviceList.SelectedItem = _deviceList.Devices[0];
            }
            else
            {
                _shell.StatusMessage = Loc.Get("请先在左侧选择目标设备，再拖入文件");
                return;
            }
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
            EnqueueFiles(files);
        }

        foreach (var folder in folders)
        {
            EnqueueFolder(folder);
        }

        await StartQueueIfIdleAsync();
    }

    /// <summary>按设备类型选择发送实现（LocalSend 走 HTTP，自有协议走 TCP）。</summary>
    private async Task<bool> SendSingleToTargetAsync(
        string filePath,
        string? relativePath,
        TransferQueueControl? queue,
        Action<ulong, ulong>? progress)
    {
        var peer = _deviceList.SelectedLocalSendPeer;
        if (peer is not null && _localSendHost is not null)
        {
            var result = await _localSendHost
                .SendFileAsync(peer, filePath, relativePath, progress, queue?.Token ?? CancellationToken.None)
                .ConfigureAwait(true);

            if (!result.Success && !string.IsNullOrEmpty(result.Error))
            {
                _shell.StatusMessage = Loc.F("发送失败: {0}", result.Error!);
            }

            return result.Success;
        }

        var target = _deviceList.SelectedDevice;
        if (target is null)
        {
            return false;
        }

        return await _serviceManager.SendSingleAsync(filePath, target, relativePath, queue).ConfigureAwait(true);
    }

    internal void RefreshLocalization() => OnPropertyChanged(nameof(QueueCountText));
}
