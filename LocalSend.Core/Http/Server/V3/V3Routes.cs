using System.Net;
using System.Text.Json;
using FileShare.Crypto;
using LocalSend.Core.Crypto;
using LocalSend.Core.Http.Dto;
using LocalSend.Core.Http.Server.Common;
using LocalSend.Core.Http.Server.V2;
using LocalSend.Core.Http.State;
using LocalSend.Core.Json;
using LocalSend.Core.Util;
using LruCache = LocalSend.Core.Util.LruCache<string, byte[]>;

namespace LocalSend.Core.Http.Server.V3;

/// <summary>
/// v3 协议的请求处理逻辑，对应 Rust 端 <c>src/http/server/v3.rs</c>。
/// </summary>
/// <remarks>
/// v3 主要在 v2 之上引入了 nonce 交换与签名指纹。
/// 这里只实现 <c>POST /api/localsend/v3/nonce</c> 与 <c>POST /api/localsend/v3/register</c>。
/// </remarks>
public sealed class V3Routes
{
    private readonly Func<ClientInfo> _getInfo;

    /// <summary>从远端收到的 nonce（按设备标识索引）。</summary>
    public LruCache ReceivedNonceMap { get; } = new(200);

    /// <summary>本端生成、期望远端验证的 nonce。</summary>
    public LruCache GeneratedNonceMap { get; } = new(200);

    public SemaphoreSlim ReceivedLock { get; } = new(1, 1);
    public SemaphoreSlim GeneratedLock { get; } = new(1, 1);

    public V3Routes(Func<ClientInfo> getInfo)
    {
        _getInfo = getInfo;
    }

    /// <summary>处理 <c>POST /api/localsend/v3/nonce</c>。</summary>
    public async Task<IHttpResponse> NonceExchangeAsync(
        Stream body, RequestClientInfo clientInfo, CancellationToken ct = default)
    {
        var payload = await ReadJsonAsync<NonceRequest>(body, ct).ConfigureAwait(false);

        byte[] nonce;
        try
        {
            nonce = Base64UrlUtil.Decode(payload.Nonce);
        }
        catch (FormatException)
        {
            throw AppError.BadRequest("Invalid nonce format");
        }
        if (!Nonce.ValidateNonce(nonce))
        {
            throw AppError.BadRequest("Invalid nonce");
        }

        var remoteKey = clientInfo.Identifier();

        await ReceivedLock.WaitAsync(ct).ConfigureAwait(false);
        try { ReceivedNonceMap.Put(remoteKey, nonce); }
        finally { ReceivedLock.Release(); }

        // 为对端生成新的 nonce。
        var newNonce = Nonce.GenerateNonce();
        var newNonceBase64 = Base64UrlUtil.Encode(newNonce);
        await GeneratedLock.WaitAsync(ct).ConfigureAwait(false);
        try { GeneratedNonceMap.Put(remoteKey, newNonce); }
        finally { GeneratedLock.Release(); }

        var response = new NonceResponse { Nonce = newNonceBase64 };
        return new JsonResponse(HttpStatusCode.OK, LsJson.SerializeToUtf8Bytes(response));
    }

    /// <summary>处理 <c>POST /api/localsend/v3/register</c>。</summary>
    public async Task<IHttpResponse> RegisterAsync(
        Stream body, RequestClientInfo clientInfo, CancellationToken ct = default)
    {
        var payload = await ReadJsonAsync<RegisterDto>(body, ct).ConfigureAwait(false);
        var info = _getInfo();

        var response = new RegisterResponseDto
        {
            Alias = info.Alias,
            Version = info.Version,
            DeviceModel = info.DeviceModel,
            DeviceType = info.DeviceType,
            Token = info.Token,
            HasWebInterface = false
        };
        return new JsonResponse(HttpStatusCode.OK, LsJson.SerializeToUtf8Bytes(response));
    }

    /// <summary>从请求体读取 DTO；类型信息来自源生成上下文，AOT 下无反射。</summary>
    private static async Task<T> ReadJsonAsync<T>(Stream body, CancellationToken ct)
    {
        try
        {
            var result = await LsJson.DeserializeAsync<T>(body, ct).ConfigureAwait(false);
            return result ?? throw AppError.BadRequest("Invalid JSON body");
        }
        catch (JsonException)
        {
            throw AppError.BadRequest("Invalid JSON body");
        }
    }
}

/// <summary>RequestClientInfo 上的辅助扩展，对应 Rust 端的同名方法。</summary>
public static class RequestClientInfoExtensions
{
    /// <summary>
    /// 设备标识：TLS 下使用证书公钥 PEM，否则使用 IP 字符串。
    /// 对应 Rust 端 <c>RequestClientInfo::identifier</c>。
    /// </summary>
    public static string Identifier(this RequestClientInfo info)
    {
        if (info.Cert != null)
        {
            try
            {
                return CertVerifier.PublicKeyFromCertDer(info.Cert);
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or InvalidCastException or InvalidOperationException or InvalidDataException or FormatException)
            {
                // 提取公钥失败时退回到 IP（ASN.1 解析异常由 BouncyCastle 以 IOException/ArgumentException 抛出）
            }
        }
        return info.Ip.ToString();
    }
}
