using System.Diagnostics;

namespace FileShare.Core.Network;

/// <summary>
/// 发送方向限速：按「已发送字节 / 目标速率」计算应耗时，落后时等待差额。
/// </summary>
/// <remarks>
/// 从 <see cref="TcpFileTransferService"/> 抽出并真正接入发送循环——
/// 原实现只在构造函数里保存了速率、留了一个未被调用的私有方法，限速实际从未生效。
/// </remarks>
internal sealed class TransferRateLimiter
{
    private readonly int _bytesPerSecond;

    /// <param name="bytesPerSecond">目标速率；小于等于 0 表示不限速。</param>
    public TransferRateLimiter(int bytesPerSecond)
    {
        _bytesPerSecond = bytesPerSecond > 0 ? bytesPerSecond : 0;
    }

    /// <summary>是否启用了限速。</summary>
    public bool IsEnabled => _bytesPerSecond > 0;

    /// <summary>
    /// 在累计发送了 <paramref name="sentBytes"/> 字节后按需等待，使平均速率不超过目标值。
    /// </summary>
    /// <param name="sentBytes">本次传输的累计已发送字节数。</param>
    /// <param name="watch">本次传输的计时器，应在开始写入前启动。</param>
    public async Task ThrottleAsync(long sentBytes, Stopwatch watch, CancellationToken cancellationToken)
    {
        if (_bytesPerSecond == 0)
        {
            return;
        }

        var expectedMs = sentBytes * 1000.0 / _bytesPerSecond;
        var waitMs = expectedMs - watch.Elapsed.TotalMilliseconds;

        if (waitMs > 1)
        {
            // 单次最多等 1 秒，保证取消能及时响应
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(waitMs, 1000)), cancellationToken)
                .ConfigureAwait(false);
        }
    }
}
