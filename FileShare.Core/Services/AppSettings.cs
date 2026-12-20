using FileShare.Core.Models;

namespace FileShare.Core.Services;


/// <summary>
/// 应用设置。对应 LocalSend 的「设置」页：设备名、设备类型、保存目录、自动接收、加密开关等。
/// <para>所有字段都必须可被 <see cref="System.Text.Json"/> 序列化（AOT 友好，使用源生成上下文）。</para>
/// </summary>
public sealed class AppSettings
{
    /// <summary>默认文件传输端口。</summary>
    /// <remarks>
    /// 不能再用 5237：Windows 上 WSL / Docker / Hyper-V 会把 5228–5327 段登记为
    /// TCP 保留端口（netsh interface ipv4 show excludedportrange），程序 Bind 该段
    /// 会以 SocketException(10013 AccessDenied) 失败，且提示“端口被占用”会误导用户。
    /// 5330 不在常见保留段内，也与 LocalSend(53317)、广播(5236)错开。
    /// </remarks>
    public const int DefaultTransferPort = 5330;

    /// <summary>历史默认端口（仅用于旧配置自动迁移）。</summary>
    public const int LegacyDefaultTransferPort = 5237;

    /// <summary>本机显示名称，默认取计算机名。</summary>
    public string DeviceName { get; set; } = Environment.MachineName;

    /// <summary>本机设备类型（影响对端列表里显示的图标）。</summary>
    public DeviceType DeviceType { get; set; } = DeviceType.Desktop;

    /// <summary>文件传输监听端口。</summary>
    public int TransferPort { get; set; } = DefaultTransferPort;

    /// <summary>是否启用 TLS 加密传输。</summary>
    public bool TlsEnabled { get; set; } = true;

    /// <summary>
    /// 是否自动接收「收藏设备」发来的文件（对应 LocalSend 的 Quick Save）。
    /// </summary>
    public bool AutoAcceptFromFavorites { get; set; }

    /// <summary>
    /// 固定保存目录。为空时按文件类型保存到图片/视频/音乐/文档/下载目录（与 LocalSend 一致）。
    /// </summary>
    public string? SaveDirectory { get; set; }


    /// <summary>收藏（信任）的设备 ID 列表。</summary>
    public List<string> FavoriteDeviceIds { get; set; } = new();

    /// <summary>接收同名文件时的处理策略（默认自动重命名，绝不静默覆盖）。</summary>
    public FileNameConflictPolicy ConflictPolicy { get; set; } = FileNameConflictPolicy.Rename;

    // 纯 UI 设置（Language / MinimizeToTray / CloseToTray）已移到各 UI 层：
    // Desktop 的 DesktopUiPreferences、Mobile 的 UiLanguagePreference，
    // Core 只保留与传输/发现相关的跨平台配置。

    /// <summary>是否启用 mDNS 发现。</summary>
    public bool EnableMdns { get; set; } = true;

    /// <summary>是否启用 UDP 组播发现。</summary>
    public bool EnableMulticast { get; set; } = true;

    /// <summary>是否启用 UDP 广播发现。</summary>
    public bool EnableBroadcast { get; set; } = true;

    /// <summary>组播地址（默认 224.0.0.167，与 LocalSend 一致）。</summary>
    public string MulticastAddress { get; set; } = "224.0.0.167";

    /// <summary>组播端口（默认 53317）。</summary>
    public int MulticastPort { get; set; } = 53317;

    /// <summary>广播端口（默认 5236）。</summary>
    public int BroadcastPort { get; set; } = 5236;

    /// <summary>多文件同时发送的并发数量（1~4，1 表示逐个发送）。</summary>
    public int ParallelTransfers { get; set; } = 1;

    /// <summary>发送限速（KB/s），0 表示不限速。</summary>
    public int UploadLimitKBps { get; set; }

    /// <summary>是否启用「网页分享」（浏览器上传，无需安装 App）。</summary>
    public bool WebShareEnabled { get; set; }

    /// <summary>网页分享端口（默认 8088）。</summary>
    public int WebSharePort { get; set; } = 8088;

    /// <summary>网页分享 PIN（6 位数字；为空时首次启用自动生成）。</summary>
    public string WebSharePin { get; set; } = string.Empty;

    /// <summary>发现用的网段白名单（逗号分隔，支持 CIDR；为空=不限制）。</summary>
    public string NetworkWhitelist { get; set; } = string.Empty;

    /// <summary>发现用的网段黑名单（优先级高于白名单）。</summary>
    public string NetworkBlacklist { get; set; } = string.Empty;

    /// <summary>是否启用「与官方 LocalSend 互通」（本机作为 LocalSend 接收端）。</summary>
    public bool LocalSendEnabled { get; set; }

    /// <summary>LocalSend 官方默认端口。</summary>
    public const int DefaultLocalSendPort = 53317;

    /// <summary>LocalSend 服务端口（官方默认 53317）。</summary>
    public int LocalSendPort { get; set; } = DefaultLocalSendPort;

    /// <summary>LocalSend 接收 PIN（可空，对应官方客户端的 PIN 校验）。</summary>
    public string LocalSendPin { get; set; } = string.Empty;

    /// <summary>是否收藏了指定设备。</summary>
    public bool IsFavorite(string? deviceId)
    {
        return !string.IsNullOrEmpty(deviceId) && FavoriteDeviceIds.Contains(deviceId);
    }

    /// <summary>
    /// 切换收藏状态。
    /// </summary>
    /// <returns>切换后是否为收藏状态。</returns>
    public bool ToggleFavorite(string? deviceId)
    {
        if (string.IsNullOrEmpty(deviceId))
        {
            return false;
        }

        if (FavoriteDeviceIds.Remove(deviceId))
        {
            return false;
        }

        FavoriteDeviceIds.Add(deviceId);
        return true;
    }

    /// <summary>深拷贝（保存时避免读写竞争）。</summary>
    public AppSettings Clone()
    {
        return new AppSettings
        {
            DeviceName = DeviceName,
            DeviceType = DeviceType,
            TransferPort = TransferPort,
            TlsEnabled = TlsEnabled,
            AutoAcceptFromFavorites = AutoAcceptFromFavorites,
            SaveDirectory = SaveDirectory,
            FavoriteDeviceIds = new List<string>(FavoriteDeviceIds),
            ConflictPolicy = ConflictPolicy,
            EnableMdns = EnableMdns,
            EnableMulticast = EnableMulticast,
            EnableBroadcast = EnableBroadcast,
            MulticastAddress = MulticastAddress,
            MulticastPort = MulticastPort,
            BroadcastPort = BroadcastPort,
            ParallelTransfers = ParallelTransfers,
            UploadLimitKBps = UploadLimitKBps,
            WebShareEnabled = WebShareEnabled,
            WebSharePort = WebSharePort,
            WebSharePin = WebSharePin,
            NetworkWhitelist = NetworkWhitelist,
            NetworkBlacklist = NetworkBlacklist,
            LocalSendEnabled = LocalSendEnabled,
            LocalSendPort = LocalSendPort,
            LocalSendPin = LocalSendPin
        };
    }

    /// <summary>修正非法值，保证运行期不会因为脏配置崩溃。</summary>
    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(DeviceName))
        {
            DeviceName = Environment.MachineName;
        }

        DeviceName = DeviceName.Trim();
        if (DeviceName.Length > 64)
        {
            DeviceName = DeviceName[..64];
        }

        if (TransferPort is < 1024 or > 65535)
        {
            TransferPort = DefaultTransferPort;
        }

        if (!Enum.IsDefined(DeviceType))
        {
            DeviceType = DeviceType.Desktop;
        }


        if (FavoriteDeviceIds is null)
        {
            FavoriteDeviceIds = new List<string>();
        }
        else
        {
            FavoriteDeviceIds = FavoriteDeviceIds
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct()
                .ToList();
        }

        SaveDirectory = string.IsNullOrWhiteSpace(SaveDirectory) ? null : SaveDirectory.Trim();

        if (!Enum.IsDefined(ConflictPolicy))
        {
            ConflictPolicy = FileNameConflictPolicy.Rename;
        }

        if (MulticastPort is < 1024 or > 65535)
        {
            MulticastPort = 53317;
        }

        if (BroadcastPort is < 1024 or > 65535)
        {
            BroadcastPort = 5236;
        }

        if (ParallelTransfers is < 1 or > 4)
        {
            ParallelTransfers = 1;
        }

        if (UploadLimitKBps < 0 || UploadLimitKBps > 1_000_000)
        {
            UploadLimitKBps = 0;
        }

        if (WebSharePort is < 1024 or > 65535)
        {
            WebSharePort = 8088;
        }

        WebSharePin = (WebSharePin ?? string.Empty).Trim();
        NetworkWhitelist = (NetworkWhitelist ?? string.Empty).Trim();
        NetworkBlacklist = (NetworkBlacklist ?? string.Empty).Trim();

        if (NetworkWhitelist.Length > 512)
        {
            NetworkWhitelist = NetworkWhitelist[..512];
        }

        if (NetworkBlacklist.Length > 512)
        {
            NetworkBlacklist = NetworkBlacklist[..512];
        }

        if (LocalSendPort is < 1024 or > 65535)
        {
            LocalSendPort = DefaultLocalSendPort;
        }

        LocalSendPin = (LocalSendPin ?? string.Empty).Trim();

        if (!System.Net.IPAddress.TryParse(MulticastAddress, out var multicast) ||
            multicast.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
        {
            MulticastAddress = "224.0.0.167";
        }
    }
}
