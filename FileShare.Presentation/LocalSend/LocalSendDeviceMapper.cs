using FileShare.Core.Models;
using FileShare.LocalSend;

using CoreDeviceType = FileShare.Core.Models.DeviceType;

namespace FileShare.Presentation.LocalSend;

/// <summary>
/// LocalSend 对端与 FileShare 设备模型之间的映射与去重规则（桌面端与移动端共用）。
/// 只使用 FileShare.LocalSend 暴露的桥接属性，不直接依赖 LocalSend.Core。
/// </summary>
public static class LocalSendDeviceMapper
{
    /// <summary>LocalSend 设备 ID 的固定前缀，用于与 FileShare 协议设备区分。</summary>
    public const string DeviceIdPrefix = LocalSendDefaults.DeviceIdPrefix;

    /// <summary>判断设备 ID 是否属于 LocalSend 对端。</summary>
    public static bool IsLocalSendDeviceId(string? deviceId) =>
        !string.IsNullOrEmpty(deviceId) && deviceId.StartsWith(DeviceIdPrefix, StringComparison.Ordinal);

    /// <summary>比较两个设备 IP 是否相同（用于同一设备双协议去重）。</summary>
    public static bool SameIp(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 把 LocalSend 对端投影为设备信息。
    /// </summary>
    /// <param name="peer">LocalSend 对端。</param>
    /// <param name="aliasFallback">别名为空时的兜底显示名（不传则保留空别名）。</param>
    public static DeviceInfo ToDeviceInfo(LocalSendPeer peer, string? aliasFallback = null)
    {
        ArgumentNullException.ThrowIfNull(peer);
        return new DeviceInfo
        {
            DeviceId = peer.DeviceId,
            DeviceName = string.IsNullOrWhiteSpace(peer.Alias) ? aliasFallback ?? peer.Alias : peer.Alias,
            IpAddress = peer.IpAddress,
            Port = peer.Port,
            DeviceType = peer.IsMobileDevice ? CoreDeviceType.Mobile : CoreDeviceType.Desktop,
            SupportsTls = peer.UsesHttps,
            LastSeen = DateTime.Now
        };
    }
}
