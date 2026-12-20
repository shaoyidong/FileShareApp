using FileShare.Core.Models;

namespace FileShare.Core.Network;

/// <summary>
/// 设备发现协调器：在 <see cref="IDeviceDiscoveryService"/> 之上提供「注入设备」与「读取已发现设备」，
/// 供 <see cref="Services.FileShareServiceManager"/> 统一管理自动发现与手动探测的结果。
/// </summary>
public interface IDeviceDiscoveryCoordinator : IDeviceDiscoveryService
{
    /// <summary>把外部探测到的设备（手动直连 / 网段扫描）合并进设备列表。</summary>
    /// <returns>是否为新增设备。</returns>
    bool InjectDevice(DeviceInfo device);

    /// <summary>当前已发现的设备快照（无设备时为 null 或空集合）。</summary>
    IReadOnlyCollection<DeviceInfo>? GetDiscoveredDevices();
}
