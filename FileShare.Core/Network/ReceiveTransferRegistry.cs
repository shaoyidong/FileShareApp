using System.Collections.Concurrent;
using FileShare.Core.Models;

namespace FileShare.Core.Network;

/// <summary>
/// 接收侧一次传输的运行时状态：传输条目、待确认请求、取消令牌、预计算落点与临时文件路径。
/// </summary>
/// <remarks>
/// 从 <see cref="TcpFileTransferService"/> 抽出：这五张表始终同生共死（同一次传输一起建、一起清），
/// 集中到一个注册表后，「请求 → 数据 → 校验」三个阶段拿的是同一份状态，
/// 结束时也不必在四处重复写清理顺序。
/// </remarks>
internal sealed class ReceiveTransferRegistry
{
    private readonly ConcurrentDictionary<string, FileTransferInfo> _transfers = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<bool>> _pendingRequests = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _cancellationTokens = new();
    private readonly ConcurrentDictionary<string, ReceiveTarget> _plannedTargets = new();
    private readonly ConcurrentDictionary<string, string> _partPaths = new();

    #region 传输条目

    public void Add(FileTransferInfo transfer) => _transfers[transfer.TransferId] = transfer;

    public bool TryGet(string transferId, out FileTransferInfo transfer) =>
        _transfers.TryGetValue(transferId, out transfer!);

    /// <summary>仅移除传输条目（请求被拒绝时用，不触碰其他状态）。</summary>
    public void Remove(string transferId) => _transfers.TryRemove(transferId, out _);

    #endregion

    #region 待用户确认的请求

    public void SetPending(string transferId, TaskCompletionSource<bool> completion) =>
        _pendingRequests[transferId] = completion;

    public void RemovePending(string transferId) => _pendingRequests.TryRemove(transferId, out _);

    /// <summary>完成用户选择；返回是否确有待确认的请求（已经超时/取消时返回 false）。</summary>
    public bool TryCompletePending(string transferId, bool accepted)
    {
        if (!_pendingRequests.TryRemove(transferId, out var completion))
        {
            return false;
        }

        completion.TrySetResult(accepted);
        return true;
    }

    public void CancelAllPending()
    {
        foreach (var completion in _pendingRequests.Values)
        {
            completion.TrySetCanceled();
        }

        _pendingRequests.Clear();
    }

    #endregion

    #region 取消令牌

    public void SetCancellation(string transferId, CancellationTokenSource cancellation) =>
        _cancellationTokens[transferId] = cancellation;

    public bool TryGetCancellation(string transferId, out CancellationTokenSource cancellation) =>
        _cancellationTokens.TryGetValue(transferId, out cancellation!);

    /// <summary>移除取消令牌但不释放它（发送侧的令牌由调用方的 <c>using</c> 负责释放）。</summary>
    public void RemoveCancellation(string transferId) => _cancellationTokens.TryRemove(transferId, out _);

    /// <summary>取消单次传输；已释放的令牌视为已取消。</summary>
    public void Cancel(string transferId)
    {
        if (!_cancellationTokens.TryGetValue(transferId, out var cancellation))
        {
            return;
        }

        try
        {
            cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 已释放，忽略
        }
    }

    /// <summary>取消并释放所有传输，用于服务强制停止。</summary>
    public void CancelAll()
    {
        foreach (var cancellation in _cancellationTokens.Values)
        {
            try
            {
                cancellation.Cancel();
                cancellation.Dispose();
            }
            catch (ObjectDisposedException)
            {
                // 已释放，忽略
            }
        }

        Clear();
    }

    #endregion

    #region 落点与临时文件

    /// <summary>缓存请求阶段算好的落点，供数据阶段复用（断点续传要求两阶段指向同一个 .part）。</summary>
    public void PlanTarget(string transferId, ReceiveTarget target) => _plannedTargets[transferId] = target;

    public bool TryTakeTarget(string transferId, out ReceiveTarget target) =>
        _plannedTargets.TryRemove(transferId, out target);

    public void SetPartPath(string transferId, string partPath) => _partPaths[transferId] = partPath;

    public bool TryTakePartPath(string transferId, out string partPath) =>
        _partPaths.TryRemove(transferId, out partPath!);

    #endregion

    /// <summary>
    /// 释放一次传输的全部运行时状态。
    /// </summary>
    /// <returns>尚未提交的 .part 路径；调用方决定删除还是保留供下次续传。</returns>
    public string? Release(string transferId)
    {
        _transfers.TryRemove(transferId, out _);
        _pendingRequests.TryRemove(transferId, out _);
        _plannedTargets.TryRemove(transferId, out _);

        var partPath = _partPaths.TryRemove(transferId, out var path) ? path : null;

        if (_cancellationTokens.TryRemove(transferId, out var cancellation))
        {
            cancellation.Dispose();
        }

        return partPath;
    }

    public void Clear()
    {
        _transfers.Clear();
        _pendingRequests.Clear();
        _plannedTargets.Clear();
        _partPaths.Clear();
        _cancellationTokens.Clear();
    }
}
