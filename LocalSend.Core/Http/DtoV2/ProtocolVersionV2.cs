namespace LocalSend.Core.Http.DtoV2;

/// <summary>
/// 本库实现的 v2 协议版本号，对应 Rust 端 <c>PROTOCOL_VERSION_V2</c>。
/// </summary>
public static class ProtocolVersionV2
{
    /// <summary>本库实现的 v2 协议 major.minor 版本。</summary>
    public const string Version = LocalSendProtocol.ServerVersion;
}
