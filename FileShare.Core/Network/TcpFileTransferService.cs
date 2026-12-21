using System;
using System.Buffers;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FileShare.Core.Common;
using FileShare.Core.Crypto;
using FileShare.Core.Models;
using FileShare.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FileShare.Core.Network;

/// <summary>
/// TCP文件传输服务
/// </summary>
/// <remarks>
/// 只负责「编排」：接受连接、分派请求、串起一次传输的生命周期。
/// 具体职责已拆分到 <see cref="ConnectionLimiter"/>（并发限额）、<see cref="ReceiveTransferRegistry"/>（传输状态）、
/// <see cref="ReceiveFileStore"/>（落点与续传判定）、<see cref="TransferProgressTracker"/>（进度与速率）、
/// <see cref="TransferRateLimiter"/>（发送限速）、<see cref="TlsTransferChannel"/>（TLS 握手与指纹校验）、
/// <see cref="TransferFrameCodec"/>（帧编解码）。
/// 传输链路按方向拆分到 partial 文件：
/// <c>TcpFileTransferService.Receive.cs</c>（接收）、<c>TcpFileTransferService.Send.cs</c>（发送）、
/// <c>TcpFileTransferService.Text.cs</c>（文本消息）。
/// </remarks>
public partial class TcpFileTransferService : IFileTransferService
{
    private const int BUFFER_SIZE = 65536; // 64KB缓冲区
    private static readonly SearchValues<char> InvalidFileNameChars = SearchValues.Create(new[] { '/', '\\', ':', '\0' });
    private const int REQUEST_TIMEOUT_MS = 60000; // 请求超时时间（60秒）
    private const int WAIT_CHECKSUM_TIMEOUT_MS = 60000; // 等待超时时间（60秒）
    private const long MaxFileSize = 100L * 1024 * 1024 * 1024; // 100GB
    private const int MaxConcurrentConnections = 50; // 最大并发连接数
    private const int MaxConnectionsPerIp = 10; // 单个IP最大并发连接数
    private const int ReadTimeoutMs = 30000; // 读取操作超时时间
    private const int DefaultGracefulShutdownTimeoutMs = 3000; // 优雅关闭默认等待时间
    private const int SendChannelCapacity = 4; // 发送管道容量（提供背压 + 读写重叠）
    private const int AcceptBackoffMinMs = 50; // accept 失败后的最小退避间隔
    private const int AcceptBackoffMaxMs = 1000; // accept 失败后的最大退避间隔
    private const int AcceptFailureLimit = 100; // 连续 accept 失败上限（超过后判定监听器失效）
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromMilliseconds(REQUEST_TIMEOUT_MS);

    private readonly int _port;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts;
    private readonly ConnectionLimiter _connectionLimiter;
    private readonly ReceiveTransferRegistry _registry;
    private readonly TransferProgressTracker _progress;
    private readonly TransferRateLimiter _rateLimiter;
    private readonly TlsTransferChannel _tls;
    private readonly ReceiveFileStore _fileStore;
    private readonly ILogger<TcpFileTransferService> _logger;
    private readonly Lock _activeTransfersGate = new();
    private int _activeTransfers; // 当前活跃传输数量（受 _activeTransfersGate 保护）
    private TaskCompletionSource? _idleSignal; // 活跃传输归零时完成，用于优雅关闭的异步唤醒
    private long _totalBytesSent; // 累计发送字节数
    private long _totalBytesReceived; // 累计接收字节数
    private bool _disposedValue;
    private volatile bool _isStopping;

    /// <summary>当前活跃连接/传输数量（诊断与测试用）。</summary>
    internal int ActiveTransfers
    {
        get
        {
            lock (_activeTransfersGate)
            {
                return _activeTransfers;
            }
        }
    }

    /// <summary>累计发送字节数</summary>
    public long TotalBytesSent => Interlocked.Read(ref _totalBytesSent);

    /// <summary>累计接收字节数</summary>
    public long TotalBytesReceived => Interlocked.Read(ref _totalBytesReceived);

    /// <summary>是否启用 TLS 加密传输</summary>
    public bool TlsEnabled => _tls.IsEnabled;

    /// <summary>
    /// 证书指纹信任库（仅启用 TLS 时非空）。UI 可订阅其中的首次信任 / 指纹不一致事件。
    /// </summary>
    public FingerprintStore? FingerprintStore => _tls.FingerprintStore;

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
        int rateLimitKBps = 0,
        CryptoManager? cryptoManager = null)
    {
        _port = port;
        _listener = new TcpListener(IPAddress.Any, port);
        _cts = new CancellationTokenSource();
        _logger = loggerFactory?.CreateLogger<TcpFileTransferService>() ?? NullLogger<TcpFileTransferService>.Instance;
        _connectionLimiter = new ConnectionLimiter(MaxConcurrentConnections, MaxConnectionsPerIp, _logger);
        _registry = new ReceiveTransferRegistry();
        _progress = new TransferProgressTracker();
        _rateLimiter = new TransferRateLimiter(rateLimitKBps > 0 ? rateLimitKBps * 1024 : 0);
        _fileStore = new ReceiveFileStore(directoryService, conflictPolicy, _logger);
        _tls = TlsTransferChannel.Create(tlsEnabled, _logger, cryptoManager);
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
        if (!string.IsNullOrEmpty(savePath) && _registry.TryGet(transferId, out var transferInfo))
        {
            transferInfo.SavePath = savePath;
        }

        _registry.TryCompletePending(transferId, accept);
    }

    /// <summary>
    /// 取消传输
    /// </summary>
    /// <param name="transferId">传输ID</param>
    public void CancelTransfer(string transferId)
    {
        // 处理待处理的传输请求
        _registry.TryCompletePending(transferId, false);

        // 取消正在进行的传输
        _registry.Cancel(transferId);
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
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            _logger.LogWarning(ex, "停止监听器时出错");
        }

        // 取消所有等待用户确认的请求
        _registry.CancelAllPending();

        // 等待活跃传输完成（事件驱动，无轮询；超时后强制取消）
        var activeCount = ActiveTransfers;
        if (activeCount > 0 && gracefulTimeout > TimeSpan.Zero)
        {
            _logger.LogInformation("等待 {Count} 个活跃传输完成（最多 {Timeout}ms）", activeCount, gracefulTimeout.TotalMilliseconds);
            try
            {
                await WaitForIdleAsync().WaitAsync(gracefulTimeout).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                _logger.LogWarning("等待活跃传输超时（{Timeout}ms），强制取消剩余传输", gracefulTimeout.TotalMilliseconds);
            }
        }

        // 强制取消尚未完成的传输，并取消底层取消令牌让驻留连接（例如等待请求头的空连接）立即退出
        _cts.Cancel();
        ForceCancelAllTransfers();
        _logger.LogInformation("文件传输服务已停止");
    }

    /// <summary>登记一个活跃连接；与 <see cref="ExitActiveTransfer"/> 成对调用。</summary>
    private void EnterActiveTransfer()
    {
        lock (_activeTransfersGate)
        {
            _activeTransfers++;
        }
    }

    /// <summary>结束一个活跃连接；归零时唤醒等待优雅关闭的调用方。</summary>
    private void ExitActiveTransfer()
    {
        TaskCompletionSource? idleSignal = null;
        lock (_activeTransfersGate)
        {
            if (_activeTransfers > 0)
            {
                _activeTransfers--;
            }

            if (_activeTransfers == 0)
            {
                idleSignal = _idleSignal;
                _idleSignal = null;
            }
        }

        idleSignal?.TrySetResult();
    }

    /// <summary>返回一个在活跃连接归零时完成的 Task；已空闲时立即完成。</summary>
    private Task WaitForIdleAsync()
    {
        lock (_activeTransfersGate)
        {
            if (_activeTransfers == 0)
            {
                return Task.CompletedTask;
            }

            _idleSignal ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return _idleSignal.Task;
        }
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
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            // 监听器可能未启动或已停止，忽略
        }

        _cts.Cancel();

        // 取消所有等待中的请求
        _registry.CancelAllPending();

        ForceCancelAllTransfers();
    }

    /// <summary>
    /// 强制取消并清理所有传输资源
    /// </summary>
    private void ForceCancelAllTransfers()
    {
        _registry.CancelAll();
        _connectionLimiter.ResetPerIpCounts();
    }

    /// <summary>
    /// 接受连接请求（带全局与每IP并发限制）
    /// </summary>
    private async Task AcceptConnectionsAsync(CancellationToken cancellationToken)
    {
        var consecutiveFailures = 0;

        while (!cancellationToken.IsCancellationRequested && !_isStopping)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                consecutiveFailures = 0;
            }
            catch (Exception ex) when (IsShutdownCancellation(ex))
            {
                // 服务停止 / 应用退出时取消令牌会打断 Accept：
                // .NET 在部分平台把取消包装成 SocketException(125 OperationCanceled)，
                // 属于正常关闭流程，不能记成 Error 吓人。
                _logger.LogDebug(ex, "接受连接已取消（服务停止）");
                break;
            }
            catch (Exception ex)
            {
                // 与上游 accept_resilience 对齐：连接级瞬时错误（对端在握手前 RST/中止）立即重试；
                // 资源耗尽/未知错误指数退避，避免监听器异常时 accept 循环空转占满 CPU；
                // 连续失败达到阈值后判定监听器失效，停止循环而不是无限刷日志。
                consecutiveFailures++;
                if (consecutiveFailures >= AcceptFailureLimit)
                {
                    _logger.LogCritical(ex, "接受连接连续失败 {Count} 次，停止接受新连接", consecutiveFailures);
                    break;
                }

                if (IsTransientAcceptError(ex))
                {
                    _logger.LogDebug(ex, "接受连接出现瞬时错误（第 {Count} 次），立即重试", consecutiveFailures);
                    continue;
                }

                var delayMs = Math.Min(AcceptBackoffMinMs * (1 << Math.Min(consecutiveFailures - 1, 10)), AcceptBackoffMaxMs);
                _logger.LogWarning(ex, "接受连接失败（第 {Count} 次），{Delay}ms 后重试", consecutiveFailures, delayMs);
                try
                {
                    await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                continue;
            }

            // 解析远端IP用于每IP限流；名额不足时直接拒绝
            string? remoteIp = null;
            try
            {
                remoteIp = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString();
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or IOException)
            {
                // 对端在 accept 后立即断开时取不到端点：按无 IP 计入总限额，后续读取会自然失败
                _logger.LogDebug(ex, "读取新连接远端地址失败");
            }

            var lease = _connectionLimiter.TryAcquire(remoteIp);
            if (lease is null)
            {
                CloseQuietly(client);
                continue;
            }

            TcpSocketConfigurator.ConfigureAccepted(client.Client);

            // 注意：这里不把 cancellationToken 传给 Task.Run。若令牌在排队期间已取消，
            // 委托不会执行，finally 中的 lease.Dispose 也不会运行，导致连接名额泄漏。
            _ = Task.Run(async () =>
            {
                try
                {
                    await HandleClientAsync(client, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    lease.Dispose();
                }
            }, CancellationToken.None);
        }
    }

    /// <summary>连接级瞬时错误：对端在 accept 完成前中止/重置，对监听器无影响，可立即重试。</summary>
    internal static bool IsTransientAcceptError(Exception ex) =>
        ex is SocketException
        {
            SocketErrorCode: SocketError.ConnectionAborted
                or SocketError.ConnectionReset
                or SocketError.Interrupted
        };

    /// <summary>关闭一个被拒绝的连接；对端已断开时忽略异常。</summary>
    private void CloseQuietly(TcpClient client)
    {
        try
        {
            client.Close();
            client.Dispose();
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException or IOException)
        {
            _logger.LogDebug(ex, "关闭被拒绝的连接时出错");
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
        string? transferId = null;
        EnterActiveTransfer();
        try
        {
            using (client)
            {
                var rawStream = client.GetStream();
                // 读取超时设置在底层 NetworkStream 上（SslStream 会转发；PrependedStream 不支持该属性，故仅在包装前设置）
                rawStream.ReadTimeout = ReadTimeoutMs;

                // TLS 可选升级：仅在启用 TLS 时探测首字节是否为 TLS ClientHello（0x16 0x03）。
                // 非 TLS（含旧版本客户端的裸 TCP 请求）通过 PrependedStream 回放已读字节，协议帧读写逻辑不变。
                Stream stream = rawStream;
                SslStream? inboundSsl = null;
                if (_tls.IsEnabled)
                {
                    var upgraded = await _tls.UpgradeInboundAsync(rawStream, cancellationToken).ConfigureAwait(false);
                    stream = upgraded.Stream;
                    inboundSsl = upgraded.SslStream;
                }

                try
                {
                    bool tlsPeerValidated = !_tls.IsEnabled; // 未启用 TLS 时无需校验；启用时首条请求后做一次 TOFU
                    while (!cancellationToken.IsCancellationRequested && client.Connected)
                    {
                        try
                        {
                            // 使用读取超时机制替代 DataAvailable 轮询
                            using var readCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                            readCts.CancelAfter(ReadTimeoutMs);

                            var headerBytes = await TransferFrameCodec.ReadExactlyAsync(stream, 4, readCts.Token).ConfigureAwait(false);
                            if (headerBytes.Length < 4) break;

                            var headerLength = BitConverter.ToInt32(headerBytes, 0);
                            if (headerLength <= 0 || headerLength > TransferFrameCodec.MaxFrameBytes)
                            {
                                _logger.LogWarning("无效的请求头长度: {Length}", headerLength);
                                break;
                            }

                            var requestBytes = await TransferFrameCodec.ReadExactlyAsync(stream, headerLength, readCts.Token).ConfigureAwait(false);
                            if (requestBytes.Length == 0) break;

                            var requestJson = Encoding.UTF8.GetString(requestBytes);
                            var request = JsonSerializer.Deserialize<TransferRequest>(requestJson, SourceGenerationContext.Default.TransferRequest);

                            if (request != null)
                            {
                                // 输入校验
                                if (!ValidateRequest(request))
                                {
                                    await TransferFrameCodec.SendErrorResponseAsync(request.TransferId, stream, "无效的请求参数", cancellationToken).ConfigureAwait(false);
                                    break;
                                }

                                string? senderId = request.SenderId;
                                transferId = request.TransferId;

                                // TLS 后置 TOFU 校验：握手时未知对端身份，读出首条请求拿到 SenderId 后再校验其证书指纹。
                                // 仅在首条请求执行一次；指纹不一致视为中间人攻击，中止连接（此时仅泄露文件元数据，未交换文件内容）。
                                if (!tlsPeerValidated && inboundSsl != null && !string.IsNullOrEmpty(senderId))
                                {
                                    if (!_tls.ValidateInboundPeer(inboundSsl, senderId))
                                    {
                                        await TransferFrameCodec.SendErrorResponseAsync(request.TransferId, stream, "证书校验失败", cancellationToken).ConfigureAwait(false);
                                        break;
                                    }
                                    tlsPeerValidated = true;
                                }

                                switch (request.Type)
                                {
                                    case TransferRequestType.SendFileRequest:
                                        await HandleSendFileRequest(stream, request, client.Client, cancellationToken).ConfigureAwait(false);
                                        break;
                                    case TransferRequestType.SendFileData:
                                        if (!await HandleFileData(stream, request, cancellationToken).ConfigureAwait(false))
                                        {
                                            // 数据阶段失败后发送端可能仍在写文件原始字节，继续按帧头读取会把文件数据误当请求头；
                                            // 直接关闭连接，让发送端通过已发出的错误响应感知失败。
                                            return;
                                        }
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
                        catch (Exception ex) when (TlsTransferChannel.IsChannelFailure(ex))
                        {
                            // 证书不匹配 / TLS 记录损坏后，SslStream 已经不可恢复：
                            // 只记一条简洁告警，不再尝试写错误响应、也不继续读，避免同一连接刷屏。
                            _logger.LogWarning("TLS 通道已失效，关闭连接: {Reason}", TlsTransferChannel.FailureReason(ex));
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
                                await TransferFrameCodec.SendResponseAsync(stream, response, cancellationToken).ConfigureAwait(false);
                                _logger.LogInformation("发送错误响应: {Response}", response);
                            }
                            catch (Exception sendEx)
                            {
                                _logger.LogDebug(sendEx, "发送错误响应失败");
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
        catch (Exception ex) when (TlsTransferChannel.IsChannelFailure(ex))
        {
            // 握手阶段被对端拒绝（典型：对端证书指纹不匹配）属于预期拒绝，不再输出完整堆栈
            _logger.LogWarning("TLS 握手被拒绝或通道失效: {Reason}", TlsTransferChannel.FailureReason(ex));
            FailTransferOnDisconnect(transferId, "TLS 握手被拒绝或通道失效");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "处理客户端连接失败");
            FailTransferOnDisconnect(transferId, "连接已关闭");
        }
        finally
        {
            if (!string.IsNullOrEmpty(transferId))
            {
                _registry.Release(transferId);
                _progress.Remove(transferId);
            }

            ExitActiveTransfer();
        }
    }

    /// <summary>连接异常结束时，把对应的传输置为失败并通知上层。</summary>
    private void FailTransferOnDisconnect(string? transferId, string reason)
    {
        if (string.IsNullOrEmpty(transferId))
        {
            return;
        }

        if (!_registry.TryGet(transferId, out var transfer))
        {
            return;
        }

        transfer.Status = TransferStatus.Failed;
        OnTransferCompleted?.Invoke(transfer, reason);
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

    protected virtual void Dispose(bool disposing)
    {
        if (_disposedValue)
        {
            return;
        }

        if (disposing)
        {
            Stop();
            _cts.Dispose();
            _connectionLimiter.Dispose();
        }

        _disposedValue = true;
    }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }
}
