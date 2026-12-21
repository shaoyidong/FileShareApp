using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace FileShare.Core.Network;

/// <summary>
/// 本地网卡地址工具：用于跳过本机地址、推荐扫描网段、以及多网卡环境下的地址选择。
/// </summary>
public static class LocalNetworkHelper
{
    // GetAllNetworkInterfaces 在 Windows 上是同步且内部串行化的重调用（实测单次约 124ms）。
    // 网段扫描 64 并发下每 3 秒跨一次缓存过期，若让每个线程各自枚举网卡，实测要 3.6 秒，
    // 会把线程池冻结数秒——表现为扫描时停止按钮点不动、拖窗口卡死。
    // 因此：调用方永远只读缓存（旧值也可用），刷新只允许一个后台任务执行（stale-while-revalidate）。
    private static readonly Lock CacheLock = new();
    private static IReadOnlyList<(IPAddress Address, IPAddress Mask)>? _cachedInterfaces;
    private static IReadOnlyList<IPAddress> _cachedLocalAddresses = Array.Empty<IPAddress>();
    private static long _cachedAtTicks;
    private static int _refreshRunning;
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(3);

    /// <summary>
    /// 枚举所有「已启用、非回环、非隧道」网卡上的 IPv4 地址与子网掩码。
    /// <para>缓存存在时直接返回；过期时先返回旧值，再由单个后台任务刷新，
    /// 调用方永远不会被同步网卡枚举阻塞（首次调用除外）。</para>
    /// </summary>
    public static IReadOnlyList<(IPAddress Address, IPAddress Mask)> GetIPv4Interfaces()
    {
        IReadOnlyList<(IPAddress Address, IPAddress Mask)>? cached;
        long stamp;
        lock (CacheLock)
        {
            cached = _cachedInterfaces;
            stamp = _cachedAtTicks;
        }

        if (cached is null)
        {
            return RefreshNow();
        }

        if (Environment.TickCount64 - stamp > CacheLifetime.TotalMilliseconds)
        {
            StartBackgroundRefresh();
        }

        return cached;
    }

    /// <summary>首次调用（或缓存被显式清空后）同步取一次值；此后一律由后台刷新。</summary>
    private static IReadOnlyList<(IPAddress Address, IPAddress Mask)> RefreshNow()
    {
        lock (CacheLock)
        {
            if (_cachedInterfaces is not null)
            {
                return _cachedInterfaces;
            }

            Publish(EnumerateIPv4Interfaces());
            return _cachedInterfaces!;
        }
    }

    /// <summary>只起一个刷新任务：并发线程同时发现缓存过期时不会一起进入同步枚举。</summary>
    private static void StartBackgroundRefresh()
    {
        if (Interlocked.Exchange(ref _refreshRunning, 1) != 0)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                var fresh = EnumerateIPv4Interfaces();
                lock (CacheLock)
                {
                    Publish(fresh);
                }
            }
            catch (Exception ex) when (ex is SocketException or NetworkInformationException
                                           or PlatformNotSupportedException or InvalidOperationException
                                           or UnauthorizedAccessException or NotSupportedException)
            {
                // 刷新失败保留旧值；后台任务异常必须吞掉，避免变成 Unobserved
            }
            finally
            {
                Volatile.Write(ref _refreshRunning, 0);
            }
        });
    }

    /// <summary>发布新快照，调用方必须持有 <see cref="CacheLock"/>。</summary>
    private static void Publish(IReadOnlyList<(IPAddress Address, IPAddress Mask)> fresh)
    {
        // 缓存是共享实例，对外只读，避免调用方误改污染后续所有读取
        var snapshot = fresh.ToList().AsReadOnly();
        _cachedInterfaces = snapshot;
        _cachedLocalAddresses = Array.AsReadOnly(snapshot.Select(item => item.Address).Distinct().ToArray());
        _cachedAtTicks = Environment.TickCount64;
    }

    /// <summary>强制刷新缓存：保留旧值并立即触发一次后台刷新（用于感知网卡变化）。</summary>
    public static void InvalidateCache()
    {
        lock (CacheLock)
        {
            _cachedAtTicks = 0;
        }

        StartBackgroundRefresh();
    }

    private static List<(IPAddress Address, IPAddress Mask)> EnumerateIPv4Interfaces()
    {
        var resultRank = new List<(IPAddress Address, IPAddress Mask, int rank)>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up)
            {
                continue;
            }

            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
            {
                continue;
            }

            try
            {
                var props = nic.GetIPProperties();
                // 有网关的网卡更可能是真实的、可达外网的物理网卡，优先选择
                // Android 不支持枚举网关地址，按无网关处理
                bool hasGateway = false;
                try
                {
                    hasGateway = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork);
                }
                catch (PlatformNotSupportedException)
                {
                }

                int rank = hasGateway ? 0 : 1;

                // 蜂窝/移动数据网卡不是局域网接口：它的地址（运营商 10.x/100.x）对端不可达，
                // 即使没有枚举到网关也必须排到 Wi-Fi/以太网之后，否则会把它当作本机地址公告出去。
                if (IsCellularInterface(nic))
                {
                    rank = 2;
                }

                foreach (var unicast in props.UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork)
                    {
                        continue;
                    }

                    if (IPAddress.IsLoopback(unicast.Address))
                    {
                        continue;
                    }

                    var mask = unicast.IPv4Mask;
                    if (mask is null)
                    {
                        continue;
                    }

                    resultRank.Add((unicast.Address, mask, rank));
                }
            }
            catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException or InvalidOperationException or SocketException)
            {
                // 单块网卡枚举失败不影响其它网卡
            }
        }

        return resultRank
            .OrderBy(item => item.rank)
            .Select(item => (item.Address, item.Mask))
            .ToList();
    }

    /// <summary>本机所有 IPv4 地址（复用缓存，避免扫描时每个地址都重新做 LINQ 分配）。</summary>
    public static IReadOnlyList<IPAddress> GetLocalIPv4Addresses()
    {
        GetIPv4Interfaces(); // 保证已初始化，并按需触发后台刷新
        lock (CacheLock)
        {
            return _cachedLocalAddresses;
        }
    }

    /// <summary>判断地址是否属于本机（用于扫描/探测时跳过自身）。</summary>
    public static bool IsLocalAddress(IPAddress address)
    {
        if (IPAddress.IsLoopback(address))
        {
            return true;
        }

        foreach (var local in GetLocalIPv4Addresses())
        {
            if (local.Equals(address))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 获取本机首选 IPv4 地址：优先带网关的物理网卡，其次其它非链路本地地址，
    /// 最后回退到 <see cref="Dns.GetHostEntry(string)"/> 与 127.0.0.1。
    /// </summary>
    /// <remarks>
    /// 设备名/IP 会在启动时写入设备公告，必须稳定；这里复用
    /// <see cref="GetIPv4Interfaces"/> 的缓存，避免多网卡环境下重复枚举造成长时间阻塞。
    /// </remarks>
    public static string GetPreferredIPv4Address()
    {
        var addresses = GetIPv4Interfaces().Select(item => item.Address).ToList();

        var best = addresses.FirstOrDefault(address => !IsLinkLocal(address));
        if (best is not null)
        {
            return best.ToString();
        }

        if (addresses.Count > 0)
        {
            return addresses[0].ToString();
        }

        // 回退：Dns 解析本机名（部分平台 NetworkInterface 枚举不到网卡）
        try
        {
            var host = Dns.GetHostEntry(Dns.GetHostName());
            foreach (var ip in host.AddressList)
            {
                if (ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip))
                {
                    return ip.ToString();
                }
            }
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            // 忽略：下面统一回退到回环地址
        }

        return "127.0.0.1";
    }

    /// <summary>
    /// 粗略判断是否为蜂窝/移动数据网卡。Android 上这类网卡通常命名为
    /// <c>rmnet_data*</c> / <c>ccmni*</c> / <c>pdp*</c>，无法通过它直连局域网设备。
    /// </summary>
    private static bool IsCellularInterface(NetworkInterface nic)
    {
        var name = nic.Name ?? string.Empty;
        return name.StartsWith("rmnet", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("ccmni", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("pdp", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("wwan", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("seth_", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("clat", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>169.254.x.x 是链路本地地址，通常不可达其它设备。</summary>
    private static bool IsLinkLocal(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return bytes.Length == 4 && bytes[0] == 169 && bytes[1] == 254;
    }

    /// <summary>
    /// 根据本机网卡推荐一个扫描网段，例如 <c>192.168.1.0/24</c>。
    /// 优先选择带网关的物理网卡。
    /// </summary>
    public static string? GetSuggestedCidr()
    {
        try
        {
            string? fallback = null;

            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up)
                {
                    continue;
                }

                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                var properties = nic.GetIPProperties();
                bool hasGateway = false;
                try
                {
                    hasGateway = properties.GatewayAddresses
                        .Any(gateway => gateway.Address.AddressFamily == AddressFamily.InterNetwork);
                }
                catch (PlatformNotSupportedException)
                {
                    // Android 等平台不支持枚举网关，按无网关处理
                }

                foreach (var unicast in properties.UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(unicast.Address))
                    {
                        continue;
                    }

                    var mask = unicast.IPv4Mask;
                    if (mask is null)
                    {
                        continue;
                    }

                    var cidr = ToCidr(unicast.Address, mask);
                    if (cidr is null)
                    {
                        continue;
                    }

                    if (hasGateway)
                    {
                        return cidr;
                    }

                    fallback ??= cidr;
                }
            }

            return fallback;
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException or InvalidOperationException or SocketException)
        {
            return null;
        }
    }

    /// <summary>把「地址 + 掩码」换算成 CIDR 形式。</summary>
    public static string? ToCidr(IPAddress address, IPAddress mask)
    {
        var addressBytes = address.GetAddressBytes();
        var maskBytes = mask.GetAddressBytes();

        if (addressBytes.Length != 4 || maskBytes.Length != 4)
        {
            return null;
        }

        var prefix = 0;
        foreach (var b in maskBytes)
        {
            for (var bit = 7; bit >= 0; bit--)
            {
                if ((b & (1 << bit)) != 0)
                {
                    prefix++;
                }
                else
                {
                    bit = -1;
                }
            }
        }

        // 前缀过小意味着要扫描的地址太多，这里直接取 /24 作为保守推荐
        if (prefix is < 20 or > 32)
        {
            prefix = 24;
        }

        var network = new byte[4];
        for (var i = 0; i < 4; i++)
        {
            network[i] = (byte)(addressBytes[i] & maskBytes[i]);
        }

        return $"{new IPAddress(network)}/{prefix}";
    }
}
