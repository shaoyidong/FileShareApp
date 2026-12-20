using FileShare.Core.Crypto;
using FileShare.Core.Models;
using FileShare.Core.Network.Discovery;

namespace FileShare.Core.Services;

/// <summary>
/// <see cref="FileShareServiceManager"/> 的创建参数集合：收敛原先不断增长的构造参数，
/// 并提供从 <see cref="AppSettings"/> 构建的工厂。
/// </summary>
public sealed class FileShareServiceManagerOptions
{
    /// <summary>本机显示名称。</summary>
    public string DeviceName { get; set; } = "FileShare";

    /// <summary>本机设备类型（影响对端设备列表图标）。</summary>
    public DeviceType DeviceType { get; set; } = DeviceType.Desktop;

    /// <summary>文件传输监听端口。</summary>
    public int TransferPort { get; set; } = AppSettings.DefaultTransferPort;

    /// <summary>自动发现配置（为空时使用默认配置）。</summary>
    public DiscoveryOptions? DiscoveryOptions { get; set; }

    /// <summary>是否启用 TLS 加密传输。</summary>
    public bool TlsEnabled { get; set; }

    /// <summary>接收同名文件时的处理策略。</summary>
    public FileNameConflictPolicy ConflictPolicy { get; set; } = FileNameConflictPolicy.Rename;

    /// <summary>发送限速（KB/s），0 表示不限速。</summary>
    public int UploadLimitKBps { get; set; }

    /// <summary>可选的加密管理器实例；为空时使用进程级默认实例。</summary>
    public CryptoManager? CryptoManager { get; set; }

    /// <summary>从应用设置构建创建参数。</summary>
    public static FileShareServiceManagerOptions FromSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new FileShareServiceManagerOptions
        {
            DeviceName = settings.DeviceName,
            DeviceType = settings.DeviceType,
            TransferPort = settings.TransferPort,
            DiscoveryOptions = DiscoveryOptions.FromSettings(settings),
            TlsEnabled = settings.TlsEnabled,
            ConflictPolicy = settings.ConflictPolicy,
            UploadLimitKBps = settings.UploadLimitKBps
        };
    }
}
