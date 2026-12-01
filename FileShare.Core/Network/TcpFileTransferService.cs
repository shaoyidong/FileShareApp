using FileShare.Crypto;
using FileShare.Core.Common;
using FileShare.Core.Crypto;
using FileShare.Core.Models;
using FileShare.Core.Network.Tls;
using FileShare.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Org.BouncyCastle.Crypto.Digests;
using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace FileShare.Core.Network;

/// <summary>
/// TCP文件传输服务
/// </summary>
public class TcpFileTransferService : IDisposable
{
    private const int BUFFER_SIZE = 65536; // 64KB缓冲区
    private static readonly SearchValues<char> InvalidFileNameChars = SearchValues.Create(new[] { '/', '\\', ':', '\0' });
    private const int REQUEST_TIMEOUT_MS = 60000; // 请求超时时间（60秒）
    private const int WAIT_CHECKSUM_TIMEOUT_MS = 60000; // 等待超时时间（60秒）
    private const double PROGRESS_THRESHOLD = 0.5;
    private const long MaxFileSize = 100L * 1024 * 1024 * 1024; // 100GB
    private const int MaxConcurrentConnections = 50; // 最大并发连接数
    private const int MaxConnectionsPerIp = 10; // 单个IP最大并发连接数
    private const int ReadTimeoutMs = 30000; // 读取操作超时时间
    private const int DefaultGracefulShutdownTimeoutMs = 3000; // 优雅关闭默认等待时间
    private const int SendChannelCapacity = 4; // 发送管道容量（提供背压 + 读写重叠）

    // TLS 相关常量
    private const byte TlsHandshakeContentType = 0x16; // TLS 记录 ContentType：Handshake（ClientHello 首字节）
    private const byte TlsMajorVersion = 0x03; // TLS 主版本号（TLS1.0~1.3 第二字节均为 0x03）
    private const int TlsHandshakeTimeoutMs = 15000; // TLS 握手超时

    private readonly int _port;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts;
    private readonly SemaphoreSlim _connectionSemaphore;
    private readonly ConcurrentDictionary<string, FileTransferInfo> _incomingTransfers; // 接收的文件传输
    private readonly ConcurrentDictionary<string, TaskCompletionSource<bool>> _pendingTransferRequests; // 等待用户确认的传输请求
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _transferCancellationTokens; // 传输取消令牌
    private readonly ConcurrentDictionary<string, double> _lastProgressValues;// 上次进度值，用于优化事件触发
    private readonly ConcurrentDictionary<string, int> _ipConnectionCounts; // 每IP并发连接计数
    private readonly ConcurrentDictionary<string, (DateTime Time, long Bytes)> _lastRateSamples; // 速率采样（按传输ID）
    private readonly ConcurrentDictionary<string, string> _partFilePaths; // 未完成文件的临时路径（.part），校验通过后才改为正式文件名
    private readonly ConcurrentDictionary<string, (string Directory, string FinalPath, string PartPath)> _plannedTargets; // 请求阶段算好的落盘路径（续传需与数据阶段一致）
    private readonly string _deviceId;
    private readonly IPlatformDirectoryService _directoryService;
    private readonly FileNameConflictPolicy _conflictPolicy;
    private readonly int _rateLimitBytesPerSecond; // 0 = 不限速
    private readonly ILogger<TcpFileTransferService> _logger;
    private int _activeTransfers; // 当前活跃传输数量（用于优雅关闭）
    private long _totalBytesSent; // 累计发送字节数
    private long _totalBytesReceived; // 累计接收字节数
    private bool _disposedValue;
    private volatile bool _isStopping;
    
    private readonly FingerprintStore? _fingerprintStore;
    private readonly X509Certificate2? _localCertificate;
    private readonly SslStreamCertificateContext? _localCertificateContext;
    private readonly bool _tlsEnabled;

    /// <summary>累计发送字节数</summary>
    public long TotalBytesSent => Interlocked.Read(ref _totalBytesSent);
    /// <summary>累计接收字节数</summary>
    public long TotalBytesReceived => Interlocked.Read(ref _totalBytesReceived);
    /// <summary>是否启用 TLS 加密传输</summary>
    public bool TlsEnabled => _tlsEnabled;

    /// <summary>
    /// 证书指纹信任库（仅启用 TLS 时非空）。UI 可订阅其中的首次信任 / 指纹不一致事件。
    /// </summary>
    public FingerprintStore? FingerprintStore => _fingerprintStore;

    /// <summary>
    /// 文件传输请求事件
    /// </summary>
    public event Action<FileTransferInfo>? OnTransferRequestSendAndReceive;

    /// <summary>
    /// 传输进度更新事件
    /// </summary>
    public event Action<FileTransferInfo>? OnTransferProgressUpdated;

    /// <summary>
    /// 传输完成事件
    /// </summary>
    public event Action<FileTransferInfo, string?>? OnTransferCompleted;

    public TcpFileTransferService(
        string deviceId,
        IPlatformDirectoryService directoryService,
        int port = AppSettings.DefaultTransferPort,
        bool tlsEnabled = false,
        ILoggerFactory? loggerFactory = null,
        FileNameConflictPolicy conflictPolicy = FileNameConflictPolicy.Rename,
        int rateLimitKBps = 0)
    {
        _port = port;
        _listener = new TcpListener(IPAddress.Any, port);
        _cts = new CancellationTokenSource();
        _connectionSemaphore = new SemaphoreSlim(MaxConcurrentConnections, MaxConcurrentConnections);
        _incomingTransfers = new ConcurrentDictionary<string, FileTransferInfo>();
        _pendingTransferRequests = new ConcurrentDictionary<string, TaskCompletionSource<bool>>();
        _transferCancellationTokens = new ConcurrentDictionary<string, CancellationTokenSource>();
        _lastProgressValues = new ConcurrentDictionary<string, double>();
        _ipConnectionCounts = new ConcurrentDictionary<string, int>();
        _lastRateSamples = new ConcurrentDictionary<string, (DateTime, long)>();
        _partFilePaths = new ConcurrentDictionary<string, string>();
        _plannedTargets = new ConcurrentDictionary<string, (string, string, string)>();
        _deviceId = deviceId;
        _directoryService = directoryService;
        _conflictPolicy = conflictPolicy;
        _rateLimitBytesPerSecond = rateLimitKBps > 0 ? rateLimitKBps * 1024 : 0;
        _logger = loggerFactory?.CreateLogger<TcpFileTransferService>() ?? NullLogger<TcpFileTransferService>.Instance;

        if (tlsEnabled)
        {
            try
            {
                // 指纹信任库与本地证书在构造期就绪，避免每次连接时重复生成/加载
                _fingerprintStore = CryptoManager.Instance.FingerprintStore;

                // 触发 CryptoManager 初始化：加载或自生成 RSA 自签名证书，失败则降级裸 TCP。
                // 证书与密钥统一由 CryptoManager 管理，握手时通过 GetX509Certificate2 获取（带缓存）。
                _localCertificate = CryptoManager.Instance.GetX509Certificate2();

                // 移动端证书使用临时私钥，部分平台不允许 SslStream 直接用临时私钥做服务端，
                // 统一构建 SslStreamCertificateContext 规避该限制。
                try
                {
                    _localCertificateContext = SslStreamCertificateContext.Create(
                        _localCertificate!, additionalCertificates: null, offline: true);
                }
                catch (Exception ctxEx)
                {
                    _logger.LogDebug(ctxEx, "创建证书上下文失败，将直接使用证书进行握手");
                }

                _tlsEnabled = true;
                _logger.LogInformation("TLS 加密传输已启用");
            }
            catch (Exception ex)
            {
                // TLS 初始化失败不应阻断文件传输服务启动，降级为裸 TCP
                _logger.LogError(ex, "TLS 初始化失败，降级为裸 TCP");
                _tlsEnabled = false;
            }
        }
    }

    /// <summary>
    /// 便捷构造函数（不区分设备身份、不启用 TLS），便于单元测试与快速集成。
    /// </summary>
    public TcpFileTransferService(IPlatformDirectoryService directoryService, int port = AppSettings.DefaultTransferPort)
        : this(string.Empty, directoryService, port, false, null)
    {
    }

    /// <summary>
    /// 便捷构造函数（不区分设备身份），可指定日志工厂与是否启用 TLS。
    /// </summary>
    public TcpFileTransferService(IPlatformDirectoryService directoryService, int port, ILoggerFactory? loggerFactory, bool tlsEnabled = false)
        : this(string.Empty, directoryService, port, tlsEnabled, loggerFactory)
    {
    }

    /// <summary>
    /// 处理用户对传输请求的选择
    /// </summary>
    /// <param name="transferId">传输ID</param>
    /// <param name="accept">是否接受请求</param>
    /// <param name="savePath">文件保存路径</param>
    public void HandleTransferRequest(string transferId, bool accept, string? savePath = null)
    {
        // 保存路径信息到传输信息中
        if (!string.IsNullOrEmpty(savePath) && _incomingTransfers.TryGetValue(transferId, out var transferInfo))
        {
            transferInfo.SavePath = savePath;
        }        
        if (_pendingTransferRequests.TryRemove(transferId, out var tcs))
        {
            tcs?.TrySetResult(accept);
        }
    }

    /// <summary>
    /// 取消传输
    /// </summary>
    /// <param name="transferId">传输ID</param>
    public void CancelTransfer(string transferId)
    {
        // 处理待处理的传输请求
        if (_pendingTransferRequests.TryRemove(transferId, out var tcs))
        {
            tcs?.TrySetResult(false);
        }

        // 获取并取消传输的取消令牌
        if (_transferCancellationTokens.TryGetValue(transferId, out var cts))
        {
            try
            {
                cts?.Cancel();
            }
            catch (Exception)
            {
                // 忽略取消时的异常
            }
        }
    }

    /// <summary>
    /// 启动文件传输服务
    /// </summary>
    public Task StartAsync()
    {
        _listener.Start();
        _ = Task.Run(() => AcceptConnectionsAsync(_cts.Token));
        _logger.LogInformation("文件传输服务已启动，端口 {Port}", _port);
        return Task.CompletedTask;
    }

    /// <summary>
    /// 停止文件传输服务（优雅关闭）：停止接受新连接，等待活跃传输完成或超时后再强制取消
    /// </summary>
    public async Task StopAsync()
    {
        await StopAsync(TimeSpan.FromMilliseconds(DefaultGracefulShutdownTimeoutMs)).ConfigureAwait(false);
    }

    /// <summary>
    /// 停止文件传输服务（优雅关闭）
    /// </summary>
    /// <param name="gracefulTimeout">等待活跃传输完成的最长时间</param>
    public async Task StopAsync(TimeSpan gracefulTimeout)
    {
        _isStopping = true;

        // 停止接受新连接
        try
        {
            _listener.Stop();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "停止监听器时出错");
        }

        // 取消所有等待用户确认的请求
        foreach (var tcs in _pendingTransferRequests.Values)
        {
            tcs?.TrySetCanceled();
        }
        _pendingTransferRequests.Clear();

        // 等待活跃传输完成（有界等待）
        if (Interlocked.CompareExchange(ref _activeTransfers, 0, 0) > 0)
        {
            _logger.LogInformation("等待 {Count} 个活跃传输完成（最多 {Timeout}ms）", _activeTransfers, gracefulTimeout.TotalMilliseconds);
            var deadline = DateTime.UtcNow + gracefulTimeout;
            while (Interlocked.CompareExchange(ref _activeTransfers, 0, 0) > 0 && DateTime.UtcNow < deadline)
            {
                await Task.Delay(100).ConfigureAwait(false);
            }
        }

        // 强制取消尚未完成的传输
        ForceCancelAllTransfers();
        _logger.LogInformation("文件传输服务已停止");
    }

    /// <summary>
    /// 立即停止文件传输服务（强制取消所有传输，不等待）
    /// </summary>
    public void Stop()
    {
        _isStopping = true;

        try
        {
            _listener.Stop();
        }
        catch (Exception)
        {
        }

        _cts.Cancel();

        // 取消所有等待中的请求
        foreach (var tcs in _pendingTransferRequests.Values)
        {
            tcs?.TrySetCanceled();
        }
        _pendingTransferRequests.Clear();

        ForceCancelAllTransfers();
    }

    /// <summary>
    /// 强制取消并清理所有传输资源
    /// </summary>
    private void ForceCancelAllTransfers()
    {
        foreach (var cts in _transferCancellationTokens.Values)
        {
            try
            {
                cts?.Cancel();
                cts?.Dispose();
            }
            catch (ObjectDisposedException)
            {
                // 已释放，忽略
            }
        }
        _transferCancellationTokens.Clear();
        _incomingTransfers.Clear();
        _ipConnectionCounts.Clear();
    }

    #region 接收文件

    /// <summary>
    /// 接受连接请求（带全局与每IP并发限制）
    /// </summary>
    private async Task AcceptConnectionsAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested && !_isStopping)
            {
                var client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);

                // 解析远端IP用于每IP限流
                string? remoteIp = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString();

                // 全局并发限制：如果已达到最大连接数，直接拒绝
                if (!_connectionSemaphore.Wait(0, cancellationToken))
                {
                    try
                    {
                        client.Close();
                        client.Dispose();
                    }
                    catch (Exception)
                    {
                    }
                    continue;
                }

                // 每IP并发限制：防止单一主机耗尽连接资源
                if (remoteIp != null && IncrementIpCount(remoteIp) > MaxConnectionsPerIp)
                {
                    DecrementIpCount(remoteIp);
                    _connectionSemaphore.Release();
                    try
                    {
                        client.Close();
                        client.Dispose();
                    }
                    catch (Exception)
                    {
                    }
                    _logger.LogWarning("来自 {Ip} 的并发连接超过上限 {Limit}，已拒绝", remoteIp, MaxConnectionsPerIp);
                    continue;
                }

                _ = Task.Run(async () =>
                {
                    try
                    {
                        await HandleClientAsync(client, cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        _connectionSemaphore.Release();
                        if (remoteIp != null)
                        {
                            DecrementIpCount(remoteIp);
                        }
                    }
                }, cancellationToken);
            }
        }
        catch (Exception ex) when (IsShutdownCancellation(ex))
        {
            // 服务停止 / 应用退出时取消令牌会打断 Accept：
            // .NET 在部分平台把取消包装成 SocketException(125 OperationCanceled)，
            // 属于正常关闭流程，不能记成 Error 吓人。
            _logger.LogDebug(ex, "接受连接已取消（服务停止）");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "接受连接失败");
        }
    }

    /// <summary>判断异常是否只是“服务停止导致的取消”，而非真正的连接错误。</summary>
    private static bool IsShutdownCancellation(Exception ex) =>
        ex is ObjectDisposedException or OperationCanceledException
        || (ex is SocketException socketEx &&
            (socketEx.SocketErrorCode is SocketError.OperationAborted or SocketError.Interrupted
             || (int)socketEx.SocketErrorCode == 125)); // 125 = OperationCanceled（部分平台）

    /// <summary>
    /// 处理客户端连接
    /// </summary>
    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        string? senderId = null;
        string? transferId = null;
        Interlocked.Increment(ref _activeTransfers);
        try
        {
            using (client)
            {
                var rawStream = client.GetStream();
                // 读取超时设置在底层 NetworkStream 上（SslStream 会转发；PrependedStream 不支持该属性，故仅在包装前设置）
                rawStream.ReadTimeout = ReadTimeoutMs;

                // TLS 可选升级：仅在 _tlsEnabled 时探测首字节是否为 TLS ClientHello（0x16 0x03）。
                // 非 TLS（含旧版本客户端的裸 TCP 请求）通过 PrependedStream 回放已读字节，协议帧读写逻辑不变。
                Stream stream = rawStream;
                SslStream? inboundSsl = null;
                if (_tlsEnabled)
                {
                    var upgraded = await TryUpgradeInboundStreamAsync(rawStream, cancellationToken).ConfigureAwait(false);
                    stream = upgraded.Stream;
                    inboundSsl = upgraded.SslStream;
                }

                try
                {
                    bool tlsPeerValidated = !_tlsEnabled; // 未启用 TLS 时无需校验；启用时首条请求后做一次 TOFU
                    while (!cancellationToken.IsCancellationRequested && client.Connected)
                    {
                        try
                        {
                            // 使用读取超时机制替代 DataAvailable 轮询
                            using var readCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                            readCts.CancelAfter(ReadTimeoutMs);

                            var headerBytes = await ReadBytesAsync(stream, 4, readCts.Token).ConfigureAwait(false);
                            if (headerBytes.Length == 0) break;

                            var headerLength = BitConverter.ToInt32(headerBytes, 0);
                            if (headerLength <= 0 || headerLength > 10 * 1024 * 1024) // 请求体最大10MB
                            {
                                _logger.LogWarning("无效的请求头长度: {Length}", headerLength);
                                break;
                            }

                            var requestBytes = await ReadBytesAsync(stream, headerLength, readCts.Token).ConfigureAwait(false);
                            if (requestBytes.Length == 0) break;

                            var requestJson = System.Text.Encoding.UTF8.GetString(requestBytes);
                            var request = JsonSerializer.Deserialize<TransferRequest>(requestJson, SourceGenerationContext.Default.TransferRequest);

                            if (request != null)
                            {
                                // 输入校验
                                if (!ValidateRequest(request))
                                {
                                    await SendErrorResponseAsync(request.TransferId, stream, "无效的请求参数", cancellationToken).ConfigureAwait(false);
                                    break;
                                }

                                senderId = request.SenderId;
                                transferId = request.TransferId;

                                // TLS 后置 TOFU 校验：握手时未知对端身份，读出首条请求拿到 SenderId 后再校验其证书指纹。
                                // 仅在首条请求执行一次；指纹不一致视为中间人攻击，中止连接（此时仅泄露文件元数据，未交换文件内容）。
                                if (!tlsPeerValidated && inboundSsl != null && !string.IsNullOrEmpty(senderId))
                                {
                                    if (!ValidateInboundPeerFingerprint(inboundSsl, senderId))
                                    {
                                        await SendErrorResponseAsync(request.TransferId, stream, "证书校验失败", cancellationToken).ConfigureAwait(false);
                                        break;
                                    }
                                    tlsPeerValidated = true;
                                }

                                switch (request.Type)
                                {
                                    case TransferRequestType.SendFileRequest:
                                        await HandleSendFileRequest(stream, request, cancellationToken).ConfigureAwait(false);
                                        break;
                                    case TransferRequestType.SendFileData:
                                        await HandleFileData(stream, request, cancellationToken).ConfigureAwait(false);
                                        break;
                                    case TransferRequestType.FileChecksum:
                                        await HandleFileChecksumRequest(stream, request, cancellationToken).ConfigureAwait(false);
                                        break;
                                    case TransferRequestType.SendTextMessage:
                                        await HandleSendTextMessageRequest(stream, request, cancellationToken).ConfigureAwait(false);
                                        break;
                                }
                            }
                        }
                        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                        {
                            // 读取超时，关闭连接
                            _logger.LogWarning("读取超时，关闭连接");
                            break;
                        }
                        catch (IOException ex) when (IsConnectionReset(ex))
                        {
                            _logger.LogWarning("客户端连接被中止: {Message}", ex.Message);
                            break;
                        }
                        catch (OperationCanceledException)
                        {
                            _logger.LogInformation("处理请求被取消");
                            break;
                        }                       
                        catch (Exception ex) when (IsTlsChannelFailure(ex))
                        {
                            // 证书不匹配 / TLS 记录损坏后，SslStream 已经不可恢复：
                            // 只记一条简洁告警，不再尝试写错误响应、也不继续读，避免同一连接刷屏。
                            _logger.LogWarning("TLS 通道已失效，关闭连接: {Reason}", TlsFailureReason(ex));
                            break;
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "处理请求失败");

                            try
                            {
                                var response = new TransferResponse
                                {
                                    TransferId = "unknown",
                                    Accepted = false,
                                    Message = "处理请求失败: " + ex.Message
                                };
                                await SendResponseAsync(stream, response, cancellationToken).ConfigureAwait(false);
                                _logger.LogInformation("发送错误响应: {Response}", response);
                            }
                            catch (Exception)
                            {
                                // 忽略发送错误响应时的异常
                            }
                            // 继续处理下一个请求，而不是关闭连接
                        }
                    }
                }
                finally
                {
                    // 包装流（SslStream/PrependedStream）会释放底层 NetworkStream；裸 TCP 时直接释放 rawStream
                    if (!ReferenceEquals(stream, rawStream))
                        await stream.DisposeAsync().ConfigureAwait(false);
                    else
                        await rawStream.DisposeAsync().ConfigureAwait(false);

                    _logger.LogDebug("释放连接Stream");
                }
            }
        }
        catch (Exception ex) when (IsTlsChannelFailure(ex))
        {
            // 握手阶段被对端拒绝（典型：对端证书指纹不匹配）属于预期拒绝，不再输出完整堆栈
            _logger.LogWarning("TLS 握手被拒绝或通道失效: {Reason}", TlsFailureReason(ex));
            if (!string.IsNullOrEmpty(transferId))
            {
                if (_incomingTransfers.TryRemove(transferId, out var transfer))
                {
                    transfer.Status = TransferStatus.Failed;
                    OnTransferCompleted?.Invoke(transfer, "TLS 握手被拒绝或通道失效");
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "处理客户端连接失败");
            
            if (!string.IsNullOrEmpty(transferId))
            {
                if (_incomingTransfers.TryRemove(transferId, out var transfer))
                {
                    transfer.Status = TransferStatus.Failed;
                    OnTransferCompleted?.Invoke(transfer, "连接已关闭");
                }                
            }
        }
        finally
        {
            Interlocked.Decrement(ref _activeTransfers);
            if (!string.IsNullOrEmpty(transferId))
            {                
                 _incomingTransfers.TryRemove(transferId, out var transfer);               
                 _transferCancellationTokens.TryRemove(transferId, out var cts);
                 _lastProgressValues.TryRemove(transferId, out _);
                 _lastRateSamples.TryRemove(transferId, out _);                
                 cts?.Dispose();                
            }
        }
    }    

    /// <summary>
    /// 校验传输请求
    /// </summary>
    private static bool ValidateRequest(TransferRequest request)
    {
        if (request == null || string.IsNullOrEmpty(request.TransferId)
            || string.IsNullOrEmpty(request.SenderId) || string.IsNullOrEmpty(request.ReceiverId))
            return false;

        if (request.FileSize < 0 || request.FileSize > MaxFileSize)
            return false;

        if (string.IsNullOrEmpty(request.FileName) || request.FileName.Length > 255)
            return false;

        // 文件名不允许带路径（文件夹传输请用 RelativePath），杜绝 "../" 之类的目录穿越
        if (request.FileName.AsSpan().IndexOfAny(InvalidFileNameChars) >= 0)
            return false;

        if (request.FileName is "." or "..")
            return false;

        if (!string.IsNullOrEmpty(request.RelativePath) &&
            (request.RelativePath.Length > FileNameHelper.MaxRelativePathLength ||
             request.RelativePath.Contains("..", StringComparison.Ordinal)))
            return false;

        return true;
    }

    /// <summary>
    /// 判断是否为连接重置异常
    /// </summary>
    private static bool IsConnectionReset(IOException ex)
    {
        return ex.InnerException is SocketException socketEx &&
               (socketEx.SocketErrorCode == SocketError.ConnectionReset ||
                socketEx.SocketErrorCode == SocketError.ConnectionAborted ||
                socketEx.SocketErrorCode == SocketError.Shutdown);
    }

    /// <summary>
    /// 判断异常是否属于 TLS 通道已失效（对端拒绝证书、握手被中止、TLS 记录损坏）。
    /// <para>典型场景：接收端证书被删除重建后，发送端 TOFU 指纹校验失败并中止握手；
    /// 接收端随后只会从 SslStream 读到解密失败 / 帧损坏，继续循环读会刷出大量相同异常。</para>
    /// </summary>
    internal static bool IsTlsChannelFailure(Exception? ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            // 证书被 RemoteCertificateValidationCallback 拒绝时抛 AuthenticationException
            if (current is AuthenticationException)
            {
                return true;
            }

            // Windows SChannel：SEC_E_UNKNOWN_CREDENTIALS（0x80090327，处理证书时出错）
            if (current is Win32Exception win32 && win32.NativeErrorCode == unchecked((int)0x80090327))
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
    private static string TlsFailureReason(Exception ex) => ex.GetBaseException().Message;

    #region TLS 可选加密升级

    /// <summary>
    /// 接收方在连接建立后探测首字节，判断是否为 TLS ClientHello，是则升级到 SslStream，否则保持裸 TCP。
    /// <para>探测策略：读取首字节，若为 0x16（TLS Handshake ContentType）再读一字节确认 0x03（TLS 主版本）。
    /// 双字节匹配才认定 TLS，避免单字节 0x16 与裸 TCP 长度头 LSB 偶然碰撞（如 ~278 字节请求）造成误判。</para>
    /// <para>已读字节通过 <see cref="PrependedStream"/> 回放：TLS 路径下 SslStream 从 PrependedStream 读取完整 ClientHello；
    /// 裸 TCP 路径下后续 ReadBytesAsync 读到的 4 字节长度头包含回放字节。</para>
    /// </summary>
    /// <returns>(Stream, SslStream?)：升级后的流（SslStream 或回放用的 PrependedStream）与 SslStream 引用（裸 TCP 时为 null）。</returns>
    private async Task<(Stream Stream, SslStream? SslStream)> TryUpgradeInboundStreamAsync(Stream rawStream, CancellationToken cancellationToken)
    {
        // 读首字节
        var firstByte = new byte[1];
        int n1 = await ReadOneByteAsync(rawStream, firstByte, cancellationToken).ConfigureAwait(false);
        if (n1 == 0)
        {
            // 对端立即断开；返回回放空前缀的包装流以保持统一的释放路径
            return (new PrependedStream(rawStream, Array.Empty<byte>()), null);
        }

        if (firstByte[0] != TlsHandshakeContentType)
        {
            // 裸 TCP：回放首字节
            return (new PrependedStream(rawStream, firstByte), null);
        }

        // 首字节为 0x16，读第二字节确认 TLS 版本
        var peek = new byte[2];
        peek[0] = firstByte[0];
        int n2 = await ReadOneByteAsync(rawStream, peek.AsMemory(1), cancellationToken).ConfigureAwait(false);
        if (n2 == 0 || peek[1] != TlsMajorVersion)
        {
            // 单字节 0x16 但非 TLS（裸 TCP 请求 LSB 恰为 0x16）：回放已读字节，按裸 TCP 处理
            return (new PrependedStream(rawStream, peek[..(1 + n2)]), null);
        }

        // 确认 TLS ClientHello：升级到 SslStream。
        // 注意：一旦确认是 TLS，握手失败不可降级回裸 TCP（SslStream 可能已消费底层流字节，回放会错位），
        // 故让异常向上传播，由 HandleClientAsync 统一捕获并关闭连接。
        var prepended = new PrependedStream(rawStream, peek);
        var ssl = new SslStream(prepended, leaveInnerStreamOpen: false);

        using var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        handshakeCts.CancelAfter(TlsHandshakeTimeoutMs);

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
    private async Task<Stream> UpgradeOutboundStreamToTlsAsync(Stream rawStream, string remoteDeviceId, CancellationToken cancellationToken)
    {
        var ssl = new SslStream(rawStream, leaveInnerStreamOpen: false,
            (_, cert, _, _) => ValidateRemoteCertificate(remoteDeviceId, cert));

        var clientCerts = new X509CertificateCollection { _localCertificate! };

        using var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        handshakeCts.CancelAfter(TlsHandshakeTimeoutMs);

        var options = new SslClientAuthenticationOptions
        {
            TargetHost = remoteDeviceId, // 用于 SNI 与日志，不用于证书校验（自签名证书改用 TOFU）
            ClientCertificates = clientCerts,
            EnabledSslProtocols = SslProtocols.Tls12, // 与服务端一致，避免 TLS 1.3 客户端证书时序问题
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            LocalCertificateSelectionCallback = (_, _, _, _,_) => _localCertificate,
        };

        await ssl.AuthenticateAsClientAsync(options, handshakeCts.Token).ConfigureAwait(false);
        _logger.LogInformation("出站连接已升级到 TLS（目标设备 {DeviceId}）", remoteDeviceId);
        return ssl;
    }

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
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "校验远端证书失败（设备 {DeviceId}）", remoteDeviceId);
            return false;
        }
    }

    /// <summary>
    /// 接收方后置 TOFU 校验：握手后从 SslStream.RemoteCertificate 取对端证书，按 SenderId 校验指纹。
    /// </summary>
    private bool ValidateInboundPeerFingerprint(SslStream ssl, string senderId)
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
            CertVerifier.VerifyCertFromDer(cert2.RawData,null);
            return _fingerprintStore!.ValidateAndStore(senderId, cert2);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "后置校验对端证书失败（设备 {DeviceId}）", senderId);
            return false;
        }
    }

    /// <summary>
    /// 读取单字节（带取消），返回实际读取字节数（0 表示 EOF）。
    /// </summary>
    private static async Task<int> ReadOneByteAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        return await stream.ReadAsync(buffer.AsMemory(0, 1), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 读取单字节到指定 Memory（带取消），返回实际读取字节数（0 表示 EOF）。
    /// </summary>
    private static async Task<int> ReadOneByteAsync(Stream stream, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        return await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
    }

    #endregion

    /// <summary>
    /// 处理发送文件请求
    /// </summary>
    private async Task HandleSendFileRequest(Stream stream, TransferRequest request, CancellationToken cancellationToken = default)
    {
        var transferInfo = new FileTransferInfo
        {
            TransferId = request.TransferId,
            FileName = request.FileName,
            FileSize = request.FileSize,
            SenderId = request.SenderId,
            ReceiverId = request.ReceiverId,
            Status = TransferStatus.Pending,
            Direction = TransferDirection.Receive,
            RelativePath = string.IsNullOrWhiteSpace(request.RelativePath) ? null : request.RelativePath,
        };

        // 创建TaskCompletionSource来等待用户选择
        var tcs = new TaskCompletionSource<bool>();
        _pendingTransferRequests[transferInfo.TransferId] = tcs;

        try
        {
            _incomingTransfers[transferInfo.TransferId] = transferInfo;
            // 触发传输请求事件
            OnTransferRequestSendAndReceive?.Invoke(transferInfo);

            // 等待用户选择，设置超时
            var timeoutTask = Task.Delay(REQUEST_TIMEOUT_MS, cancellationToken);
            var completedTask = await Task.WhenAny(tcs.Task, timeoutTask).ConfigureAwait(false);

            bool accepted;
            if (completedTask == timeoutTask)
            {
                accepted = false;
                transferInfo.Status = TransferStatus.Cancelled;
                OnTransferCompleted?.Invoke(transferInfo, "超时未选择");
            }
            else
            {
                accepted = await tcs.Task.ConfigureAwait(false);
                if (!accepted)
                {
                    transferInfo.Status = TransferStatus.Cancelled;
                    OnTransferCompleted?.Invoke(transferInfo, "拒绝");
                    _logger.LogDebug("拒绝文件");
                }
                // 接受请求时保持Pending状态，实际传输开始时会在HandleFileData中设置为Transferring
            }

            if (!accepted)
            {
                _incomingTransfers.TryRemove(transferInfo.TransferId, out _);
                _logger.LogDebug($"从_incomingTransfers移除传输任务");
            }
            // 断点续传：存在未完成的 .part 且长度合理时，告诉发送端从这里继续
            long resumeOffset = 0;
            if (accepted)
            {
                try
                {
                    var planned = ResolveTargetPaths(request, transferInfo);
                    _plannedTargets[transferInfo.TransferId] = planned;
                    var (targetDirectory, finalFilePath, partFilePath) = planned;
                    transferInfo.SavePath = targetDirectory;
                    transferInfo.SavedFileName = Path.GetFileName(finalFilePath);
                    transferInfo.FilePath = finalFilePath;

                    if (File.Exists(partFilePath))
                    {
                        var length = new FileInfo(partFilePath).Length;
                        if (length > 0 && length < request.FileSize)
                        {
                            resumeOffset = length;
                            transferInfo.TransferredSize = length;
                            _partFilePaths[transferInfo.TransferId] = partFilePath;
                            _logger.LogInformation("发现未完成的接收文件，可续传 {Offset} 字节: {Path}", length, partFilePath);
                        }
                        else if (length >= request.FileSize)
                        {
                            DeleteFileQuietly(partFilePath);
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "计算断点续传偏移失败，按从头传输处理");
                }
            }


            // 发送响应
            var response = new TransferResponse
            {
                TransferId = transferInfo.TransferId,
                Accepted = accepted,
                Message = accepted ? (resumeOffset > 0 ? "断点续传" : "准备接收文件") : "文件传输请求已被拒绝",
                ResumeOffset = resumeOffset
            };

            await SendResponseAsync(stream, response, cancellationToken).ConfigureAwait(false);
            _logger.LogDebug("send response: {Response}", response);
        }
        catch (Exception ex)
        {
            transferInfo.Status = TransferStatus.Failed;
            OnTransferCompleted?.Invoke(transferInfo, $"异常: {ex.Message}");
            _logger.LogError(ex, "HandleSendFileRequest");
        }
        finally
        {
            // 清理等待任务
            _pendingTransferRequests.TryRemove(transferInfo.TransferId, out _);
            _logger.LogDebug("清理等待任务");
        }
    }

    /// <summary>
    /// 处理文件数据
    /// </summary>
    private async Task HandleFileData(Stream stream, TransferRequest request, CancellationToken cancellationToken = default)
    {
        if (!_incomingTransfers.TryGetValue(request.TransferId, out var transferInfo))
        {
            await SendErrorResponseAsync(request.TransferId, stream, "传输不存在", cancellationToken).ConfigureAwait(false);
            return;
        }
        // 目标路径：优先复用请求阶段算好的结果（续传要求两边指向同一个 .part）
        if (!_plannedTargets.TryRemove(request.TransferId, out var plannedPaths))
        {
            plannedPaths = ResolveTargetPaths(request, transferInfo);
        }

        var (targetDirectory, finalFilePath, partFilePath) = plannedPaths;

        // 断点续传：发送端声明从 StartOffset 开始；不合法则按 0 处理（并丢弃旧 .part）
        var startOffset = request.StartOffset > 0 && request.StartOffset <= request.FileSize
            ? request.StartOffset
            : 0;

        if (startOffset == 0)
        {
            DeleteFileQuietly(partFilePath);
        }


        // 磁盘空间预检：空间不足时直接拒绝，避免写一半才失败（对大文件尤其重要）
        if (!HasEnoughFreeSpace(targetDirectory, request.FileSize))
        {
            _logger.LogWarning("磁盘空间预检未通过: 目录={Dir}, 需要={Required}字节", targetDirectory, request.FileSize);
            transferInfo.Status = TransferStatus.Failed;
            OnTransferCompleted?.Invoke(transferInfo, "磁盘空间不足");
            try
            {
                await SendErrorResponseAsync(request.TransferId, stream, "接收方磁盘空间不足", cancellationToken).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 忽略错误响应发送失败
            }

            return;
        }

        transferInfo.SavePath = targetDirectory;
        transferInfo.SavedFileName = Path.GetFileName(finalFilePath);
        transferInfo.FilePath = finalFilePath;
        _partFilePaths[request.TransferId] = partFilePath;

        // 这个操作创建了一个新的 CancellationTokenSource，
        // 它会在两个条件之一发生时取消：
        // 1. 外部 cancellationToken 被取消时
        // 2. 自己调用 cts.Cancel() 时
        // 创建取消令牌源并保存到字典中
        bool isFailedOrCancelled = true;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            _transferCancellationTokens[request.TransferId] = cts;

            transferInfo.Status = TransferStatus.Transferring;
            OnTransferProgressUpdated?.Invoke(transferInfo);

            Directory.CreateDirectory(targetDirectory);

            using var sha256 = SHA256.Create();
            var totalBytesRead = startOffset;

            // 续传：先对已存在的 .part 前缀重算哈希，保证最终校验和覆盖整个文件
            if (startOffset > 0 && File.Exists(partFilePath))
            {
                using var existing = new FileStream(partFilePath, FileMode.Open, FileAccess.Read, System.IO.FileShare.Read, BUFFER_SIZE, useAsync: false);
                var existingBuffer = new byte[BUFFER_SIZE];
                int existingRead;
                while ((existingRead = existing.Read(existingBuffer, 0, existingBuffer.Length)) > 0)
                {
                    sha256.TransformBlock(existingBuffer, 0, existingRead, null, 0);
                }

                transferInfo.TransferredSize = startOffset;
                _logger.LogInformation("断点续传：已有 {Offset} 字节，从该处继续接收", startOffset);
            }
            else if (startOffset > 0)
            {
                // 声明了续传但 .part 不见了：只能从头开始
                startOffset = 0;
                totalBytesRead = 0;
            }

            var fileStream = startOffset > 0
                ? new FileStream(partFilePath, FileMode.Append, FileAccess.Write, System.IO.FileShare.None, BUFFER_SIZE, useAsync: true)
                : new FileStream(partFilePath, FileMode.Create, FileAccess.Write, System.IO.FileShare.None, BUFFER_SIZE, useAsync: true);

            await using var fileStreamScope = fileStream;

            var buffer = new byte[BUFFER_SIZE];

            while (totalBytesRead < request.FileSize && !cts.Token.IsCancellationRequested)
            {
                int bytesToRead = (int)Math.Min(buffer.Length, request.FileSize - totalBytesRead);
                var bytesRead = await stream.ReadAsync(buffer.AsMemory(0, bytesToRead), cts.Token).ConfigureAwait(false);
                if (bytesRead == 0)
                    break;

                await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), cts.Token).ConfigureAwait(false);
                totalBytesRead += bytesRead;

                Interlocked.Add(ref _totalBytesReceived, bytesRead);

                sha256.TransformBlock(buffer, 0, bytesRead, null, 0);
                UpdateTransferProgress(transferInfo, totalBytesRead);
            }

            await fileStream.FlushAsync(cts.Token).ConfigureAwait(false);
            
            if (cts.Token.IsCancellationRequested)
            {
                await OnReceiverCancelled(stream, transferInfo).ConfigureAwait(false);
                return;
            }

            // 检查传输进度是否达到100%
            if (totalBytesRead >= request.FileSize)
            {
                sha256.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                byte[] localHash = sha256.Hash!;

                transferInfo.ReceivedHash = localHash;
                transferInfo.Status = TransferStatus.WaitingChecksum;
                isFailedOrCancelled = false;
          
                // 启动超时监控（见下文）
                _ = MonitorChecksumTimeout(transferInfo, cts.Token);   
            }
            else
            {
                    // 传输中断，没到100%
                transferInfo.Status = TransferStatus.Failed;
                OnTransferCompleted?.Invoke(transferInfo, "传输中断");

                try
                {
                    await SendErrorResponseAsync(transferInfo.TransferId, stream, "文件接收失败: 传输中断", cts.Token).ConfigureAwait(false);
                }
                catch (Exception)
                {
                        // 忽略发送错误响应时的异常
                }
            }
        }
        catch (OperationCanceledException)
        {
            await OnReceiverCancelled(stream, transferInfo).ConfigureAwait(false);
            return;
        }
        catch (Exception ex)
        {
            transferInfo.Status = TransferStatus.Failed;
            OnTransferCompleted?.Invoke(transferInfo, $"异常: {ex.Message}");          

            try
            {
                await SendErrorResponseAsync(transferInfo.TransferId, stream, "文件接收失败: " + ex.Message, cts.Token).ConfigureAwait(false);

            }
            catch (Exception)
            {
                    // 忽略发送错误响应时的异常
            }
        }
        finally
        {
            if (isFailedOrCancelled)
            {
                _incomingTransfers.TryRemove(transferInfo.TransferId, out _);
                _transferCancellationTokens.TryRemove(request.TransferId, out _);
                cts?.Dispose();
                // 中断/取消时保留 .part：下次重试同一文件可直接续传
                _partFilePaths.TryRemove(request.TransferId, out _);
            }            
            _lastProgressValues.TryRemove(transferInfo.TransferId, out _);
            _lastRateSamples.TryRemove(transferInfo.TransferId, out _);            
        }
    }

    /// <summary>
    /// 安静地删除文件（不存在/被占用时忽略异常）。
    /// </summary>
    private static void DeleteFileQuietly(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception)
        {
            // 忽略：临时文件清理失败不应影响传输结果
        }
    }

    private async Task MonitorChecksumTimeout(FileTransferInfo transferInfo, CancellationToken cancellationToken)
    {
        bool isFailedOrCancelled = true;
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(WAIT_CHECKSUM_TIMEOUT_MS), cancellationToken);
            // 超时且状态仍为 WaitingChecksum 时，自动取消
            if (transferInfo.Status == TransferStatus.WaitingChecksum)
            {
                _logger.LogWarning("传输 {TransferId} 等待校验和超时，自动取消", transferInfo.TransferId);              
                // 触发失败事件
                transferInfo.Status = TransferStatus.Failed;
                OnTransferCompleted?.Invoke(transferInfo, "等待校验和超时");               
            }
            else if (transferInfo.Status == TransferStatus.Completed)
            {
                isFailedOrCancelled = false;
            }            
        }
        catch (OperationCanceledException)
        {
            // 正常取消（收到校验和后会取消此监控）
        }
        finally
        {
            if (isFailedOrCancelled)
            {
                // 删除未完成的临时文件
                _partFilePaths.TryRemove(transferInfo.TransferId, out var partPath);
                DeleteFileQuietly(partPath);
            }
            // 清理（避免内存泄漏）
            _incomingTransfers.TryRemove(transferInfo.TransferId, out _);
            _transferCancellationTokens.TryRemove(transferInfo.TransferId, out var cts);
            _lastProgressValues.TryRemove(transferInfo.TransferId, out _);
            _lastRateSamples.TryRemove(transferInfo.TransferId, out _);
            cts?.Dispose();
        }
    }

    private async Task HandleFileChecksumRequest(Stream stream, TransferRequest request, CancellationToken cancellationToken)
    {
        if (!_incomingTransfers.TryGetValue(request.TransferId, out var transferInfo))
        {
            await SendErrorResponseAsync(request.TransferId, stream, "传输不存在", cancellationToken);
            return;
        }

        bool isFailedOrCancelled = true;
        try
        {
            if (transferInfo.Status != TransferStatus.WaitingChecksum || transferInfo.ReceivedHash == null)
            {
                await SendErrorResponseAsync(request.TransferId, stream, "传输未处于等待校验状态", cancellationToken);
                return;
            }
            if (!_transferCancellationTokens.TryGetValue(request.TransferId,out var cts) || cts.IsCancellationRequested)
            {
                await SendErrorResponseAsync(request.TransferId, stream, "传输已取消", cancellationToken);
                return;
            }

            bool valid = string.Equals(Convert.ToHexString(transferInfo.ReceivedHash), request.Checksum, StringComparison.OrdinalIgnoreCase);

            // 校验通过后先把 .part 提交为正式文件，**再**回复 Accepted：
            // 这样发送方拿到「成功」时，文件一定已经落在磁盘上（避免「回复成功但落盘失败」的不一致）。
            if (valid)
            {
                if (_partFilePaths.TryRemove(request.TransferId, out var partPath) &&
                    transferInfo.SavedFileName is { } savedName &&
                    transferInfo.SavePath is { } savedDirectory)
                {
                    valid = CommitPartFile(partPath, Path.Combine(savedDirectory, savedName));
                }
                else
                {
                    valid = false;
                }
            }

            var response = new TransferResponse
            {
                TransferId = request.TransferId,
                Accepted = valid,
                Message = valid ? "校验通过" : "校验失败"
            };
            await SendResponseAsync(stream, response, cancellationToken);

            if (valid)
            {
                isFailedOrCancelled = false;
                transferInfo.Status = TransferStatus.Completed;
                OnTransferCompleted?.Invoke(transferInfo, null);
            }
            else
            {
                transferInfo.Status = TransferStatus.Failed;
                _logger.LogError("'{RequestFileName}'文件校验或落盘失败", request.FileName);
                OnTransferCompleted?.Invoke(transferInfo, "校验或落盘失败");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "处理文件校验请求时发生错误: {TransferId}", request.TransferId);           
        }
        finally
        {
            if (isFailedOrCancelled)
            {
                _partFilePaths.TryRemove(request.TransferId, out var partPath);
                DeleteFileQuietly(partPath);
            }
            // 清理（避免内存泄漏）
            _incomingTransfers.TryRemove(request.TransferId, out _);
            _transferCancellationTokens.TryRemove(request.TransferId, out var cts);
            _lastProgressValues.TryRemove(request.TransferId, out _);
            _lastRateSamples.TryRemove(request.TransferId, out _);
            cts?.Dispose();
        }
    }

    /// <summary>
    /// 简单限速：按「已发送字节 / 目标速率」计算出应耗时，落后时等待差额。
    /// </summary>
    private static async Task ThrottleAsync(
        System.Diagnostics.Stopwatch watch,
        long sentBytes,
        int bytesPerSecond,
        CancellationToken cancellationToken)
    {
        var expectedMs = sentBytes * 1000.0 / bytesPerSecond;
        var waitMs = expectedMs - watch.Elapsed.TotalMilliseconds;

        if (waitMs > 1)
        {
            // 单次最多等 1 秒，保证取消能及时响应
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(waitMs, 1000)), cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 解析接收目标路径（保存目录 + 相对路径 + 同名策略），供请求阶段与数据阶段共用，
    /// 这样断点续传时两边能定位到同一个 .part 文件。
    /// </summary>
    private (string TargetDirectory, string FinalFilePath, string PartFilePath) ResolveTargetPaths(
        TransferRequest request,
        FileTransferInfo transferInfo)
    {
        var saveRoot = transferInfo.SavePath;
        if (string.IsNullOrEmpty(saveRoot))
        {
            saveRoot = FileTypeHelper.GetDirectoryByFileType(request.FileName, _directoryService);
        }

        var relativePath = FileNameHelper.SanitizeRelativePath(transferInfo.RelativePath);
        var safeFileName = FileNameHelper.SanitizeFileName(request.FileName);
        string? relativeDirectory = null;

        if (!string.IsNullOrEmpty(relativePath))
        {
            var relativeName = Path.GetFileName(relativePath);
            var relativeDir = Path.GetDirectoryName(relativePath);

            if (!string.IsNullOrEmpty(relativeName))
            {
                safeFileName = FileNameHelper.SanitizeFileName(relativeName, safeFileName);
            }

            if (!string.IsNullOrEmpty(relativeDir))
            {
                relativeDirectory = relativeDir;
            }
        }

        var targetDirectory = string.IsNullOrEmpty(relativeDirectory)
            ? saveRoot
            : Path.Combine(saveRoot, relativeDirectory);

        var finalFilePath = FileNameHelper.ResolveTargetPath(targetDirectory, safeFileName, _conflictPolicy);

        return (targetDirectory, finalFilePath, finalFilePath + ".part");
    }

    /// <summary>
    /// 判断目标目录所在磁盘是否有足够空间（预留 64MB 余量）。无法判断时放行。
    /// </summary>
    private static bool HasEnoughFreeSpace(string directory, long requiredBytes)
    {
        try
        {
            var fullPath = Path.GetFullPath(directory);
            var root = Path.GetPathRoot(fullPath);

            // Unix 系（含 Android/iOS）的挂载点往往不是 "/"：
            // 如 Android 的 /storage/emulated/0 实际位于 /data 分区，用 "/" 查询拿到的是系统分区，
            // 可用空间极小会误判“磁盘空间不足”。此时跳过预检，由后续写入报错即可。
            if (string.IsNullOrEmpty(root) || root == "/")
            {
                return true;
            }

            var drive = new DriveInfo(root);
            if (!drive.IsReady)
            {
                return true;
            }

            const long margin = 64L * 1024 * 1024;
            return drive.AvailableFreeSpace > requiredBytes + margin;
        }
        catch (Exception)
        {
            // 网络路径、权限受限等情况无法判断，交给后续写入去报错
            return true;
        }
    }

    /// <summary>
    /// 把临时文件提交为正式文件（同样遵守同名策略，避免与其他并发传输/已有文件冲突）。
    /// </summary>
    private bool CommitPartFile(string partPath, string finalPath)
    {
        try
        {
            if (!File.Exists(partPath))
            {
                _logger.LogWarning("临时文件不存在，无法提交: {Path}", partPath);
                return false;
            }

            var directory = Path.GetDirectoryName(finalPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            if (File.Exists(finalPath) && _conflictPolicy == FileNameConflictPolicy.Rename)
            {
                finalPath = FileNameHelper.ResolveTargetPath(directory ?? string.Empty, Path.GetFileName(finalPath), _conflictPolicy);
            }

            File.Move(partPath, finalPath, overwrite: true);
            _logger.LogDebug("文件已保存: {Path}", finalPath);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "提交接收文件失败: {Part} -> {Final}", partPath, finalPath);
            DeleteFileQuietly(partPath);
            return false;
        }
    }

    /// <summary>
    /// 计算文件的SHA256校验和（使用 BouncyCastle 实现以确保 AOT 兼容性）
    /// </summary>
    private static string ComputeFileChecksum(string filePath)
    {
        var digest = new Sha256Digest();
        var buffer = new byte[65536]; // 64KB 缓冲区
        using var fileStream = new FileStream(filePath, FileMode.Open, FileAccess.Read, System.IO.FileShare.Read);
        int bytesRead;
        while ((bytesRead = fileStream.Read(buffer, 0, buffer.Length)) > 0)
        {
            digest.BlockUpdate(buffer, 0, bytesRead);
        }
        var hashBytes = new byte[digest.GetDigestSize()];
        digest.DoFinal(hashBytes, 0);
        return Convert.ToHexString(hashBytes);
    }

    private async Task OnReceiverCancelled(Stream stream, FileTransferInfo transferInfo)
    {
        // 传输被取消
        transferInfo.Status = TransferStatus.Cancelled;
        OnTransferCompleted?.Invoke(transferInfo, "传输被接收方取消");       

        // 发送取消响应给发送方
        try
        {
            await SendErrorResponseAsync(transferInfo.TransferId, stream, "传输被接收方取消", _cts.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 忽略发送取消响应的异常
        }
    }

    /// <summary>
    /// 发送响应
    /// </summary>
    private static async Task SendResponseAsync(Stream stream, TransferResponse response, CancellationToken cancellationToken = default)
    {
        var responseJson = JsonSerializer.Serialize(response, SourceGenerationContext.Default.TransferResponse);
        var responseBytes = System.Text.Encoding.UTF8.GetBytes(responseJson);
        var headerBytes = BitConverter.GetBytes(responseBytes.Length);

        await stream.WriteAsync(headerBytes, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(responseBytes, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 发送错误响应
    /// </summary>
    private static async Task SendErrorResponseAsync(string transferId,Stream stream, string message, CancellationToken cancellationToken)
    {
        var response = new TransferResponse
        {
            TransferId = transferId,
            Accepted = false,
            Message = message
        };
        await SendResponseAsync(stream, response, cancellationToken).ConfigureAwait(false);
    }

    #endregion

    #region 文本消息

    /// <summary>
    /// 生成文本消息在传输列表 / 历史记录里显示的摘要（单行、无路径字符）。
    /// </summary>
    internal static string BuildMessageSummary(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "文本消息";
        }

        var singleLine = text
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Replace('\t', ' ')
            .Replace('/', ' ')
            .Replace('\\', ' ')
            .Replace(':', ' ')
            .Replace('\0', ' ')
            .Trim();

        if (singleLine.Length > 24)
        {
            singleLine = singleLine[..24] + "…";
        }

        return string.IsNullOrWhiteSpace(singleLine) ? "文本消息" : singleLine;
    }

    /// <summary>
    /// 接收一条原生文本消息：免确认、不落盘，直接进传输列表 / 历史并回复成功。
    /// 内容随请求 JSON 一起到达，不需要后续的数据帧与校验和帧。
    /// </summary>
    private async Task HandleSendTextMessageRequest(
        Stream stream,
        TransferRequest request,
        CancellationToken cancellationToken)
    {
        var text = request.Message ?? string.Empty;
        var size = request.FileSize > 0 ? request.FileSize : System.Text.Encoding.UTF8.GetByteCount(text);

        var info = new FileTransferInfo
        {
            TransferId = request.TransferId,
            FileName = BuildMessageSummary(text),
            FileSize = size,
            TransferredSize = size,
            Status = TransferStatus.Completed,
            SenderId = request.SenderId,
            SenderDeviceName = request.SenderDeviceName,
            ReceiverId = request.ReceiverId,
            Direction = TransferDirection.Receive,
            IsMessage = true,
            MessageText = text
        };

        _logger.LogInformation("收到文本消息: {Length} 字节，来自 {Sender}", size, request.SenderId);

        // 先回 ACK：文本消息免确认，接收端已经「完成」了。
        // 若先通知 UI，任何一个订阅者抛异常都会让发送端读不到响应、把成功误判成失败。
        await SendResponseAsync(stream, new TransferResponse
        {
            TransferId = request.TransferId,
            Accepted = true,
            Message = "文本消息已接收"
        }, cancellationToken).ConfigureAwait(false);

        try
        {
            // 再更新界面条目 + 写历史（Manager 订阅 OnTransferCompleted）
            OnTransferRequestSendAndReceive?.Invoke(info);
            OnTransferCompleted?.Invoke(info, null);
        }
        catch (Exception ex)
        {
            // UI 层异常不能影响协议握手与历史记录之外的流程
            _logger.LogWarning(ex, "通知 UI 文本消息失败");
        }
    }

    /// <summary>
    /// 发送一条原生文本消息：单个请求携带全文，对端免确认直接完成（不产生文件）。
    /// 与旧版客户端不兼容（旧端不认识该请求类型），两端需同时升级。
    /// </summary>
    public async Task<bool> SendTextMessageAsync(string text, DeviceInfo targetDevice, string senderId, string? senderDeviceName = null)
    {
        if (text is null)
        {
            return false;
        }

        var transferId = Guid.NewGuid().ToString();
        var size = System.Text.Encoding.UTF8.GetByteCount(text);
        var info = new FileTransferInfo
        {
            TransferId = transferId,
            FileName = BuildMessageSummary(text),
            FileSize = size,
            TransferredSize = 0,
            Status = TransferStatus.Pending,
            SenderId = senderId,
            SenderDeviceName = senderDeviceName,
            ReceiverId = targetDevice.DeviceId,
            Direction = TransferDirection.Send,
            IsMessage = true,
            MessageText = text
        };

        OnTransferRequestSendAndReceive?.Invoke(info);

        Stream? stream = null;
        try
        {
            using var userCts = new CancellationTokenSource();
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(REQUEST_TIMEOUT_MS));
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, userCts.Token, timeoutCts.Token);
            _transferCancellationTokens[transferId] = userCts;

            using var client = new TcpClient();
            await client.ConnectAsync(targetDevice.IpAddress, targetDevice.Port, cts.Token).ConfigureAwait(false);

            stream = client.GetStream();
            if (_tlsEnabled && targetDevice.SupportsTls)
            {
                stream = await UpgradeOutboundStreamToTlsAsync(stream, targetDevice.DeviceId, cts.Token)
                    .ConfigureAwait(false);
            }

            var request = new TransferRequest
            {
                Type = TransferRequestType.SendTextMessage,
                TransferId = transferId,
                FileName = info.FileName,
                FileSize = size,
                SenderId = senderId,
                ReceiverId = targetDevice.DeviceId,
                SenderDeviceName = senderDeviceName,
                Message = text
            };

            await SendRequestAsync(stream, request, cts.Token).ConfigureAwait(false);

            // 文本消息是「免确认」的轻量消息：请求完整写出即视为送达。
            // ACK 只用于识别明确的拒绝；对端不回 ACK（旧版本不认识该请求类型、
            // 或接收端回完就断开）不能再把发送结果误判成失败，否则历史里会固定出现「失败」。
            TransferResponse? response = null;
            try
            {
                using var ackCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                ackCts.CancelAfter(TimeSpan.FromSeconds(3));
                response = await ReceiveResponseAsync(stream, ackCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cts.IsCancellationRequested)
            {
                _logger.LogDebug("文本消息未收到 ACK（对端可能运行旧版本），按已发出处理");
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "读取文本消息 ACK 失败，按已发出处理");
            }

            if (response is { Accepted: false })
            {
                info.Status = TransferStatus.Cancelled;
                OnTransferCompleted?.Invoke(info, response.Message ?? "接收方未接受文本消息");
                return false;
            }

            if (response is null)
            {
                _logger.LogInformation("文本消息已发出（对端未回 ACK）: {TransferId}", transferId);
            }

            info.TransferredSize = size;
            info.Status = TransferStatus.Completed;
            OnTransferCompleted?.Invoke(info, null);
            return true;
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("发送文本消息已取消或超时");
            info.Status = TransferStatus.Cancelled;
            OnTransferCompleted?.Invoke(info, "发送文本消息已取消或超时");
            return false;
        }
        catch (AuthenticationException ex)
        {
            // TOFU 指纹不匹配时 SslStream 会拒绝远端证书；UI 已收到「证书指纹不一致」告警，
            // 这里只补一条简短日志，不再把整段握手调用栈写进日志。
            _logger.LogWarning("与目标 {Device} 的 TLS 证书校验失败: {Reason}", targetDevice.DeviceId, ex.Message);
            info.Status = TransferStatus.Failed;
            OnTransferCompleted?.Invoke(info, "TLS 证书校验失败");
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "发送文本消息失败");
            info.Status = TransferStatus.Failed;
            OnTransferCompleted?.Invoke(info, $"异常: {ex.Message}");
            return false;
        }
        finally
        {
            _transferCancellationTokens.TryRemove(transferId, out _);
            if (stream is not null)
            {
                try { await stream.DisposeAsync().ConfigureAwait(false); } catch (Exception) { }
            }
        }
    }

    #endregion

    #region 发送文件

    /// <summary>
    /// 发送文件到指定设备。
    /// </summary>
    /// <param name="filePath">本地文件路径。</param>
    /// <param name="targetDevice">目标设备。</param>
    /// <param name="senderId">发送方设备 ID。</param>
    /// <param name="relativePath">文件夹传输时的相对路径（如 <c>相册/2024/a.jpg</c>），单文件传 null。</param>
    /// <param name="fileNameOverride">对端看到的文件名（用于文本消息这类本地临时文件名不同的场景）。</param>
    public async Task<bool> SendFileAsync(
        string filePath,
        DeviceInfo targetDevice,
        string senderId,
        string? relativePath = null,
        string? fileNameOverride = null,
        CancellationToken cancellationToken = default)
    {
        string? transferId = null;
        CancellationTokenSource? userCts = null;
        CancellationTokenSource? timeoutCts = null;
        FileTransferInfo? transferInfo = null;
        Stream? stream = null;
        try
        {
            if (!File.Exists(filePath))
            {
                _logger.LogWarning("文件不存在: {Path}", filePath);
                return false;
            }

            var fileInfo = new FileInfo(filePath);
            var displayName = string.IsNullOrWhiteSpace(fileNameOverride)
                ? fileInfo.Name
                : FileNameHelper.SanitizeFileName(fileNameOverride);

            transferId = Guid.NewGuid().ToString();           

            transferInfo = new FileTransferInfo
            {
                TransferId = transferId,
                FileName = displayName,
                FileSize = fileInfo.Length,
                SenderId = senderId,
                ReceiverId = targetDevice.DeviceId,
                Status = TransferStatus.Pending,
                Direction = TransferDirection.Send,
                RelativePath = string.IsNullOrWhiteSpace(relativePath) ? null : relativePath,
                // 发送侧记住源文件绝对路径，供「发送历史」打开文件/定位使用
                FilePath = fileNameOverride is null ? filePath : null,
            };

            OnTransferRequestSendAndReceive?.Invoke(transferInfo);

            userCts = new CancellationTokenSource();
            _transferCancellationTokens[transferId] = userCts;
            timeoutCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(REQUEST_TIMEOUT_MS));
            // 把调用方（发送队列 / 用户取消）的令牌并入：此前 queue.Cancel() 只能阻止
            // 「还没开始」的文件，正在等待对端响应的传输完全感知不到取消，任务会一直挂到
            // 超时，且取消的发送在历史里查无记录。
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(
                _cts.Token, userCts.Token, timeoutCts.Token, cancellationToken))
            {
                using var client = new TcpClient();
                // 连接到目标设备，添加超时
                await client.ConnectAsync(targetDevice.IpAddress, targetDevice.Port, cts.Token).ConfigureAwait(false);
                using (stream = client.GetStream())
                {
                    // 双方均启用 TLS 时升级到 SslStream（双向认证 + TOFU 校验对端证书）；
                    // 否则保持裸 TCP，向后兼容未启用 TLS 的旧版本对端。
                    if (_tlsEnabled && targetDevice.SupportsTls)
                    {
                        stream = await UpgradeOutboundStreamToTlsAsync(stream, targetDevice.DeviceId, cts.Token).ConfigureAwait(false);
                    }

                    // 发送文件请求
                    var request = new TransferRequest
                    {
                        Type = TransferRequestType.SendFileRequest,
                        TransferId = transferId,
                        FileName = displayName,
                        FileSize = fileInfo.Length,
                        SenderId = senderId,
                        ReceiverId = targetDevice.DeviceId,
                        RelativePath = transferInfo.RelativePath,
                    };

                    await SendRequestAsync(stream, request, cts.Token).ConfigureAwait(false);

                    // 接收响应
                    var response = await ReceiveResponseAsync(stream, cts.Token).ConfigureAwait(false);

                    if (response?.Accepted ?? false)
                    {
                        // 发送文件数据，增加文件传输的超时时间
                        // 初始设置超时，后续会根据进度更新重置
                        timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(REQUEST_TIMEOUT_MS));
                        // 断点续传：接收端已有多少字节，就从那里开始发（旧接收端返回 0）
                        var resumeOffset = response.ResumeOffset > 0 && response.ResumeOffset < fileInfo.Length
                            ? response.ResumeOffset
                            : 0;

                        if (resumeOffset > 0)
                        {
                            transferInfo.TransferredSize = resumeOffset;
                            _logger.LogInformation("断点续传：已有 {Offset} 字节，从该处继续发送", resumeOffset);
                        }


                        var (dataSent, preReadResponse) = await SendFileDataAsync(stream, filePath, transferInfo, timeoutCts, resumeOffset, cancellationToken: cts.Token).ConfigureAwait(false);
                        //发送流程未被接收方取消
                        if (dataSent)
                        {
                            if (cts.IsCancellationRequested)
                            {
                                //发送方自行取消
                                if (userCts.IsCancellationRequested)
                                {
                                    await OnSenderCancelled(transferInfo, false).ConfigureAwait(false);
                                }
                                //发送方超时自行取消
                                if (timeoutCts.IsCancellationRequested)
                                {
                                    await OnSenderCancelled(transferInfo, true).ConfigureAwait(false);
                                }
                                return false;
                            }
                            else
                            {
                                // 接收完成响应：优先使用监听任务提前读到的响应，避免重复读取被阻塞
                                response = preReadResponse ?? await ReceiveResponseAsync(stream, cts.Token).ConfigureAwait(false);

                                if (response?.Accepted ?? false)
                                {
                                    transferInfo.Status = TransferStatus.Completed;
                                    OnTransferCompleted?.Invoke(transferInfo, null);
                                    return true;
                                }
                                else
                                {
                                    _logger.LogWarning("文件传输被接收方拒绝: {Message}", response?.Message);
                                }
                            }
                        }
                    }
                    else
                    {
                        _logger.LogWarning("文件请求被接收方拒绝: {Message}", response?.Message);
                    }
                }
            }

            transferInfo.Status = TransferStatus.Cancelled;
            OnTransferCompleted?.Invoke(transferInfo, "传输被接收方拒绝");
            return false;
        }
        catch (OperationCanceledException)
        {
            // 发送方自行取消 / 超时。无论取消发生在哪个阶段（连接建立前 / 等待确认 / 传输中），
            // 都要置为 Cancelled 并触发完成事件，否则这次取消的发送在历史里查无记录。
            if (transferInfo is not null && transferInfo.Status is not TransferStatus.Completed)
            {
                var cancelledByUser = userCts?.IsCancellationRequested == true
                    || cancellationToken.IsCancellationRequested;
                transferInfo.Status = TransferStatus.Cancelled;
                OnTransferCompleted?.Invoke(
                    transferInfo,
                    cancelledByUser ? "传输被发送方取消" : "传输超时");
            }
            return false;
        }
        catch (IOException ex) when (IsConnectionReset(ex))
        {
            _logger.LogWarning("连接被接收方中断: {Message}", ex.Message);
            if (transferInfo != null)
            {
                transferInfo.Status = TransferStatus.Failed;
                OnTransferCompleted?.Invoke(transferInfo, "连接被接收方中断");
            }
            return false;
        }
        catch (AuthenticationException ex)
        {
            // 同上：证书不匹配属于「已向用户告警」的预期拒绝，避免重复的错误堆栈
            _logger.LogWarning("与目标 {Device} 的 TLS 证书校验失败: {Reason}", targetDevice.DeviceId, ex.Message);
            if (transferInfo is not null)
            {
                transferInfo.Status = TransferStatus.Failed;
                OnTransferCompleted?.Invoke(transferInfo, "TLS 证书校验失败");
            }
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "文件传输失败");
            if (transferInfo != null)
            {
                transferInfo.Status = TransferStatus.Failed;
                OnTransferCompleted?.Invoke(transferInfo, $"异常: " + ex.Message);
            }
            return false;
        }
        finally
        {
            // 清理资源
            if (transferId != null)
            {
                _transferCancellationTokens.TryRemove(transferId, out _);
                _lastProgressValues.TryRemove(transferId, out _);
                userCts?.Dispose();
                timeoutCts?.Dispose();
                stream?.Dispose();
            }
        }
    }

    private async Task OnSenderCancelled(FileTransferInfo transferInfo, bool isTimeout = false)
    {
        transferInfo.Status = TransferStatus.Cancelled;
        OnTransferCompleted?.Invoke(transferInfo, isTimeout ? "传输超时" : "传输被发送方取消");
    }

    /// <summary>
    /// 发送文件数据（基于 Channel&lt;T&gt; 的生产者-消费者模型 + 并发响应监听）
    /// <para>生产者：从文件读取数据块写入有界 Channel（满时等待 → 天然背压）。</para>
    /// <para>消费者（主流程）：从 Channel 读出并写入网络。</para>
    /// <para>监听任务：与写入并发地读取接收方响应（TCP 全双工），替换原 50ms 轮询。</para>
    /// <para>关键设计：消费者完成后【等待】监听任务自然完成，而非取消它。
    /// 接收方在收完数据并校验后发送完成响应，监听任务读取该响应并缓存供上层使用；
    /// 这避免了"取消正在读取的 ReadAsync 导致已消费字节丢失、损坏流"的竞争问题，
    /// 且不依赖 DataAvailable（因此兼容 SslStream，为 TLS 加密传输铺路）。</para>
    /// </summary>
    /// <param name="stream"></param>
    /// <param name="filePath"></param>
    /// <param name="transferInfo"></param>
    /// <param name="cancellationToken"></param>
    /// <param name="timeoutCts">超时取消令牌源，用于在进度更新时重置</param>
    /// <returns>(DataSent, PreReadResponse)：DataSent=true 表示数据已发完或自行取消，false 表示接收方取消；
    /// PreReadResponse 为监听任务读到的完成响应（避免上层重复读取被阻塞），null 表示需上层自行读取或已取消。</returns>
    private async Task<(bool DataSent, TransferResponse? PreReadResponse)> SendFileDataAsync(Stream stream, string filePath, FileTransferInfo transferInfo, CancellationTokenSource? timeoutCts = null, long startOffset = 0, CancellationToken cancellationToken = default)
    {
        transferInfo.Status = TransferStatus.Transferring;
        // 触发传输进度事件，通知UI状态变化
        OnTransferProgressUpdated?.Invoke(transferInfo);

        // 发送文件数据请求头
        var request = new TransferRequest
        {
            Type = TransferRequestType.SendFileData,
            TransferId = transferInfo.TransferId,
            FileName = transferInfo.FileName,
            FileSize = transferInfo.FileSize,
            SenderId = transferInfo.SenderId,
            ReceiverId = transferInfo.ReceiverId,
            StartOffset = startOffset
        };
        await SendRequestAsync(stream, request, cancellationToken).ConfigureAwait(false);


        // 有界 Channel 提供背压：生产者读文件，消费者写网络，容量4使读写可重叠且不爆内存
        var channel = Channel.CreateBounded<(byte[] Buffer, int Length)>(
            new BoundedChannelOptions(SendChannelCapacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = true
            });

        // 链接令牌：监听任务检测到接收方取消时停止生产/消费；上层取消/超时也会经此传播
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        // 监听任务：并发读取接收方响应（TCP/SslStream 全双工，与 WriteAsync 不冲突）
        // 原实现每轮用 50ms 超时轮询，此处改为常驻阻塞读，响应更快且无忙等。
        // 读到取消响应 → 标记并停止；读到完成响应 → 缓存供上层使用，避免上层重复读取被阻塞。
        var receiverCancelled = false;
        TransferResponse? preReadResponse = null;
        var monitorTask = Task.Run(async () =>
        {
            try
            {
                var response = await ReceiveResponseAsync(stream, linkedCts.Token).ConfigureAwait(false);
                if (response != null && response.Accepted == false)
                {
                    // 接收方取消：触发用户取消令牌，停止生产/消费
                    receiverCancelled = true;
                    if (_transferCancellationTokens.TryGetValue(transferInfo.TransferId, out var userCts))
                    {
                        userCts?.Cancel();
                                //cancellationToken.ThrowIfCancellationRequested();
                    }
                    linkedCts.Cancel();
                }
                else if (response != null)
                {
                    // 非取消响应（即完成响应）：缓存供上层使用
                    preReadResponse = response;
                }
            }
            catch (OperationCanceledException)
            {
                // 上层取消/超时传播，未读到响应（或处于错误路径，上层不再读取流）
            }
            catch (Exception)
            {
                // 监听异常（如连接重置）不在此处中断，由消费者的 WriteAsync 抛出后统一处理
            }
        }, cancellationToken);

        byte[]? hash = null;
        // 生产者：从文件读取数据块写入 Channel，缓冲区从 ArrayPool 租用
        var producerTask = Task.Run(async () =>
        {
            try
            {
                using var sha256 = SHA256.Create();
                using var fileStream = new FileStream(filePath, FileMode.Open, FileAccess.Read, System.IO.FileShare.Read, BUFFER_SIZE, useAsync: true);
                // 断点续传：先对已发送的前缀做哈希（校验和覆盖整个文件），再从起点继续发送
                if (startOffset > 0)
                {
                    var prefixBuffer = new byte[BUFFER_SIZE];
                    var remainingPrefix = startOffset;
                    while (remainingPrefix > 0)
                    {
                        var toRead = (int)Math.Min(prefixBuffer.Length, remainingPrefix);
                        var read = await fileStream.ReadAsync(prefixBuffer.AsMemory(0, toRead), linkedCts.Token).ConfigureAwait(false);
                        if (read == 0)
                        {
                            break;
                        }

                        sha256.TransformBlock(prefixBuffer, 0, read, null, 0);
                        remainingPrefix -= read;
                    }
                }

                while (true)
                {
                    byte[]? buffer = null;
                    bool handedOver = false;
                    try
                    {
                        buffer = ArrayPool<byte>.Shared.Rent(BUFFER_SIZE);
                        int bytesRead = await fileStream.ReadAsync(buffer, linkedCts.Token);
                        if (bytesRead == 0) break;   // 注意此处直接 break，需在 finally 中归还

                        sha256.TransformBlock(buffer, 0, bytesRead, null, 0);
                        await channel.Writer.WriteAsync((buffer, bytesRead), linkedCts.Token);
                        handedOver = true;   // 移交成功，不再归还
                    }
                    catch (OperationCanceledException)
                    {
                        // 取消时 break，但 buffer 由 finally 统一归还
                        break;
                    }
                    finally
                    {
                        if (!handedOver && buffer != null)
                            ArrayPool<byte>.Shared.Return(buffer);
                    }
                }
                sha256.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                hash = sha256.Hash;
            }
            catch (Exception ex)
            {
                channel.Writer.TryComplete(ex);
                return;
            }
            channel.Writer.TryComplete();
        }, cancellationToken);

        // 消费者（主流程）：从 Channel 读出并写入网络
        var totalBytesRead = startOffset;
        try
        {
            await foreach (var (buffer, length) in channel.Reader.ReadAllAsync(linkedCts.Token).ConfigureAwait(false))
            {
                try
                {
                    await stream.WriteAsync(buffer.AsMemory(0, length), linkedCts.Token).ConfigureAwait(false);
                }
                catch
                {
                    throw;
                }
                finally
                {
                    // 无论写入成功或取消，都归还缓冲区
                    ArrayPool<byte>.Shared.Return(buffer);
                }
                totalBytesRead += length;
                Interlocked.Add(ref _totalBytesSent, length);

                // 更新进度，传递timeoutCts以便在进度更新时重置超时
                UpdateTransferProgress(transferInfo, totalBytesRead, timeoutCts);
            }

            if (totalBytesRead >= transferInfo.FileSize && hash != null)
            {
                var checksumRequest = new TransferRequest
                {
                    Type = TransferRequestType.FileChecksum,
                    TransferId = transferInfo.TransferId,
                    FileName = transferInfo.FileName,
                    FileSize = transferInfo.FileSize,
                    SenderId = transferInfo.SenderId,
                    ReceiverId = transferInfo.ReceiverId,
                    Checksum = Convert.ToHexString(hash)
                };
                await SendRequestAsync(stream, checksumRequest, cancellationToken).ConfigureAwait(false);
                _logger.LogDebug("发送文件校验请求: {Checksum}", checksumRequest.Checksum);
            }
        }
        catch (OperationCanceledException)
        {
            // 取消（本地取消或接收方取消），由返回值与上层判断来源
        }
        catch (Exception ex) when (ex is not ChannelClosedException) // 捕获所有其他异常
        {
            // 关键修复：网络异常导致消费者失败，立即取消所有关联任务
            _logger.LogError(ex, "消费者写入网络失败，正在取消整个传输");
            linkedCts.Cancel(); // 触发生产者 WriteAsync 取消，触发监听任务取消
            throw; // 继续向上抛出异常
        }
        catch (ChannelClosedException ex) when (ex.InnerException != null)
        {
            _logger.LogError(ex, "Channel 已关闭，可能是生产者异常导致");
            // 生产者异常，同样取消监听任务（防止泄漏）
            linkedCts.Cancel();
            // 生产者异常导致 Channel 关闭，向上抛出原始异常
            throw ex.InnerException;
        }

        // 等待生产者完成
        try
        {
            await producerTask.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "读取文件 {Path} 失败", filePath);
        }

        // 等待监听任务【自然完成】：接收方在收完数据并校验后发送完成响应，监听任务会读到它。
        // 不主动取消监听，避免取消正在进行的 ReadAsync 导致已消费字节丢失、损坏流。
        // 正常完成路径：监听读到完成响应 → preReadResponse 由上层使用（等价于上层原本的 ReceiveResponseAsync）。
        // 错误/超时路径：linkedCts 经上层取消传播，监听抛 OCE 退出（此时上层处于取消分支，不再读取流）。
        try
        {
            await monitorTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 监听任务因取消而退出，正常
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "监听任务异常退出");
        }

        return (!receiverCancelled, preReadResponse);
    }

    /// <summary>
    /// 发送请求
    /// </summary>
    private static async Task SendRequestAsync(Stream stream, TransferRequest request, CancellationToken cancellationToken = default)
    {
        var requestJson = JsonSerializer.Serialize(request, SourceGenerationContext.Default.TransferRequest);
        var requestBytes = System.Text.Encoding.UTF8.GetBytes(requestJson);
        var headerBytes = BitConverter.GetBytes(requestBytes.Length);

        await stream.WriteAsync(headerBytes, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(requestBytes, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 接收响应
    /// </summary>
    private async Task<TransferResponse?> ReceiveResponseAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        var headerBytes = await ReadBytesAsync(stream, 4, cancellationToken).ConfigureAwait(false);
        // ReadBytesAsync 在 EOF 时会返回「短包」；直接 BitConverter.ToInt32 会抛
        // ArgumentOutOfRangeException(startIndex)，把一次正常的连接关闭误报成异常失败
        if (headerBytes.Length < 4)
        {
            _logger.LogWarning("接收响应时连接已关闭（只读到 {Count}/4 字节头）", headerBytes.Length);
            return null;
        }

        var headerLength = BitConverter.ToInt32(headerBytes, 0);
        if (headerLength <= 0 || headerLength > 10 * 1024 * 1024)
        {
            _logger.LogWarning("无效的响应头长度: {Length}", headerLength);
            return null;
        }

        var responseBytes = await ReadBytesAsync(stream, headerLength, cancellationToken).ConfigureAwait(false);
        if (responseBytes.Length < headerLength)
        {
            _logger.LogWarning("接收响应时连接被提前关闭（{Read}/{Total} 字节）", responseBytes.Length, headerLength);
            return null;
        }

        try
        {
            var responseJson = System.Text.Encoding.UTF8.GetString(responseBytes);
            return JsonSerializer.Deserialize<TransferResponse>(responseJson, SourceGenerationContext.Default.TransferResponse);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "响应 JSON 解析失败");
            return null;
        }
    }
    #endregion

    /// <summary>
    /// 读取指定长度的字节
    /// </summary>
    private static async Task<byte[]> ReadBytesAsync(Stream stream, int length, CancellationToken cancellationToken = default)
    {
        var buffer = new byte[length];
        var totalBytesRead = 0;

        while (totalBytesRead < length)
        {
            var bytesRead = await stream.ReadAsync(buffer.AsMemory(totalBytesRead, length - totalBytesRead), cancellationToken).ConfigureAwait(false);
            if (bytesRead == 0)
                return buffer[..totalBytesRead]; // EOF reached before reading the requested length

            totalBytesRead += bytesRead;
        }

        return buffer;
    }

    private void UpdateTransferProgress(FileTransferInfo transferInfo, long totalBytesRead, CancellationTokenSource? timeoutCts = null)
    {
        // 更新进度
        transferInfo.TransferredSize = totalBytesRead;

        // 计算瞬时传输速率（基于上次采样）
        var now = DateTime.UtcNow;
        if (_lastRateSamples.TryGetValue(transferInfo.TransferId, out var sample))
        {
            var elapsedSec = (now - sample.Time).TotalSeconds;
            if (elapsedSec > 0)
            {
                transferInfo.TransferRateBytesPerSec = (long)((totalBytesRead - sample.Bytes) / elapsedSec);
            }
        }
        else
        {
            transferInfo.StartTime = now;
        }
        _lastRateSamples[transferInfo.TransferId] = (now, totalBytesRead);

        // 计算当前进度百分比
        double currentProgress = transferInfo.ProgressPercentage;

        // 获取上次进度值，如果不存在则默认为-1
        _lastProgressValues.TryGetValue(transferInfo.TransferId, out double lastProgress);

        // 只有当进度变化超过0.5%时才触发事件
        if (Math.Abs(currentProgress - lastProgress) >= PROGRESS_THRESHOLD || lastProgress < 0)
        {
            OnTransferProgressUpdated?.Invoke(transferInfo);
            _lastProgressValues[transferInfo.TransferId] = currentProgress;

            // 重置超时时间，只要有进度更新就不触发超时
            timeoutCts?.CancelAfter(TimeSpan.FromMilliseconds(REQUEST_TIMEOUT_MS));
        }
    }

    /// <summary>
    /// 原子递增某IP的连接计数，返回递增后的值
    /// </summary>
    private int IncrementIpCount(string ip)
    {
        return _ipConnectionCounts.AddOrUpdate(ip, 1, (_, c) => c + 1);
    }

    /// <summary>
    /// 原子递减某IP的连接计数（不低于0）
    /// </summary>
    private void DecrementIpCount(string ip)
    {
        _ipConnectionCounts.AddOrUpdate(ip, 0, (_, c) => c > 0 ? c - 1 : 0);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!_disposedValue)
        {
            if (disposing)
            {
                // TODO: 释放托管状态(托管对象)
                Stop();
                _cts.Dispose();
                _connectionSemaphore.Dispose();
            }

            // TODO: 释放未托管的资源(未托管的对象)并重写终结器
            // TODO: 将大型字段设置为 null
            _disposedValue = true;
        }
    }

    // // TODO: 仅当“Dispose(bool disposing)”拥有用于释放未托管资源的代码时才替代终结器
    // ~TcpFileTransferService()
    // {
    //     // 不要更改此代码。请将清理代码放入“Dispose(bool disposing)”方法中
    //     Dispose(disposing: false);
    // }

    public void Dispose()
    {
        // 不要更改此代码。请将清理代码放入“Dispose(bool disposing)”方法中
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }
}
