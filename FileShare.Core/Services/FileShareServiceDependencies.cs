using FileShare.Core.Network;
using FileShare.Core.Network.Discovery;

namespace FileShare.Core.Services;

/// <summary>
/// <see cref="FileShareServiceManager"/> 的可选协作者集合（依赖注入缝）。
/// <para>
/// 任一成员为 null 时由管理器创建默认实现并负责释放；外部注入的实现由调用方持有生命周期，
/// 管理器不会代为 Dispose。测试时可只替换需要观察/驱动的协作者。
/// </para>
/// </summary>
public sealed class FileShareServiceDependencies
{
    /// <summary>设备发现协调器（默认 <see cref="CompositeDiscoveryService"/>）。</summary>
    public IDeviceDiscoveryCoordinator? Discovery { get; init; }

    /// <summary>文件传输服务（默认 <see cref="TcpFileTransferService"/>）。</summary>
    public IFileTransferService? FileTransfer { get; init; }

    /// <summary>单地址探测服务（默认 <see cref="DeviceProbeService"/>）。</summary>
    public IDeviceProbeService? Probe { get; init; }

    /// <summary>网段扫描器（默认 <see cref="SubnetScanner"/>）。</summary>
    public ISubnetScanner? SubnetScanner { get; init; }
}
