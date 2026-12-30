using FileShare.Presentation.Services;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using FileShare.Core.Common;
using FileShare.Core.Models;
using FileShare.Core.Services;
using FileShare.LocalSend;
using FileShare.Presentation;
using FileShare.Presentation.Helpers;
using FileShare.Mobile.Localization;
using FileShare.Mobile.Messages;
using FileShare.Mobile.Services;
using Microsoft.Extensions.Logging;
using FileShare.Presentation.ViewModels;

namespace FileShare.Mobile.ViewModels;

/// <summary>
/// 首页传输列表：接受/拒绝/取消/移除、文本消息读取与 LocalSend 状态同步。
/// 集合维护、进度/完成状态更新与事件订阅由 <see cref="TransferListViewModelBase"/> 统一处理。
/// </summary>
public class TransferListViewModel : TransferListViewModelBase
{
    private readonly IAlertService _alertService;
    private readonly IFileTransferForegroundService _foregroundService;
    private readonly IAppSettingsService _settingsService;
    private readonly DeviceListViewModel _deviceList;
    private readonly ILocalSendInteropHost? _localSendHost;

    /// <summary>是否有传输任务。</summary>
    public bool HasTransfers => TransferTasks.Count > 0;

    /// <summary>进行中的任务数量文案。</summary>
    public string TransferCountText
    {
        get
        {
            var active = TransferTasks.Count(t => t.Status is TransferStatus.Pending or TransferStatus.Transferring);
            return active > 0
                ? L.F("{0} 个进行中", active)
                : L.F("{0} 条记录", TransferTasks.Count);
        }
    }

    public ICommand CancelTransferCommand { get; }
    public ICommand AcceptTransferCommand { get; }
    public ICommand RejectTransferCommand { get; }
    public ICommand RemoveTransferCommand { get; }
    public ICommand CopyMessageCommand { get; }

    public TransferListViewModel(
        IFileShareServiceManager serviceManager,
        IAlertService alertService,
        IFileTransferForegroundService foregroundService,
        IAppSettingsService settingsService,
        DeviceListViewModel deviceList,
        IMobileShellContext shell,
        UiThreadDispatcher uiDispatcher,
        string localDeviceId,
        ILogger<TransferListViewModel> logger,
        ILocalSendInteropHost? localSendHost = null)
        : base(serviceManager, shell, uiDispatcher, localDeviceId, logger)
    {
        _alertService = alertService;
        _foregroundService = foregroundService;
        _settingsService = settingsService;
        _deviceList = deviceList;
        _localSendHost = localSendHost;

        // LocalSend 互通层上报的传输状态 → 首页传输列表。
        // static 处理器 + this 作为 recipient：消息总线只弱引用本对象，处理器不捕获 this。
        WeakReferenceMessenger.Default.Register<LocalSendTransferMessage>(
            this, static (recipient, message) => ((TransferListViewModel)recipient).OnLocalSendTransfer(message.Value));

        CancelTransferCommand = new RelayCommand<FileTransferViewModel>(CancelTransfer);
        AcceptTransferCommand = new AsyncRelayCommand<FileTransferViewModel>(AcceptTransfer);
        RejectTransferCommand = new AsyncRelayCommand<FileTransferViewModel>(RejectTransfer);
        RemoveTransferCommand = new AsyncRelayCommand<FileTransferViewModel>(RemoveTransfer);
        CopyMessageCommand = new AsyncRelayCommand<FileTransferViewModel>(async item => await CopyMessageAsync(item));
    }

    /// <summary>刷新列表相关的派生状态（空状态、数量文案）。</summary>
    protected override void OnTransferListChanged()
    {
        OnPropertyChanged(nameof(HasTransfers));
        OnPropertyChanged(nameof(TransferCountText));
    }

    /// <summary>接收确认框里展示保存目录：固定目录优先，否则说明自动归类的目标分类。</summary>
    private string GetSaveDirectoryHint(string fileName)
    {
        var fixedDirectory = GetFixedSaveDirectory();
        if (!string.IsNullOrWhiteSpace(fixedDirectory))
        {
            return L.F("指定目录（{0}）", fixedDirectory);
        }

        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (FileTypeHelper.IsImageFile(extension))
        {
            return L.Get("图片（Pictures）");
        }

        if (FileTypeHelper.IsVideoFile(extension))
        {
            return L.Get("视频（Movies）");
        }

        if (FileTypeHelper.IsAudioFile(extension))
        {
            return L.Get("音乐（Music）");
        }

        if (FileTypeHelper.IsDocumentFile(extension))
        {
            return L.Get("文档（Documents）");
        }

        return L.Get("下载（Download）");
    }

    /// <summary>
    /// Android 不申请所有文件访问权限：接收先落到应用专属暂存目录，校验完成后由
    /// <see cref="AndroidDirectoryService"/> 通过 MediaStore 发布到公共分类目录，忽略历史遗留的自定义目录。
    /// </summary>
    private string? GetFixedSaveDirectory()
    {
#if ANDROID
        return null;
#else
        return _settingsService.Current.SaveDirectory;
#endif
    }

    /// <summary>LocalSend 互通层上报的传输状态 → 首页传输列表。</summary>
    private void OnLocalSendTransfer(ExternalTransferUpdate update)
    {
        UiDispatcher.Run(() =>
        {
            try
            {
                var viewModel = FindTransfer(update.TransferId);
                if (viewModel is null)
                {
                    // 用户已手动移除的任务不因迟到终态重新出现
                    if (update.Status is TransferStatus.Completed or TransferStatus.Failed or TransferStatus.Cancelled
                        && !update.IsMessage)
                    {
                        return;
                    }

                    viewModel = new FileTransferViewModel
                    {
                        TransferId = update.TransferId,
                        SenderId = update.SenderId,
                        Direction = update.Direction
                    };
                    AddTransfer(viewModel, update.Direction);
                }

                viewModel.FileName = update.FileName;
                viewModel.FileSize = update.FileSize;
                viewModel.TransferredSize = update.TransferredSize;
                viewModel.Status = update.Status;
                viewModel.SavePath = update.SavePath;
                viewModel.IsMessage = update.IsMessage;
                viewModel.MessageText = update.MessageText;
                viewModel.ProgressPercentage = update.FileSize > 0
                    ? Math.Clamp(update.TransferredSize * 100.0 / update.FileSize, 0, 100)
                    : update.Status == TransferStatus.Completed ? 100 : 0;

                Shell.StatusMessage = update.Status switch
                {
                    TransferStatus.Transferring => L.F("正在传输: {0}", update.FileName),
                    TransferStatus.Completed => L.F("传输完成: {0}", update.FileName),
                    TransferStatus.Failed => L.F("传输失败: {0}", update.FileName),
                    TransferStatus.Cancelled => string.IsNullOrEmpty(update.ErrorMessage)
                        ? L.F("传输已取消: {0}", update.FileName)
                        : L.F("传输已取消: {0}（{1}）", update.FileName, update.ErrorMessage),
                    _ => Shell.StatusMessage
                };

                // 发送端在接收确认前取消：明确提示用户（原生 DisplayAlert 无法自动改写，
                // 但该任务已置为已取消，再点接收/拒绝不会生效）
                if (update.Status == TransferStatus.Cancelled
                    && update.Direction == TransferDirection.Receive
                    && string.Equals(update.ErrorMessage, TransferCancelReasons.SenderCancelled, StringComparison.Ordinal))
                {
                    _ = _alertService.DisplayToastAsync(L.F("发送方已取消传输: {0}", update.FileName));
                }

                // 文本消息弹窗由 LocalSendUiBridge.ShowTextMessage 统一处理（含发送者信息），
                // 这里只更新列表，避免同一条消息弹两次。
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "处理 LocalSend 传输状态失败");
            }
        });
    }

    /// <summary>取消一笔传输。</summary>
    private void CancelTransfer(FileTransferViewModel? viewModel)
    {
        if (viewModel?.TransferId is null)
        {
            return;
        }

        try
        {
            OnBeforeCancelTransfer(viewModel.TransferId);
            ServiceManager.CancelTransfer(viewModel.TransferId);
            viewModel.Status = TransferStatus.Cancelled;
            Shell.StatusMessage = L.F("已取消: {0}", viewModel.FileName ?? string.Empty);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "取消传输失败");
        }
    }

    private async Task AcceptTransfer(FileTransferViewModel? viewModel)
    {
        try
        {
            if (viewModel?.TransferId == null || viewModel.Status != TransferStatus.Pending)
            {
                return;
            }

            ServiceManager.HandleTransferRequest(viewModel.TransferId, true, GetFixedSaveDirectory());
            Shell.StatusMessage = L.F("开始接收文件: {0}", viewModel.FileName ?? string.Empty);
            Logger.LogInformation("开始接收文件: {FileName}", viewModel.FileName);
        }
        catch (Exception ex)
        {
            Shell.StatusMessage = L.F("接受传输失败: {0}", ex.Message);
            await _alertService.DisplayToastAsync(ex.Message).ConfigureAwait(false);
            Logger.LogError(ex, "接受传输失败: {FileName}", viewModel?.FileName);
        }
    }

    private async Task RejectTransfer(FileTransferViewModel? viewModel)
    {
        if (viewModel?.TransferId == null || viewModel.Status != TransferStatus.Pending)
        {
            return;
        }

        ServiceManager.HandleTransferRequest(viewModel.TransferId, false);

        await _alertService.DisplayToastAsync(L.Get("拒绝")).ConfigureAwait(false);
        Shell.StatusMessage = L.F("已拒绝文件: {0}", viewModel.FileName ?? string.Empty);
        Logger.LogInformation("已拒绝文件: {FileName}", viewModel.FileName);
    }

    private Task RemoveTransfer(FileTransferViewModel? viewModel) =>
        RemoveTransferAsync(viewModel, () => _alertService.ShowConfirmationAsync(
            L.Get("确认移除"),
            L.Get("正在传输中，确定要移除吗？"),
            MessageBoxIcon.Question));

    /// <summary>把文本消息全文复制到系统剪贴板。</summary>
    private async Task CopyMessageAsync(FileTransferViewModel? item)
    {
        if (item is null || string.IsNullOrEmpty(item.MessageText))
        {
            return;
        }

        try
        {
            await Microsoft.Maui.ApplicationModel.DataTransfer.Clipboard.Default
                .SetTextAsync(item.MessageText).ConfigureAwait(false);
            await _alertService.DisplayToastAsync(L.Get("已复制文本消息")).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "复制文本消息失败");
        }
    }

    /// <summary>处理一条来自自有协议传输服务的请求（含接收确认与文本消息展示）。</summary>
    protected override async Task OnTransferRequestedAsync(FileTransferInfo info)
    {
        try
        {
            // Android 12+ 从后台启动前台服务会抛异常，不能让它打断接收流程
            await _foregroundService.StartServiceAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "启动前台服务失败（接收流程继续）");
        }

        UiDispatcher.Run(async () =>
        {
            var transferViewModel = AddTransfer(info);

            // 文本消息在协议层已免确认完成：显示气泡 + 接收时弹窗，不弹接收确认
            if (info.IsMessage)
            {
                Shell.StatusMessage = info.Direction == TransferDirection.Send
                    ? L.Get("正在发送文本消息...") : L.Get("收到文本消息");

                if (info.Direction == TransferDirection.Receive &&
                    !string.IsNullOrEmpty(info.MessageText))
                {
                    // 发送者名称优先用对端在协议里声明的名称，其次查设备列表，最后回退 ID
                    var senderName = _deviceList.ResolveDeviceName(info.SenderId, info.SenderDeviceName);
                    var copy = await _alertService.ShowConfirmationAsync(
                        L.Get("收到文本消息"),
                        L.F("来自 {0}\n\n{1}", senderName, info.MessageText),
                        MessageBoxIcon.Information,
                        L.Get("复制"),
                        L.Get("关闭"));
                    if (copy)
                    {
                        await Microsoft.Maui.ApplicationModel.DataTransfer.Clipboard.Default
                            .SetTextAsync(info.MessageText!);
                        await _alertService.DisplayToastAsync(L.Get("已复制文本消息"));
                    }
                }
                return;
            }

            // 根据发送者ID判断是发送任务还是接收任务
            if (info.SenderId == LocalDeviceId)
            {
                // 发送任务
                Shell.StatusMessage = L.F("正在发送文件: {0}", info.FileName);
                Logger.LogInformation("准备发送文件: {FileName} (ID: {TransferId})", info.FileName, info.TransferId);
            }
            else
            {
                // 接收任务
                Shell.StatusMessage = L.F("收到文件传输请求: {0}", info.FileName);
                Logger.LogInformation("收到文件传输请求: {FileName} (ID: {TransferId})", info.FileName, info.TransferId);

                var senderName = _deviceList.ResolveDeviceName(info.SenderId, info.SenderDeviceName);

                // 原生模态确认框（未固定保存目录时告知会自动归到哪个分类目录）
                var accepted = await _alertService.ShowConfirmationAsync(
                    L.Get("接收文件"),
                    L.F("来自 {0} 的文件\n\n{1}\n{2}\n将保存到：{3}",
                        senderName, info.FileName, transferViewModel.FormattedFileSize,
                        GetSaveDirectoryHint(info.FileName)),
                    MessageBoxIcon.Question,
                    L.Get("接收"), L.Get("拒绝")).ConfigureAwait(true);

                if (accepted)
                {
                    await AcceptTransfer(transferViewModel).ConfigureAwait(true);
                }
                else
                {
                    await RejectTransfer(transferViewModel).ConfigureAwait(true);
                }
            }
        });
    }

    protected override void OnBeforeCancelTransfer(string transferId) => _localSendHost?.CancelTransfer(transferId);

    /// <summary>完成态收尾：没有进行中的任务时停掉前台服务；发送方取消待确认请求时给出明确提示。</summary>
    protected override void OnCompleted(FileTransferInfo info, string? errorMessage)
    {
        StopForegroundServiceIfNoTasksRunning();

        if (info.Direction == TransferDirection.Receive
            && info.Status == TransferStatus.Cancelled
            && string.Equals(errorMessage, TransferCancelReasons.SenderCancelled, StringComparison.Ordinal))
        {
            // 发送方在确认前取消：弹 toast 提示；列表项已置为已取消，
            // 原生确认框无法由代码关闭，但用户之后点接收/拒绝会被状态检查拦下
            _ = _alertService.DisplayToastAsync(L.F("发送方已取消传输: {0}", info.FileName));
        }
    }

    /// <summary>没有进行中的任务时停掉前台服务（发送 / 接收流程收尾共用）。</summary>
    internal void StopForegroundServiceIfNoTasksRunning()
    {
        if (!TransferTasks.Any(t => t.Status == TransferStatus.Pending || t.Status == TransferStatus.Transferring))
        {
            _foregroundService.StopService();
        }
    }

    protected override void Dispose(bool disposing)
    {
        WeakReferenceMessenger.Default.Unregister<LocalSendTransferMessage>(this);
    }
}
