using System.Net;

namespace LocalSend.Core.Http.Server;

/// <summary>
/// 入站连接并发限额：全局上限 + 单 IP 上限，防止单一主机耗尽连接资源。
/// 对应上游 <c>packages/core/src/http/server/connection_limit.rs</c>。
/// </summary>
/// <remarks>
/// 语义与上游一致：IPv4 映射地址（<c>::ffff:a.b.c.d</c>）归并为同一 IPv4 对端；
/// 回环连接只计入全局上限（测试/本机工具会同时发起大量连接）。
/// </remarks>
internal sealed class ConnectionLimiter
{
    /// <summary>同时服务的连接总数上限（对应上游 <c>MAX_CONNECTIONS</c>）。</summary>
    public const int DefaultMaxTotal = 64;

    /// <summary>单个对端可占用的连接数上限（对应上游 <c>MAX_CONNECTIONS_PER_IP</c>）。</summary>
    public const int DefaultMaxPerIp = 8;

    private readonly int _maxTotal;
    private readonly int _maxPerIp;
    private readonly object _gate = new();
    private readonly Dictionary<IPAddress, int> _perIp = new();
    private int _total;

    public ConnectionLimiter(int maxTotal = DefaultMaxTotal, int maxPerIp = DefaultMaxPerIp)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxTotal);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPerIp);
        _maxTotal = maxTotal;
        _maxPerIp = maxPerIp;
    }

    /// <summary>当前占用名额的连接数（诊断与测试用）。</summary>
    internal int TotalCount
    {
        get
        {
            lock (_gate)
            {
                return _total;
            }
        }
    }

    /// <summary>
    /// 尝试为来自 <paramref name="remoteIp"/> 的连接占用名额；返回 <c>null</c> 表示已超限。
    /// 返回的凭证释放（Dispose）时归还名额。
    /// </summary>
    public ConnectionPermit? TryAcquire(IPAddress? remoteIp)
    {
        var peer = remoteIp is null ? null : Canonicalize(remoteIp);
        if (peer is not null && IPAddress.IsLoopback(peer))
        {
            peer = null;
        }

        lock (_gate)
        {
            if (_total >= _maxTotal)
            {
                return null;
            }

            if (peer is not null)
            {
                _perIp.TryGetValue(peer, out var count);
                if (count >= _maxPerIp)
                {
                    return null;
                }

                _perIp[peer] = count + 1;
            }

            _total++;
            return new ConnectionPermit(this, peer);
        }
    }

    private void Release(IPAddress? peer)
    {
        lock (_gate)
        {
            if (_total > 0)
            {
                _total--;
            }

            if (peer is not null && _perIp.TryGetValue(peer, out var count))
            {
                if (count <= 1)
                {
                    _perIp.Remove(peer);
                }
                else
                {
                    _perIp[peer] = count - 1;
                }
            }
        }
    }

    private static IPAddress Canonicalize(IPAddress ip) =>
        ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;

    internal sealed class ConnectionPermit : IDisposable
    {
        private ConnectionLimiter? _owner;
        private readonly IPAddress? _peer;

        internal ConnectionPermit(ConnectionLimiter owner, IPAddress? peer)
        {
            _owner = owner;
            _peer = peer;
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref _owner, null)?.Release(_peer);
        }
    }
}
