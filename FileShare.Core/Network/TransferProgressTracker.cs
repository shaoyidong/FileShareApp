using System.Collections.Concurrent;
using FileShare.Core.Models;

namespace FileShare.Core.Network;

/// <summary>
/// 传输进度与瞬时速率采样：决定何时向上层抛进度事件，并在有进度时重置传输超时。
/// </summary>
/// <remarks>
/// 从 <see cref="TcpFileTransferService"/> 抽出：进度节流、速率计算与超时续期是同一件事（都要看字节数），
/// 放在一起后收发两个方向的进度上报走同一条路径。
/// </remarks>
internal sealed class TransferProgressTracker
{
    /// <summary>进度变化超过 0.5% 才触发事件，避免大文件把小的数据块刷成海量 UI 更新。</summary>
    private const double ProgressThreshold = 0.5;

    private readonly ConcurrentDictionary<string, double> _lastProgressValues = new();
    private readonly ConcurrentDictionary<string, (DateTime Time, long Bytes)> _lastRateSamples = new();

    /// <summary>
    /// 上报一次进度：更新瞬时速率、按阈值触发回调，并在有进度时重置超时计时。
    /// </summary>
    /// <param name="transfer">正在进行的传输。</param>
    /// <param name="transferredBytes">累计已传输字节数（含断点续传的前缀）。</param>
    /// <param name="onUpdated">进度事件回调；为 <c>null</c> 时只更新数据不通知。</param>
    /// <param name="timeout">重置后允许的无进度时长。</param>
    /// <param name="timeoutCts">需要续期的超时令牌源；为 <c>null</c> 时不续期。</param>
    public void Report(
        FileTransferInfo transfer,
        long transferredBytes,
        Action<FileTransferInfo>? onUpdated,
        TimeSpan timeout,
        CancellationTokenSource? timeoutCts = null)
    {
        transfer.TransferredSize = transferredBytes;

        var now = DateTime.UtcNow;
        if (_lastRateSamples.TryGetValue(transfer.TransferId, out var sample))
        {
            var elapsedSec = (now - sample.Time).TotalSeconds;
            if (elapsedSec > 0)
            {
                transfer.TransferRateBytesPerSec = (long)((transferredBytes - sample.Bytes) / elapsedSec);
            }
        }
        else
        {
            transfer.StartTime = now;
        }

        _lastRateSamples[transfer.TransferId] = (now, transferredBytes);

        double currentProgress = transfer.ProgressPercentage;
        _lastProgressValues.TryGetValue(transfer.TransferId, out double lastProgress);

        if (Math.Abs(currentProgress - lastProgress) >= ProgressThreshold || lastProgress < 0)
        {
            onUpdated?.Invoke(transfer);
            _lastProgressValues[transfer.TransferId] = currentProgress;

            // 只要有进度更新就不触发超时
            timeoutCts?.CancelAfter(timeout);
        }
    }

    /// <summary>清理单次传输的采样，避免字典随传输数增长。</summary>
    public void Remove(string transferId)
    {
        _lastProgressValues.TryRemove(transferId, out _);
        _lastRateSamples.TryRemove(transferId, out _);
    }
}
