using System.Collections.Concurrent;

namespace FileShare.LocalSend;

/// <summary>
/// LocalSend 对端在线表：记录最近一次宣告时间并按 TTL 清理过期设备（从互通宿主拆出，便于单测）。
/// </summary>
public sealed class LocalSendPeerTracker
{
    private readonly ConcurrentDictionary<string, LocalSendPeer> _peers = new();
    private readonly ConcurrentDictionary<string, DateTime> _lastSeenUtc = new();
    private readonly Func<DateTime> _clock;

    public LocalSendPeerTracker(Func<DateTime>? clock = null)
    {
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    /// <summary>当前所有在线对端的快照。</summary>
    public IReadOnlyCollection<LocalSendPeer> All => _peers.Values.ToList();

    /// <summary>记录该 key 最近一次出现的时间。</summary>
    public void Touch(string key) => _lastSeenUtc[key] = _clock();

    /// <summary>该 key 是否已登记。</summary>
    public bool ContainsKey(string key) => _peers.ContainsKey(key);

    /// <summary>登记新对端（不更新时间戳，调用方需先 <see cref="Touch"/>）；返回是否为新增。</summary>
    public bool Add(string key, LocalSendPeer peer) => _peers.TryAdd(key, peer);

    /// <summary>
    /// 移除超过 <paramref name="ttl"/> 未再宣告的对端，返回被移除的对端列表。
    /// </summary>
    public IReadOnlyList<LocalSendPeer> RemoveExpired(TimeSpan ttl)
    {
        var cutoff = _clock().Add(-ttl);
        var removed = new List<LocalSendPeer>();
        foreach (var kvp in _lastSeenUtc)
        {
            if (kvp.Value >= cutoff)
            {
                continue;
            }

            if (_lastSeenUtc.TryRemove(kvp.Key, out _) && _peers.TryRemove(kvp.Key, out var peer))
            {
                removed.Add(peer);
            }
        }

        return removed;
    }

    /// <summary>清空全部对端与时间戳。</summary>
    public void Clear()
    {
        _peers.Clear();
        _lastSeenUtc.Clear();
    }
}
