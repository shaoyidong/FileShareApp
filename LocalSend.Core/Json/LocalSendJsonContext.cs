using System.Text.Json.Serialization;
using LocalSend.Core.Http.Dto;
using LocalSend.Core.Http.DtoV2;
using LocalSend.Core.Model;

namespace LocalSend.Core.Json;

/// <summary>
/// LocalSend 协议所有网络报文的 JSON 源生成上下文。
/// <para>
/// AOT / TrimMode=full 下反射序列化被禁用，任何 <c>JsonSerializer.Serialize(value)</c>
/// 或 <c>Deserialize&lt;T&gt;(json)</c> 都会在运行时抛出 InvalidOperationException。
/// 因此这里显式注册 HTTP(v2/v3) 与文件 DTO 的全部报文类型，
/// 所有收发统一经 <see cref="LsJson"/> 取得本上下文生成的 <c>JsonTypeInfo</c>。
/// </para>
/// <para>
/// 语义与官方 <c>JsonSerializerDefaults.Web</c> 保持一致：camelCase 命名、
/// 属性名大小写不敏感、忽略 null 字段、允许字符串读取数字。
/// 事件对象（ServerEventV2 等）只在进程内传递，不参与 JSON 收发，
/// 且含有 Channel/TaskCompletionSource 等不可序列化成员，故不注册。
/// </para>
/// <para>
/// 上游 WebRTC / 信令 union 报文未移植（见 docs/LocalSend.Core上游同步映射.md），
/// 因此不再需要同名嵌套类型的 TypeInfoPropertyName 冲突处理。
/// </para>
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    NumberHandling = JsonNumberHandling.AllowReadingFromString,
    GenerationMode = JsonSourceGenerationMode.Default)]
// ---- v1/v3 HTTP DTO ----
[JsonSerializable(typeof(RegisterDto))]
[JsonSerializable(typeof(RegisterResponseDto))]
[JsonSerializable(typeof(PrepareUploadRequestDto))]
[JsonSerializable(typeof(PrepareUploadResponseDto))]
[JsonSerializable(typeof(NonceRequest))]
[JsonSerializable(typeof(NonceResponse))]
[JsonSerializable(typeof(ErrorResponse))]
// ---- v2 HTTP / UDP 组播 DTO ----
[JsonSerializable(typeof(RegisterDtoV2))]
[JsonSerializable(typeof(RegisterResponseDtoV2))]
[JsonSerializable(typeof(PrepareUploadRequestDtoV2))]
[JsonSerializable(typeof(PrepareUploadResponseDtoV2))]
[JsonSerializable(typeof(PrepareDownloadResponseDtoV2))]
[JsonSerializable(typeof(InfoResponseDtoV2))]
[JsonSerializable(typeof(MulticastMessageV2))]
// ---- 通用载荷类型（被上面的 DTO 递归引用，显式注册便于按运行时类型分发）----
[JsonSerializable(typeof(FileDto))]
[JsonSerializable(typeof(List<FileDto>))]
[JsonSerializable(typeof(Dictionary<string, FileDto>))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(List<string>))]
public partial class LocalSendJsonContext : JsonSerializerContext
{
}
