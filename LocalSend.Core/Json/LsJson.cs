using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace LocalSend.Core.Json;

/// <summary>
/// LocalSend 协议 JSON 收发的唯一入口（AOT 安全）。
/// <para>
/// 所有类型信息都来自 <see cref="LocalSendJsonContext"/> 的源生成元数据，
/// 不使用 <c>JsonSerializer.Deserialize&lt;T&gt;(json)</c> 这类依赖反射的重载。
/// 需要新增报文类型时，只需在 context 上加一行 <c>[JsonSerializable]</c>。
/// </para>
/// </summary>
public static class LsJson
{
    /// <summary>源生成上下文实例。</summary>
    public static LocalSendJsonContext Context => LocalSendJsonContext.Default;

    /// <summary>
    /// 统一的序列化选项（camelCase / Web 语义，TypeInfoResolver 指向源生成上下文）。
    /// 供自定义 JsonConverter 内部的辅助调用与需要 options 的 API 使用。
    /// </summary>
    public static JsonSerializerOptions Options => LocalSendJsonContext.Default.Options;

    /// <summary>取得编译期类型 T 的源生成元数据；未注册时立即报错，避免 AOT 下运行时才失败。</summary>
    public static JsonTypeInfo<T> Info<T>() =>
        LocalSendJsonContext.Default.GetTypeInfo(typeof(T)) as JsonTypeInfo<T>
        ?? throw new InvalidOperationException(
            $"JSON 类型未在 LocalSendJsonContext 注册: {typeof(T).FullName}");

    /// <summary>按运行时类型取得源生成元数据。</summary>
    public static JsonTypeInfo Info(Type type) =>
        LocalSendJsonContext.Default.GetTypeInfo(type)
        ?? throw new InvalidOperationException($"JSON 类型未在 LocalSendJsonContext 注册: {type.FullName}");

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Info<T>());

    public static byte[] SerializeToUtf8Bytes<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Info<T>());

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize(json, Info<T>());

    public static T? Deserialize<T>(ReadOnlySpan<byte> utf8Json) =>
        JsonSerializer.Deserialize(utf8Json, Info<T>());

    public static object? Deserialize(string json, Type type) =>
        JsonSerializer.Deserialize(json, Info(type));

    public static ValueTask<T?> DeserializeAsync<T>(Stream utf8Json, CancellationToken ct = default) =>
        JsonSerializer.DeserializeAsync(utf8Json, Info<T>(), ct);
}
