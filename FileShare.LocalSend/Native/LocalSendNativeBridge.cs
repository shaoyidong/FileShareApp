using System.Runtime.InteropServices;

namespace FileShare.LocalSend.Native;

/// <summary>
/// Rust 适配 crate（<c>native/localsend-ffi</c>）的 C# 桥接（桌面端最小 PoC）。
/// <para>
/// 用 NativeAOT 友好的 <c>[LibraryImport]</c>（源生成封送）调用上游 localsend Rust core 暴露的 C ABI，
/// 验证「直接复用上游实现」路线；当前未接入 <see cref="LocalSendInteropHost"/> 默认路径。
/// 原生库不存在时所有 <c>Try*</c> 方法安全返回 <c>false</c> / <c>null</c>，不会影响应用与 AOT 发布。
/// </para>
/// </summary>
public static partial class LocalSendNativeBridge
{
    /// <summary>C# 侧期望的 C ABI 版本，对应 Rust 端 <c>ABI_VERSION</c>。</summary>
    public const uint ExpectedAbiVersion = 1;

    private const string LibraryName = "localsend_ffi";

    /// <summary>
    /// 探测原生库是否可用并返回 ABI 版本。仅当版本与 <see cref="ExpectedAbiVersion"/> 一致时返回 true。
    /// </summary>
    public static bool TryGetAbiVersion(out uint abiVersion)
    {
        try
        {
            abiVersion = AbiVersion();
            return abiVersion == ExpectedAbiVersion;
        }
        catch (Exception ex) when (IsNativeUnavailable(ex))
        {
            abiVersion = 0;
            return false;
        }
    }

    /// <summary>
    /// 调用上游 <c>localsend::http::dto_v2::RegisterDtoV2</c> 序列化一条 v2 注册报文（UTF-8 JSON）。
    /// 原生库缺失 / 调用失败时返回 null。
    /// </summary>
    /// <param name="alias">设备显示名。</param>
    /// <param name="port">监听端口。</param>
    /// <param name="fingerprint">设备指纹。</param>
    /// <param name="https">是否使用 HTTPS。</param>
    public static string? TrySerializeRegisterMessage(
        string alias,
        ushort port,
        string fingerprint,
        bool https = true)
    {
        ArgumentNullException.ThrowIfNull(alias);
        ArgumentNullException.ThrowIfNull(fingerprint);

        try
        {
            var pointer = SerializeRegister(alias, port, fingerprint, https ? (byte)1 : (byte)0);
            if (pointer == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                return Marshal.PtrToStringUTF8(pointer);
            }
            finally
            {
                FreeString(pointer);
            }
        }
        catch (Exception ex) when (IsNativeUnavailable(ex))
        {
            return null;
        }
    }

    private static bool IsNativeUnavailable(Exception ex) =>
        ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException;

    [LibraryImport(LibraryName, EntryPoint = "ls_ffi_abi_version")]
    private static partial uint AbiVersion();

    [LibraryImport(LibraryName, EntryPoint = "ls_ffi_serialize_register", StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr SerializeRegister(string alias, ushort port, string fingerprint, byte https);

    [LibraryImport(LibraryName, EntryPoint = "ls_ffi_free_string")]
    private static partial void FreeString(IntPtr pointer);
}
