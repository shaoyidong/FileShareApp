using System.ComponentModel;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using FileShare.Core.Crypto;
using FileShare.Crypto;
using FileShare.Core.Network.Tls;
using Microsoft.Extensions.Logging;

namespace FileShare.Core.Network;

/// <summary>
/// 传输层的 TLS 能力：可选的双向认证、TOFU 指纹校验与首字节探测升级。
/// </summary>
/// <remarks>
/// 从 <see cref="TcpFileTransferService"/> 抽出：证书初始化、握手参数、指纹校验与「TLS 通道失效」判定
/// 是同一条链路，集中在这里后，传输服务只负责「要不要升级、升级失败怎么收尾」。
/// </remarks>
internal sealed class TlsTransferChannel
{
    /// <summary>TLS 记录 ContentType：Handshake（ClientHello 首字节）。</summary>
    private const byte HandshakeContentType = 0x16;

    /// <summary>TLS 主版本号（TLS1.0~1.3 第二字节均为 0x03）。</summary>
    private const byte MajorVersion = 0x03;

    private const int HandshakeTimeoutMs = 15000;

    /// <summary>Windows SChannel：SEC_E_UNKNOWN_CREDENTIALS（0x80090327，处理证书时出错）。</summary>
    private const int SchannelUnknownCredentials = unchecked((int)0x80090327);

    private readonly ILogger _logger;
    private readonly FingerprintStore? _fingerprintStore;
    private readonly X509Certificate2? _localCertificate;
    private readonly SslStreamCertificateContext? _localCertificateContext;

    private TlsTransferChannel(
        bool enabled,
        ILogger logger,
        FingerprintStore? fingerprintStore,
        X509Certificate2? localCertificate,
        SslStreamCertificateContext? localCertificateContext)
    {
        IsEnabled = enabled;
        _logger = logger;
        _fingerprintStore = fingerprintStore;
        _localCertificate = localCertificate;
        _localCertificateContext = localCertificateContext;
    }

    /// <summary>是否成功启用了 TLS。初始化失败会自动降级为 <c>false</c>（裸 TCP）。</summary>
    public bool IsEnabled { get; }

    /// <summary>证书指纹信任库（仅启用 TLS 时非空）。UI 可订阅其中的首次信任 / 指纹不一致事件。</summary>
    public FingerprintStore? FingerprintStore => _fingerprintStore;

    /// <summary>
    /// 创建 TLS 通道：加载或自生成证书，并准备指纹信任库。失败时降级为裸 TCP，不阻断服务启动。
    /// </summary>
    /// <param name="cryptoManager">可选注入的加密管理器；为空时退回进程级默认实例。</param>
    public static TlsTransferChannel Create(bool enabled, ILogger logger, CryptoManager? cryptoManager = null)
    {
        if (!enabled)
        {
            return new TlsTransferChannel(false, logger, null, null, null);
        }

        try
        {
            var manager = cryptoManager ?? CryptoManager.Instance;

            // 指纹信任库与本地证书在构造期就绪，避免每次连接时重复生成/加载
            var fingerprintStore = manager.FingerprintStore;

            // 触发 CryptoManager 初始化：加载或自生成 RSA 自签名证书
            var certificate = manager.GetX509Certificate2();

            // 移动端证书使用临时私钥，部分平台不允许 SslStream 直接用临时私钥做服务端，
            // 统一构建 SslStreamCertificateContext 规避该限制。
            SslStreamCertificateContext? context = null;
            try
            {
                context = SslStreamCertificateContext.Create(certificate!, additionalCertificates: null, offline: true);
            }
            catch (Exception ctxEx) when (ctxEx is System.Security.Cryptography.CryptographicException
                                              or ArgumentException or InvalidOperationException
                                              or NotSupportedException or PlatformNotSupportedException)
            {
                logger.LogDebug(ctxEx, "创建证书上下文失败，将直接使用证书进行握手");
            }

            logger.LogInformation("TLS 加密传输已启用");
            return new TlsTransferChannel(true, logger, fingerprintStore, certificate, context);
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or IOException
                                       or UnauthorizedAccessException or InvalidOperationException
                                       or PlatformNotSupportedException or System.Security.SecurityException
                                       or FormatException)
        {
            // TLS 初始化失败不应阻断文件传输服务启动，降级为裸 TCP
            logger.LogError(ex, "TLS 初始化失败，降级为裸 TCP");
            return new TlsTransferChannel(false, logger, null, null, null);
        }
    }

    /// <summary>
    /// 接收方在连接建立后探测首字节，判断是否为 TLS ClientHello，是则升级到 SslStream，否则保持裸 TCP。
    /// <para>探测策略：读取首字节，若为 0x16（TLS Handshake ContentType）再读一字节确认 0x03（TLS 主版本）。
    /// 双字节匹配才认定 TLS，避免单字节 0x16 与裸 TCP 长度头 LSB 偶然碰撞（如 ~278 字节请求）造成误判。</para>
    /// <para>已读字节通过 <see cref="PrependedStream"/> 回放：TLS 路径下 SslStream 从 PrependedStream 读取完整 ClientHello；
    /// 裸 TCP 路径下后续读取的 4 字节长度头包含回放字节。</para>
    /// </summary>
    /// <returns>(Stream, SslStream?)：升级后的流（SslStream 或回放用的 PrependedStream）与 SslStream 引用（裸 TCP 时为 null）。</returns>
    public async Task<(Stream Stream, SslStream? SslStream)> UpgradeInboundAsync(
        Stream rawStream,
        CancellationToken cancellationToken)
    {
        // 读首字节
        var firstByte = new byte[1];
        int n1 = await rawStream.ReadAsync(firstByte.AsMemory(0, 1), cancellationToken).ConfigureAwait(false);
        if (n1 == 0)
        {
            // 对端立即断开；返回回放空前缀的包装流以保持统一的释放路径
            return (new PrependedStream(rawStream, Array.Empty<byte>()), null);
        }

        if (firstByte[0] != HandshakeContentType)
        {
            // 裸 TCP：回放首字节
            return (new PrependedStream(rawStream, firstByte), null);
        }

        // 首字节为 0x16，读第二字节确认 TLS 版本
        var peek = new byte[2];
        peek[0] = firstByte[0];
        int n2 = await rawStream.ReadAsync(peek.AsMemory(1, 1), cancellationToken).ConfigureAwait(false);
        if (n2 == 0 || peek[1] != MajorVersion)
        {
            // 单字节 0x16 但非 TLS（裸 TCP 请求 LSB 恰为 0x16）：回放已读字节，按裸 TCP 处理
            return (new PrependedStream(rawStream, peek[..(1 + n2)]), null);
        }

        // 确认 TLS ClientHello：升级到 SslStream。
        // 注意：一旦确认是 TLS，握手失败不可降级回裸 TCP（SslStream 可能已消费底层流字节，回放会错位），
        // 故让异常向上传播，由调用方统一捕获并关闭连接。
        var prepended = new PrependedStream(rawStream, peek);
        var ssl = new SslStream(prepended, leaveInnerStreamOpen: false);

        using var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        handshakeCts.CancelAfter(HandshakeTimeoutMs);

        var options = new SslServerAuthenticationOptions
        {
            ServerCertificate = _localCertificate!,
            ServerCertificateContext = _localCertificateContext,
            // 双向认证：要求客户端出示证书；握手期暂不校验（未知对端身份），读出首条请求拿到 SenderId 后做 TOFU。
            // 限定 TLS 1.2：TLS 1.3 下客户端证书在握手后阶段交换，部分平台 RemoteCertificate 读取时序不稳定，影响 TOFU。
            ClientCertificateRequired = true,
            EnabledSslProtocols = SslProtocols.Tls12,
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            RemoteCertificateValidationCallback = (_, _, _, _) => true
        };

        await ssl.AuthenticateAsServerAsync(options, handshakeCts.Token).ConfigureAwait(false);
        _logger.LogInformation("入站连接已升级到 TLS");
        return (ssl, ssl);
    }

    /// <summary>
    /// 发送方在 TCP 连接建立后，若本端与对端均启用 TLS，升级到 SslStream（双向认证 + TOFU 校验对端证书）。
    /// </summary>
    public async Task<Stream> UpgradeOutboundAsync(
        Stream rawStream,
        string remoteDeviceId,
        CancellationToken cancellationToken)
    {
        var ssl = new SslStream(rawStream, leaveInnerStreamOpen: false,
            (_, cert, _, _) => ValidateRemoteCertificate(remoteDeviceId, cert));

        var clientCerts = new X509CertificateCollection { _localCertificate! };

        using var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        handshakeCts.CancelAfter(HandshakeTimeoutMs);

        var options = new SslClientAuthenticationOptions
        {
            TargetHost = remoteDeviceId, // 用于 SNI 与日志，不用于证书校验（自签名证书改用 TOFU）
            ClientCertificates = clientCerts,
            EnabledSslProtocols = SslProtocols.Tls12, // 与服务端一致，避免 TLS 1.3 客户端证书时序问题
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            LocalCertificateSelectionCallback = (_, _, _, _, _) => _localCertificate,
        };

        await ssl.AuthenticateAsClientAsync(options, handshakeCts.Token).ConfigureAwait(false);
        _logger.LogInformation("出站连接已升级到 TLS（目标设备 {DeviceId}）", remoteDeviceId);
        return ssl;
    }

    /// <summary>
    /// 接收方后置 TOFU 校验：握手后从 SslStream.RemoteCertificate 取对端证书，按 SenderId 校验指纹。
    /// </summary>
    public bool ValidateInboundPeer(SslStream ssl, string senderId)
    {
        _logger.LogDebug("ValidateInboundPeerFingerprint 被调用: DeviceId={DeviceId}, Cert是否为空={IsNull}, 类型={Type}",
            senderId,
            ssl.RemoteCertificate == null,
            ssl.RemoteCertificate?.GetType().Name ?? "null");

        // SslStream.RemoteCertificate 运行时为 X509Certificate2；不释放（由 SslStream 持有）
        if (ssl.RemoteCertificate is not X509Certificate2 cert2)
        {
            _logger.LogWarning("设备 {DeviceId} 未提供客户端 TLS 证书，拒绝连接", senderId);
            return false;
        }

        try
        {
            CertVerifier.VerifyCertFromDer(cert2.RawData, null);
            return _fingerprintStore!.ValidateAndStore(senderId, cert2);
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException
                                       or InvalidOperationException or IOException or ArgumentException
                                       or Org.BouncyCastle.Security.Certificates.CertificateException)
        {
            _logger.LogWarning(ex, "后置校验对端证书失败（设备 {DeviceId}）", senderId);
            return false;
        }
    }

    /// <summary>
    /// 判断异常是否属于 TLS 通道已失效（对端拒绝证书、握手被中止、TLS 记录损坏）。
    /// <para>典型场景：接收端证书被删除重建后，发送端 TOFU 指纹校验失败并中止握手；
    /// 接收端随后只会从 SslStream 读到解密失败 / 帧损坏，继续循环读会刷出大量相同异常。</para>
    /// </summary>
    internal static bool IsChannelFailure(Exception? ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            // 证书被 RemoteCertificateValidationCallback 拒绝时抛 AuthenticationException
            if (current is AuthenticationException)
            {
                return true;
            }

            // Windows SChannel：SEC_E_UNKNOWN_CREDENTIALS（处理证书时出错）
            if (current is Win32Exception win32 && win32.NativeErrorCode == SchannelUnknownCredentials)
            {
                return true;
            }

            if (current is IOException &&
                current.Message.Contains("decryption operation failed", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>TLS 通道失效只写一行摘要，避免把完整的 SslStream 调用栈刷进日志。</summary>
    internal static string FailureReason(Exception ex) => ex.GetBaseException().Message;

    /// <summary>
    /// 发送方校验接收方证书：按 TOFU 策略记录/比对指纹（自签名证书必然产生 ChainErrors，故忽略 SslPolicyErrors）。
    /// </summary>
    private bool ValidateRemoteCertificate(string remoteDeviceId, X509Certificate? cert)
    {
        _logger.LogDebug("ValidateRemoteCertificate 被调用: DeviceId={DeviceId}, Cert是否为空={IsNull}, 类型={Type}",
            remoteDeviceId,
            cert == null,
            cert?.GetType().Name ?? "null");

        // SslStream 实际提供 X509Certificate2 实例；不释放 cert2（由 SslStream 持有生命周期）
        if (cert is not X509Certificate2 cert2)
        {
            _logger.LogWarning("设备 {DeviceId} 未提供有效的 TLS 证书，拒绝连接", remoteDeviceId);
            return false;
        }

        try
        {
            CertVerifier.VerifyCertFromDer(cert2.RawData, null);
            return _fingerprintStore!.ValidateAndStore(remoteDeviceId, cert2);
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException
                                       or InvalidOperationException or IOException or ArgumentException
                                       or Org.BouncyCastle.Security.Certificates.CertificateException)
        {
            _logger.LogWarning(ex, "校验远端证书失败（设备 {DeviceId}）", remoteDeviceId);
            return false;
        }
    }
}
