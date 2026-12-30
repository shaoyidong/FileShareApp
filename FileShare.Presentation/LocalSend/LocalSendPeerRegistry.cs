using FileShare.LocalSend;

namespace FileShare.Presentation.LocalSend;

/// <summary>
/// 已发现 LocalSend 对端的线程安全注册表（桌面端与移动端共用）：
/// 按设备 ID 索引，支持按 IP 查找同机对端（双协议去重时恢复 LocalSend 条目）。
/// </summary>
public sealed class LocalSendPeerRegistry
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, LocalSendPeer> _peers = new(StringComparer.Ordinal);

    /// <summary>当前登记的对端数量。</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _peers.Count;
            }
        }
    }

    /// <summary>登记或更新一个对端。</summary>
    public void Set(LocalSendPeer peer)
    {
        ArgumentNullException.ThrowIfNull(peer);
        lock (_gate)
        {
            _peers[peer.DeviceId] = peer;
        }
    }

    /// <summary>移除指定设备 ID 的对端；返回是否原本存在。</summary>
    public bool Remove(string deviceId)
    {
        if (string.IsNullOrEmpty(deviceId))
        {
            return false;
        }

        lock (_gate)
        {
            return _peers.Remove(deviceId);
        }
    }

    /// <summary>按设备 ID 取对端。</summary>
    public LocalSendPeer? Get(string? deviceId)
    {
        if (string.IsNullOrEmpty(deviceId))
        {
            return null;
        }

        lock (_gate)
        {
            return _peers.TryGetValue(deviceId, out var peer) ? peer : null;
        }
    }

    /// <summary>按 IP 查找同机的 LocalSend 对端（忽略大小写）。</summary>
    public LocalSendPeer? FindByIp(string? ipAddress)
    {
        if (string.IsNullOrWhiteSpace(ipAddress))
        {
            return null;
        }

        lock (_gate)
        {
            foreach (var peer in _peers.Values)
            {
                if (LocalSendDeviceMapper.SameIp(peer.IpAddress, ipAddress))
                {
                    return peer;
                }
            }
        }

        return null;
    }

    /// <summary>当前所有对端的快照。</summary>
    public IReadOnlyCollection<LocalSendPeer> Snapshot()
    {
        lock (_gate)
        {
            return _peers.Values.ToArray();
        }
    }

    /// <summary>清空全部对端。</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _peers.Clear();
        }
    }
}
