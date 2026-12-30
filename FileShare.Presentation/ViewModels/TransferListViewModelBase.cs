using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using FileShare.Core.Common;
using FileShare.Core.Models;
using FileShare.Core.Services;
using Microsoft.Extensions.Logging;
using Shyd.Prism.Localization;
using FileShare.Presentation.Abstractions;
using FileShare.Presentation.Helpers;
using Shyd.Prism.Mvvm;

namespace FileShare.Presentation.ViewModels;

/// <summary>
/// 传输列表视图模型的共享基类（桌面端与移动端共用）：
/// 统一维护三份任务集合、订阅传输服务事件、应用进度/完成状态更新与列表增删。
/// <para>
/// 平台差异（确认弹窗、剪贴板、前台服务、收藏自动接收、重试等）留在派生类，
/// 通过 <see cref="OnTransferRequestedAsync"/>、<see cref="OnProgressUpdated"/> 与
/// <see cref="OnCompleted"/> 钩子接入。
/// </para>
/// </summary>
public abstract class TransferListViewModelBase : ViewModelBase, IDisposable
{
    /// <summary>传输服务管理器。</summary>
    protected IFileShareServiceManager ServiceManager { get; }

    /// <summary>外壳状态文本。</summary>
    protected IShellStatusContext Shell { get; }

    /// <summary>UI 线程调度器。</summary>
    protected UiThreadDispatcher UiDispatcher { get; }

    /// <summary>日志。</summary>
    protected ILogger Logger { get; }

    /// <summary>本机设备 ID。</summary>
    protected string LocalDeviceId { get; }

    /// <summary>全部传输任务（新的在前）。</summary>
    public ObservableCollection<FileTransferViewModel> TransferTasks { get; } = new();

    /// <summary>发送方向任务。</summary>
    public ObservableCollection<FileTransferViewModel> SentTransferTasks { get; } = new();

    /// <summary>接收方向任务。</summary>
    public ObservableCollection<FileTransferViewModel> ReceivedTransferTasks { get; } = new();

    protected TransferListViewModelBase(
        IFileShareServiceManager serviceManager,
        IShellStatusContext shell,
        UiThreadDispatcher uiDispatcher,
        string localDeviceId,
        ILogger logger)
    {
        ServiceManager = serviceManager ?? throw new ArgumentNullException(nameof(serviceManager));
        Shell = shell ?? throw new ArgumentNullException(nameof(shell));
        UiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));
        LocalDeviceId = localDeviceId;
        Logger = logger ?? throw new ArgumentNullException(nameof(logger));

        TransferTasks.CollectionChanged += (_, _) => OnTransferListChanged();
        ServiceManager.OnTransferRequestSendAndReceive += HandleTransferRequestEvent;
        ServiceManager.OnTransferProgressUpdated += HandleProgressEvent;
        ServiceManager.OnTransferCompleted += HandleCompletedEvent;
    }

    /// <summary>任务集合变化时刷新派生状态（空状态、数量文案等）。</summary>
    protected virtual void OnTransferListChanged()
    {
    }

    /// <summary>处理一条新的传输请求：各端实现自己的确认/消息弹窗流程。</summary>
    protected abstract Task OnTransferRequestedAsync(FileTransferInfo info);

    private void HandleTransferRequestEvent(FileTransferInfo info) =>
        SafeFireAndForget.Run(
            () => OnTransferRequestedAsync(info),
            ex => Logger.LogError(ex, "处理传输请求失败"));

    /// <summary>由模型创建传输项并插入主列表与方向列表。</summary>
    protected FileTransferViewModel AddTransfer(FileTransferInfo info)
    {
        var viewModel = FileTransferViewModel.FromModel(info);
        AddTransfer(viewModel, info.Direction);
        return viewModel;
    }

    /// <summary>把已有传输项插入主列表与方向列表（同一实例在两个列表各出现一次）。</summary>
    protected void AddTransfer(FileTransferViewModel viewModel, TransferDirection direction)
    {
        TransferTasks.Insert(0, viewModel);
        var directionTasks = direction == TransferDirection.Send ? SentTransferTasks : ReceivedTransferTasks;
        if (!directionTasks.Contains(viewModel))
        {
            directionTasks.Insert(0, viewModel);
        }
    }

    /// <summary>按传输 ID 查找任务。</summary>
    protected FileTransferViewModel? FindTransfer(string? transferId) =>
        transferId is null ? null : TransferTasks.FirstOrDefault(task => task.TransferId == transferId);

    /// <summary>从三份任务列表中移除指定传输项。</summary>
    protected void RemoveTransferFromLists(FileTransferViewModel viewModel)
    {
        TransferTasks.Remove(viewModel);
        SentTransferTasks.Remove(viewModel);
        ReceivedTransferTasks.Remove(viewModel);
    }

    /// <summary>
    /// 移除一条传输：待确认的请求直接拒绝，传输中的需先经平台确认后取消，其余状态直接移出列表。
    /// </summary>
    /// <param name="viewModel">要移除的传输项。</param>
    /// <param name="confirmCancelAsync">传输中时的平台确认回调，返回 true 表示确认取消。</param>
    protected async Task RemoveTransferAsync(
        FileTransferViewModel? viewModel,
        Func<Task<bool>> confirmCancelAsync)
    {
        if (viewModel?.TransferId is null)
        {
            return;
        }

        switch (viewModel.Status)
        {
            case TransferStatus.Pending:
                OnBeforeCancelTransfer(viewModel.TransferId);
                ServiceManager.CancelTransfer(viewModel.TransferId);
                Shell.StatusMessage = Loc.F("已拒绝文件: {0}", viewModel.FileName ?? string.Empty);
                Logger.LogInformation("已拒绝文件: {File}", viewModel.FileName);
                break;
            case TransferStatus.Transferring:
                if (!await confirmCancelAsync())
                {
                    return;
                }

                OnBeforeCancelTransfer(viewModel.TransferId);
                ServiceManager.CancelTransfer(viewModel.TransferId);
                Shell.StatusMessage = Loc.F("已取消传输: {0}", viewModel.FileName ?? string.Empty);
                Logger.LogInformation("已取消文件传输: {File}", viewModel.FileName);
                break;
            case TransferStatus.Completed:
            case TransferStatus.Failed:
            case TransferStatus.Cancelled:
            default:
                break;
        }

        RemoveTransferFromLists(viewModel);
    }

    private void HandleProgressEvent(FileTransferInfo info) =>
        UiDispatcher.Run(() => ApplyProgressUpdate(info));

    /// <summary>更新进度并刷新状态栏文案；找不到对应任务时返回 false。</summary>
    protected bool ApplyProgressUpdate(FileTransferInfo info)
    {
        var viewModel = FindTransfer(info.TransferId);
        if (viewModel is null)
        {
            return false;
        }

        viewModel.Status = info.Status;
        viewModel.FileSize = info.FileSize;
        viewModel.TransferredSize = info.TransferredSize;
        viewModel.ProgressPercentage = info.ProgressPercentage;
        viewModel.SpeedBytesPerSecond = info.TransferRateBytesPerSec;

        Shell.StatusMessage = Loc.F("正在传输: {0} ({1:F1}%)", info.FileName, info.ProgressPercentage);
        OnProgressUpdated(info);
        OnTransferListChanged();
        return true;
    }

    /// <summary>进度更新后的平台附加动作。</summary>
    protected virtual void OnProgressUpdated(FileTransferInfo info)
    {
    }

    private void HandleCompletedEvent(FileTransferInfo info, string? errorMessage) =>
        UiDispatcher.Run(() => ApplyCompletedUpdate(info, errorMessage));

    /// <summary>应用完成态更新 + 统一状态栏文案与日志，再回调平台附加动作。</summary>
    protected void ApplyCompletedUpdate(FileTransferInfo info, string? errorMessage)
    {
        var viewModel = FindTransfer(info.TransferId);
        if (viewModel is not null)
        {
            viewModel.Status = info.Status;
            viewModel.FileSize = info.FileSize;
            viewModel.TransferredSize = info.TransferredSize;
            viewModel.ProgressPercentage = info.ProgressPercentage;
            viewModel.SpeedBytesPerSecond = 0;
        }

        switch (info.Status)
        {
            case TransferStatus.Completed:
                Shell.StatusMessage = Loc.F("文件传输完成: {0}", info.FileName);
                Logger.LogInformation("文件传输完成: {File} ({Id})", info.FileName, info.TransferId);
                break;
            case TransferStatus.Failed:
                Shell.StatusMessage = Loc.F("文件传输失败: {0}", errorMessage ?? string.Empty);
                Logger.LogError("文件传输失败: {File} ({Id}), {Error}", info.FileName, info.TransferId, errorMessage);
                break;
            case TransferStatus.Cancelled:
                Shell.StatusMessage = Loc.F("文件传输取消: {0}", errorMessage ?? string.Empty);
                Logger.LogInformation("文件传输取消: {File} ({Id}), {Error}", info.FileName, info.TransferId, errorMessage);
                break;
            default:
                Shell.StatusMessage = errorMessage ?? string.Empty;
                break;
        }

        OnCompleted(info, errorMessage);
        OnTransferListChanged();
    }

    /// <summary>取消一笔尚在等待确认 / 传输中的任务前调用：供接入外部协议（如 LocalSend）的派生类中止其请求。</summary>
    /// <param name="transferId">将要取消的传输 ID。</param>
    protected virtual void OnBeforeCancelTransfer(string transferId)
    {
    }

    /// <summary>完成态的平台附加动作（桌面完成通知、移动端停止前台服务与取消提示等）。</summary>
    /// <param name="info">完成态传输信息。</param>
    /// <param name="errorMessage">完成事件附带的原因文案（取消 / 失败原因，成功时为 null）。</param>
    protected virtual void OnCompleted(FileTransferInfo info, string? errorMessage)
    {
    }

    public void Dispose()
    {
        ServiceManager.OnTransferRequestSendAndReceive -= HandleTransferRequestEvent;
        ServiceManager.OnTransferProgressUpdated -= HandleProgressEvent;
        ServiceManager.OnTransferCompleted -= HandleCompletedEvent;
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
    }
}
