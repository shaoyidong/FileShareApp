using LocalSend.Core;
using FileShare.Crypto;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using LocalSend.Core.Http.Server.Common;
using LocalSend.Core.Http.Server.V2;
using LocalSend.Core.Http.Server.V3;
using LocalSend.Core.Http.State;

namespace LocalSend.Core.Http.Server;

/// <summary>
/// LocalSend HTTP 服务器，对应 Rust 端 <c>src/http/server/mod.rs</c> 中的
/// <c>start_with_port</c> / <c>serve_connection</c> / <c>handle_request</c>。
/// </summary>
/// <remarks>
/// 基于 <see cref="TcpListener"/> 实现，可绑定 0.0.0.0 而无需管理员权限，
/// 使服务可被局域网内其他设备访问。实际生产环境可换成 Kestrel 以获得
/// 更精细的 mTLS 控制和更好的性能。
/// </remarks>
public sealed class LocalSendServer : IDisposable
{
    /// <summary>同时服务的连接总数上限（与上游 <c>MAX_CONNECTIONS</c> 一致）。</summary>
    internal const int MaxConnections = ConnectionLimiter.DefaultMaxTotal;

    /// <summary>单个对端的连接数上限（与上游 <c>MAX_CONNECTIONS_PER_IP</c> 一致）。</summary>
    internal const int MaxConnectionsPerIp = ConnectionLimiter.DefaultMaxPerIp;

    private const int AcceptBackoffMinMs = 50;
    private const int AcceptBackoffMaxMs = 1000;
    private const int AcceptFailureLimit = 100;
    private const int MaxHeaderBytes = 64 * 1024;

    private static readonly string[] HeaderLineSeparators = { "\r\n" };

    private readonly ConnectionLimiter _connectionLimiter = new(MaxConnections, MaxConnectionsPerIp);

    private readonly ushort _port;
    private readonly TlsConfig? _tls;
    private readonly AppState _state;
    private readonly V2Routes? _v2Routes;
    private readonly V3Routes _v3Routes;

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;

    public LocalSendServer(
        ushort port,
        TlsConfig? tlsConfig,
        ClientInfo info,
        ServerConfigV2? v2Config = null)
    {
        _port = port;
        _tls = tlsConfig;
        _state = new AppState(info, v2Config);
        _v2Routes = _state.V2 != null ? new V2Routes(_state.V2, () => _state.SnapshotInfo()) : null;
        _v3Routes = _state.V3;
    }

    /// <summary>
    /// 暴露内部状态，便于应用程序在收到事件后做交互
    /// （对应 Rust 端 <c>AppState</c> 通过扩展传递的模式）。
    /// </summary>
    public AppState State => _state;

    /// <summary>
    /// 启动 HTTP 服务器，返回可等待的 <see cref="Task"/>（在 <see cref="StopAsync"/> 后完成）。
    /// 对应 Rust 端 <c>start_with_port</c>。
    /// </summary>
    /// <remarks>
    /// 使用 <see cref="TcpListener"/> 绑定 0.0.0.0:{port}，无需管理员权限，
    /// 局域网内其他设备可通过本机 IP 直接访问。
    /// </remarks>
    public async Task StartAsync(CancellationToken externalCancel = default)
    {
        if (_listener != null)
        {
            throw new InvalidOperationException("Server already started");
        }
        _cts = CancellationTokenSource.CreateLinkedTokenSource(externalCancel);

        // TcpListener 绑定 0.0.0.0，无需管理员权限，局域网内其他设备可直接访问
        _listener = new TcpListener(IPAddress.Any, _port);
        _listener.Start();
        LsLog.Trace($"    [服务器] 监听 0.0.0.0:{_port}（局域网可访问）");

        try
        {
            var consecutiveFailures = 0;
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                    consecutiveFailures = 0;
                }
                catch (OperationCanceledException) when (_cts.IsCancellationRequested)
                {
                    break;
                }
                catch (SocketException) when (_cts.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    // 与上游 accept_resilience 一致：瞬时错误立即重试，资源类/未知错误指数退避，
                    // 连续失败超过阈值判定监听器失效，避免异常时 accept 循环空转。
                    consecutiveFailures++;
                    if (consecutiveFailures >= AcceptFailureLimit)
                    {
                        LsLog.Trace($"    [服务器] 接受连接连续失败 {consecutiveFailures} 次，停止监听");
                        break;
                    }

                    if (IsTransientAcceptError(ex))
                    {
                        LsLog.Trace($"    [服务器] 接受连接瞬时错误（第 {consecutiveFailures} 次），立即重试: {ex.Message}");
                        continue;
                    }

                    var delayMs = Math.Min(AcceptBackoffMinMs * (1 << Math.Min(consecutiveFailures - 1, 10)), AcceptBackoffMaxMs);
                    LsLog.Trace($"    [服务器] 接受连接失败（第 {consecutiveFailures} 次），{delayMs}ms 后重试: {ex.Message}");
                    try
                    {
                        await Task.Delay(delayMs, _cts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }

                    continue;
                }

                // 每个连接独立处理，不阻塞 accept 循环。
                // 并发限额与上游 connection_limit 一致：全局 64、单 IP 8（回环只计总数）。
                var remoteIp = (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
                var permit = _connectionLimiter.TryAcquire(remoteIp);
                if (permit is null)
                {
                    LsLog.Trace($"    [服务器] 连接数已达上限（{MaxConnections} / 单 IP {MaxConnectionsPerIp}），拒绝 {remoteIp}");
                    client.Dispose();
                    continue;
                }

                AcceptedSocketConfigurator.ConfigureAccepted(client.Client);

                // 不向 Task.Run 传取消令牌：若令牌已取消，委托不会执行，permit 与 client 将无人释放。
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await HandleTcpClientAsync(client, _cts.Token).ConfigureAwait(false);
                    }
                    finally
                    {
                        permit.Dispose();
                    }
                }, CancellationToken.None);
            }
        }
        finally
        {
            try { _listener.Stop(); }
            catch (Exception ex) when (ex is System.Net.Sockets.SocketException or ObjectDisposedException)
            {
                LsLog.Trace($"    [服务器] 停止监听失败: {ex.Message}");
            }
        }
    }

    /// <summary>停止服务器并释放监听端口。</summary>
    public async Task StopAsync()
    {
        _cts?.Cancel();
        if (_listener != null)
        {
            try { _listener.Stop(); }
            catch (Exception ex) when (ex is System.Net.Sockets.SocketException or ObjectDisposedException)
            {
                LsLog.Trace($"    [服务器] 停止监听失败: {ex.Message}");
            }
        }
        await Task.CompletedTask;
    }

    /// <summary>连接级瞬时错误：对端在 accept 完成前中止/重置，对监听器无影响，可立即重试。</summary>
    internal static bool IsTransientAcceptError(Exception ex) =>
        ex is SocketException
        {
            SocketErrorCode: SocketError.ConnectionAborted
                or SocketError.ConnectionReset
                or SocketError.Interrupted
        };

    public void Dispose()
    {
        _cts?.Dispose();
        _listener?.Server?.Dispose();
    }

    // -----------------------------------------------------------------------
    // HTTP 请求解析与响应写入（替代 HttpListener）
    // -----------------------------------------------------------------------

    private SslStreamCertificateContext? _serverCertificateContext;
    private X509Certificate2? _serverCertificate;

    /// <summary>把 TCP 流包装成要求客户端证书的 TLS 流（mTLS）。</summary>
    /// <returns>升级后的流与客户端证书 DER；TLS 关闭时返回原始流与 <c>null</c>；握手失败返回 <c>null</c>。</returns>
    private async Task<(Stream Stream, byte[]? ClientCertDer)?> CreateTlsStreamAsync(Stream inner, CancellationToken ct)
    {
        try
        {
            if (_tls is null)
            {
                return (inner, null);
            }

            if (_serverCertificateContext is null)
            {
                var (certificate, context) = TlsCertificateLoader.CreateServerContext(_tls.Cert, _tls.PrivateKey);
                _serverCertificate = certificate;
                _serverCertificateContext = context;
            }

            var ssl = new SslStream(inner, leaveInnerStreamOpen: false, userCertificateValidationCallback: ValidateClientCertificate);
            await ssl.AuthenticateAsServerAsync(
                new SslServerAuthenticationOptions
                {
                    ServerCertificateContext = _serverCertificateContext,
                    ClientCertificateRequired = true,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck
                },
                ct).ConfigureAwait(false);

            return (ssl, ssl.RemoteCertificate?.GetRawCertData());
        }
        catch (Exception ex) when (ex is System.Security.Authentication.AuthenticationException or IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
        {
            LsLog.Trace($"    [服务器] TLS 握手失败: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// 客户端证书校验：与上游 <c>CustomClientCertVerifier</c> 一致，信任任何「结构有效且在有效期内」的自签名证书，
    /// 不校验 CA 链（LocalSend 使用自签名证书 + TOFU/公钥固定），但拒绝过期或签名非法的证书。
    /// </summary>
    private static bool ValidateClientCertificate(
        object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors sslPolicyErrors)
    {
        if (certificate is not X509Certificate2 cert2)
        {
            LsLog.Trace("    [服务器] 客户端未提供有效证书，拒绝 TLS 握手");
            return false;
        }

        try
        {
            CertVerifier.VerifyCertFromDer(cert2.RawData, null);
            return true;
        }
        catch (Exception ex)
        {
            // 客户端证书验证边界：任何验证异常都必须拒绝握手，不向对端暴露内部错误细节
            LsLog.Trace($"    [服务器] 客户端证书校验失败: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 处理单个 TCP 连接：解析 HTTP 请求 → 路由分发 → 写 HTTP 响应。
    /// </summary>
    private async Task HandleTcpClientAsync(TcpClient client, CancellationToken ct)
    {
        using var clientScope = client;
        try
        {
            Stream stream = client.GetStream();
            byte[]? clientCertDer = null;

            // TLS（mTLS）：官方 LocalSend 默认 HTTPS，服务端需要证书并要求客户端证书
            if (_tls is not null)
            {
                var tls = await CreateTlsStreamAsync(stream, ct).ConfigureAwait(false);
                if (tls is null)
                {
                    return;
                }

                (stream, clientCertDer) = tls.Value;
            }

            await using var streamScope = stream;

            // 1. 读取 HTTP 请求头（直到 \r\n\r\n；上限 64KB，超出直接关闭连接）
            var (headerData, headerEnd, totalHeaderRead) = await ReadHeadersAsync(stream, ct).ConfigureAwait(false);
            if (headerEnd < 0) return; // 连接关闭、超限或格式错误
            var extraBodyBytes = totalHeaderRead - (headerEnd + 4);

            // 2. 解析请求行和头部
            var headerText = Encoding.ASCII.GetString(headerData, 0, headerEnd);
            var lines = headerText.Split(HeaderLineSeparators, StringSplitOptions.None);
            if (lines.Length == 0 || string.IsNullOrEmpty(lines[0])) return;

            var firstLineParts = lines[0].Split(' ');
            if (firstLineParts.Length < 2) return;
            var method = firstLineParts[0];
            var rawPath = firstLineParts[1];

            // 解析 path 和 query string
            string path, queryString;
            var qIdx = rawPath.IndexOf('?');
            if (qIdx >= 0)
            {
                path = rawPath.Substring(0, qIdx);
                queryString = rawPath.Substring(qIdx + 1);
            }
            else
            {
                path = rawPath;
                queryString = "";
            }
            var query = QueryParser.ParseQuery(queryString);

            // 解析 headers
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < lines.Length; i++)
            {
                var line = lines[i];
                if (string.IsNullOrEmpty(line)) continue;
                var idx = line.IndexOf(':');
                if (idx > 0)
                {
                    headers[line.Substring(0, idx).Trim()] = line.Substring(idx + 1).Trim();
                }
            }

            // 3. 建立请求体流
            // 支持 Content-Length（定长）和 Transfer-Encoding: chunked（分块，HttpClient 流式上传默认用此方式）；
            // 两者都按需流式读取，不再把整个请求体预读到内存数组（避免大文件/恶意 Content-Length 造成 OOM）。
            Stream body = Stream.Null;
            var hasContentLength = headers.TryGetValue("Content-Length", out var clStr);
            var isChunked = headers.TryGetValue("Transfer-Encoding", out var te)
                && te.Contains("chunked", StringComparison.OrdinalIgnoreCase);
            if (hasContentLength && isChunked)
            {
                // 同时出现两种长度语义属于请求走私风险，按 RFC 7230 拒绝
                await WriteTcpResponseAsync(stream, new EmptyResponse(HttpStatusCode.BadRequest), ct).ConfigureAwait(false);
                return;
            }

            if (hasContentLength)
            {
                if (!long.TryParse(clStr, NumberStyles.None, CultureInfo.InvariantCulture, out var contentLength))
                {
                    await WriteTcpResponseAsync(stream, new EmptyResponse(HttpStatusCode.BadRequest), ct).ConfigureAwait(false);
                    return;
                }

                if (contentLength > 0)
                {
                    body = new ContentLengthBodyStream(stream, headerData, headerEnd + 4, extraBodyBytes, contentLength);
                }
            }
            else if (isChunked)
            {
                body = new ChunkedBodyStream(stream, headerData, headerEnd + 4, extraBodyBytes);
            }

            var clientInfo = new RequestClientInfo
            {
                Ip = (client.Client.RemoteEndPoint as IPEndPoint)?.Address ?? IPAddress.None,
                Cert = clientCertDer,
                ClientSocket = client.Client
            };

            // 4. 路由分发
            IHttpResponse response;
            try
            {
                response = await DispatchAsync(method, path, query, body, headers, clientInfo, ct).ConfigureAwait(false);
            }
            catch (AppError ae)
            {
                response = new BytesResponse("application/json", ae.ToJsonResponseBytes(), ae.Status);
            }
            catch (OperationCanceledException)
            {
                // 路由等待确认期间发送端取消 / 服务停止：连接已不可用，不再写响应
                return;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[服务器] 处理请求异常: {ex}");
                response = new EmptyResponse(HttpStatusCode.InternalServerError);
            }
            finally
            {
                if (body != Stream.Null) body.Dispose();
            }

            // 5. 写 HTTP 响应
            await WriteTcpResponseAsync(stream, response, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[服务器] 连接处理异常: {ex}");
        }
    }

    /// <summary>
    /// 从网络流读取 HTTP 请求头，直到遇到 \r\n\r\n。
    /// 返回 (缓冲区, 头部结束位置, 已读取总字节数)；头部超过 <see cref="MaxHeaderBytes"/> 或连接关闭时 headerEnd = -1。
    /// 单次分配定长缓冲区并增量扫描，避免旧实现反复 ToArray 的 O(n²) 拷贝。
    /// </summary>
    private static async Task<(byte[] Data, int HeaderEnd, int TotalRead)> ReadHeadersAsync(
        Stream stream, CancellationToken ct)
    {
        var buffer = new byte[MaxHeaderBytes];
        var total = 0;
        while (total < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct).ConfigureAwait(false);
            if (n == 0)
            {
                return (buffer, -1, total);
            }

            var scanStart = Math.Max(0, total - 3);
            total += n;
            for (var i = scanStart; i <= total - 4; i++)
            {
                if (buffer[i] == 0x0D && buffer[i + 1] == 0x0A
                    && buffer[i + 2] == 0x0D && buffer[i + 3] == 0x0A)
                {
                    return (buffer, i, total);
                }
            }
        }

        return (buffer, -1, total);
    }

    /// <summary>
    /// 将 HTTP 响应写入网络流。
    /// </summary>
    private static async Task WriteTcpResponseAsync(Stream stream, IHttpResponse response, CancellationToken ct)
    {
        var sb = new StringBuilder();
        sb.Append($"HTTP/1.1 {(int)response.Status} {response.Status}\r\n");

        if (response.ContentType != null)
            sb.Append($"Content-Type: {response.ContentType}\r\n");

        foreach (var (k, v) in response.ExtraHeaders)
            sb.Append($"{k}: {v}\r\n");

        var headerBytes = Encoding.ASCII.GetBytes(sb.ToString());

        var sb2 = new StringBuilder();
        if (response.Body != null && response.Body.Length > 0)
        {
            sb2.Append($"Content-Length: {response.Body.Length}\r\n");
            sb2.Append("Connection: close\r\n\r\n");
            await stream.WriteAsync(headerBytes, ct);
            await stream.WriteAsync(Encoding.ASCII.GetBytes(sb2.ToString()), ct);
            await stream.WriteAsync(response.Body, ct);
        }
        else
        {
            sb2.Append("Content-Length: 0\r\n");
            sb2.Append("Connection: close\r\n\r\n");
            await stream.WriteAsync(headerBytes, ct);
            await stream.WriteAsync(Encoding.ASCII.GetBytes(sb2.ToString()), ct);
        }
    }

    // -----------------------------------------------------------------------
    // 路由分发（与原 HttpListener 版本逻辑完全一致）
    // -----------------------------------------------------------------------

    /// <summary>路由分发，对应 Rust 端 match 块。</summary>
    private async Task<IHttpResponse> DispatchAsync(
        string method,
        string path,
        Dictionary<string, string> query,
        Stream body,
        IReadOnlyDictionary<string, string> headers,
        RequestClientInfo clientInfo,
        CancellationToken ct)
    {
        if (method == "POST" && path == LocalSendProtocol.V2Register)
        {
            if (_v2Routes == null) return NotFound();
            return await _v2Routes.RegisterAsync(body, clientInfo, ct).ConfigureAwait(false);
        }
        if (method == "GET" && path == LocalSendProtocol.V2Info)
        {
            if (_v2Routes == null) return NotFound();
            return await _v2Routes.InfoAsync(ct).ConfigureAwait(false);
        }
        if (method == "POST" && path == LocalSendProtocol.V2PrepareUpload)
        {
            if (_v2Routes == null) return NotFound();
            return await _v2Routes.PrepareUploadAsync(body, query, clientInfo, ct).ConfigureAwait(false);
        }
        if (method == "POST" && path == LocalSendProtocol.V2Upload)
        {
            if (_v2Routes == null) return NotFound();
            return await _v2Routes.UploadAsync(body, query, clientInfo, ct).ConfigureAwait(false);
        }
        if (method == "POST" && path == LocalSendProtocol.V2Cancel)
        {
            if (_v2Routes == null) return NotFound();
            return await _v2Routes.CancelAsync(query, clientInfo, ct).ConfigureAwait(false);
        }

        if (method == "POST" && path == LocalSendProtocol.V3Nonce)
        {
            return await _v3Routes.NonceExchangeAsync(body, clientInfo, ct).ConfigureAwait(false);
        }
        if (method == "POST" && path == LocalSendProtocol.V3Register)
        {
            return await _v3Routes.RegisterAsync(body, clientInfo, ct).ConfigureAwait(false);
        }

        return NotFound();
    }

    private static EmptyResponse NotFound() => new EmptyResponse(HttpStatusCode.NotFound);
}

/// <summary>纯文本响应。</summary>
internal sealed class TextResponse : IHttpResponse
{
    public HttpStatusCode Status { get; } = HttpStatusCode.OK;
    public string? ContentType { get; }
    public byte[]? Body { get; }
    public IReadOnlyList<(string Key, string Value)> ExtraHeaders { get; } = Array.Empty<(string, string)>();
    public TextResponse(string contentType, string content)
    {
        ContentType = contentType;
        Body = Encoding.UTF8.GetBytes(content);
    }
}

/// <summary>原始字节响应。</summary>
internal sealed class BytesResponse : IHttpResponse
{
    public HttpStatusCode Status { get; }
    public string? ContentType { get; }
    public byte[]? Body { get; }
    public IReadOnlyList<(string Key, string Value)> ExtraHeaders { get; } = Array.Empty<(string, string)>();
    public BytesResponse(string contentType, byte[] body) : this(contentType, body, HttpStatusCode.OK) { }
    public BytesResponse(string contentType, byte[] body, HttpStatusCode status)
    {
        ContentType = contentType;
        Body = body;
        Status = status;
    }
}
