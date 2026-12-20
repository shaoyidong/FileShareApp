using LocalSend.Core.Http.DtoV2;

namespace FileShare.LocalSend;

/// <summary>
/// 通过 LocalSend 协议发现的设备（第三方客户端）。
/// <para>
/// 面向应用层额外暴露协议无关的桥接属性（<see cref="UsesHttps"/>、<see cref="IsMobileDevice"/>）
/// 与工厂方法 <see cref="Create"/>，使桌面端 / 移动端 / Presentation 无需引用 LocalSend.Core 的枚举类型。
/// </para>
/// </summary>
public sealed record LocalSendPeer(
    string DeviceId,
    string Alias,
    string IpAddress,
    ushort Port,
    ProtocolTypeV2 Protocol,
    string Fingerprint,
    global::LocalSend.Core.Model.DeviceType DeviceType = global::LocalSend.Core.Model.DeviceType.Desktop)
{
    /// <summary>对端是否使用 HTTPS（mTLS）协议。</summary>
    public bool UsesHttps => Protocol == ProtocolTypeV2.Https;

    /// <summary>对端是否为移动设备（LocalSend 的 Mobile 类型）。</summary>
    public bool IsMobileDevice => DeviceType == global::LocalSend.Core.Model.DeviceType.Mobile;

    /// <summary>
    /// 协议无关的构造工厂：供应用层与测试在不引用 LocalSend.Core 的情况下构造对端。
    /// </summary>
    public static LocalSendPeer Create(
        string deviceId,
        string alias,
        string ipAddress,
        int port,
        bool usesHttps,
        string fingerprint,
        bool isMobileDevice = false) =>
        new(
            deviceId,
            alias,
            ipAddress,
            checked((ushort)port),
            usesHttps ? ProtocolTypeV2.Https : ProtocolTypeV2.Http,
            fingerprint,
            isMobileDevice
                ? global::LocalSend.Core.Model.DeviceType.Mobile
                : global::LocalSend.Core.Model.DeviceType.Desktop);
}

/// <summary>发送结果。</summary>
public sealed record LocalSendSendResult(bool Success, string? Error);
