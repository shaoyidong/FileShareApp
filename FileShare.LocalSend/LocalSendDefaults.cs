using LocalSend.Core;

namespace FileShare.LocalSend;

/// <summary>
/// 面向应用层的 LocalSend 桥接常量出口：应用项目只引用 FileShare.LocalSend，
/// 不再直接引用 LocalSend.Core。
/// </summary>
public static class LocalSendDefaults
{
    /// <summary>LocalSend 官方默认 HTTP / 组播端口（53317）。</summary>
    public const int DefaultPort = LocalSendProtocol.DefaultPort;

    /// <summary>互通层在注册 / 组播宣告中声明的协议版本。</summary>
    public const string AnnounceVersion = LocalSendProtocol.AnnounceVersion;

    /// <summary>
    /// LocalSend 对端设备 ID 的统一前缀（<c>localsend:&lt;fingerprint或IP&gt;</c>），
    /// 用于与自有协议设备区分；互通层、界面映射层与测试共用这一处定义。
    /// </summary>
    public const string DeviceIdPrefix = "localsend:";
}
