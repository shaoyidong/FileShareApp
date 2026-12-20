using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace FileShare.Core.Network;

/// <summary>
/// 入站连接并发限额：全局上限 + 单 IP 上限，防止单一主机耗尽连接资源。
/// </summary>
/// <remarks>
/// 从 <see cref="TcpFileTransferService"/> 抽出：限额的计数、释放与日志都在这里，
/// 接受连接的循环只需要「拿到名额 / 拿不到就拒绝」这一个判断。
/// </remarks>
internal sealed class ConnectionLimiter : IDisposable
{
    private readonly SemaphoreSlim _globalSlots;
    private readonly ConcurrentDictionary<string, int> _perIpCounts = new();
    private readonly int _maxPerIp;
    private readonly ILogger _logger;

    public ConnectionLimiter(int maxConcurrent, int maxPerIp, ILogger logger)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxConcurrent);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPerIp);
        ArgumentNullException.ThrowIfNull(logger);

        _globalSlots = new SemaphoreSlim(maxConcurrent, maxConcurrent);
        _maxPerIp = maxPerIp;
        _logger = logger;
    }

    /// <summary>
    /// 尝试占用一个连接名额。返回 <c>null</c> 表示已超限，调用方应关闭该连接。
    /// </summary>
    /// <param name="remoteIp">远端 IP；未知时传 <c>null</c>，只受全局上限约束。</param>
    public ConnectionLease? TryAcquire(string? remoteIp)
    {
        if (!_globalSlots.Wait(0))
        {
            return null;
        }

        if (remoteIp is null)
        {
            return new ConnectionLease(this, null);
        }

        if (IncrementIpCount(remoteIp) > _maxPerIp)
        {
            DecrementIpCount(remoteIp);
            _globalSlots.Release();
            _logger.LogWarning("来自 {Ip} 的并发连接超过上限 {Limit}，已拒绝", remoteIp, _maxPerIp);
            return null;
        }

        return new ConnectionLease(this, remoteIp);
    }

    /// <summary>服务强制停止时清空单 IP 计数；全局名额由各连接在释放时归还。</summary>
    public void ResetPerIpCounts() => _perIpCounts.Clear();

    internal void Release(string? remoteIp)
    {
        if (remoteIp is not null)
        {
            DecrementIpCount(remoteIp);
        }

        _globalSlots.Release();
    }

    private int IncrementIpCount(string ip) => _perIpCounts.AddOrUpdate(ip, 1, (_, count) => count + 1);

    private void DecrementIpCount(string ip) => _perIpCounts.AddOrUpdate(ip, 0, (_, count) => count > 0 ? count - 1 : 0);

    public void Dispose() => _globalSlots.Dispose();
}

/// <summary>
/// 一次连接名额的占用凭证：释放即归还，重复释放只生效一次。
/// </summary>
internal sealed class ConnectionLease : IDisposable
{
    private ConnectionLimiter? _owner;
    private readonly string? _remoteIp;

    internal ConnectionLease(ConnectionLimiter owner, string? remoteIp)
    {
        _owner = owner;
        _remoteIp = remoteIp;
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _owner, null)?.Release(_remoteIp);
    }
}
