using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Channels;
using FileShare.Crypto;
using LocalSend.Core.Http.DtoV2;
using LocalSend.Core.Http.Server.Common;
using LocalSend.Core.Http.State;
using LocalSend.Core.Json;
using LocalSend.Core.Model;
using LocalSend.Core.Util;

namespace LocalSend.Core.Http.Server.V2;

/// <summary>
/// v2.1 协议的请求处理逻辑，对应 Rust 端 <c>src/http/server/v2.rs</c>。
/// </summary>
/// <remarks>
/// 这一层只关心协议状态机（会话管理、PIN 校验、文件接收），
/// 具体的 HTTP 传输（HttpListener / Kestrel）由 <see cref="LocalSendServer"/> 适配。
/// </remarks>
public sealed class V2Routes
{
    private readonly V2State _state;
    private readonly Func<ClientInfo> _getInfo;

    public V2Routes(V2State state, Func<ClientInfo> getInfo)
    {
        _state = state;
        _getInfo = getInfo;
    }

    /// <summary>
    /// 处理 <c>POST /api/localsend/v2/register</c>。
    /// </summary>
    public async Task<IHttpResponse> RegisterAsync(
        Stream body, RequestClientInfo clientInfo, CancellationToken ct = default)
    {
        var payload = await ReadJsonAsync<RegisterDtoV2>(body, ct).ConfigureAwait(false);

        // TLS 下只信任带有效客户端证书的注册（指纹不可伪造）。
        bool fingerprintValid = clientInfo.CertFingerprint == null
            || payload.Fingerprint.Equals(clientInfo.CertFingerprint, StringComparison.InvariantCultureIgnoreCase);

        if (fingerprintValid)
        {
            await _state.EventTx.Writer.WriteAsync(
                new ServerEventV2.Register { Ip = clientInfo.Ip, Info = payload }, ct).ConfigureAwait(false);
        }

        var info = _getInfo();
        var response = new RegisterResponseDtoV2
        {
            Alias = info.Alias,
            Version = ProtocolVersionV2.Version,
            DeviceModel = info.DeviceModel,
            DeviceType = info.DeviceType,
            Fingerprint = info.Token,
            Download = false
        };
        return new JsonResponse(HttpStatusCode.OK, LsJson.SerializeToUtf8Bytes(response));
    }

    /// <summary>处理 <c>GET /api/localsend/v2/info</c>。</summary>
    public Task<IHttpResponse> InfoAsync(CancellationToken ct = default)
    {
        var info = _getInfo();
        var response = new InfoResponseDtoV2
        {
            Alias = info.Alias,
            Version = ProtocolVersionV2.Version,
            DeviceModel = info.DeviceModel,
            DeviceType = info.DeviceType,
            Fingerprint = info.Token,
            Download = false
        };
        return Task.FromResult<IHttpResponse>(
            new JsonResponse(HttpStatusCode.OK, LsJson.SerializeToUtf8Bytes(response)));
    }

    /// <summary>处理 <c>POST /api/localsend/v2/prepare-upload</c>。</summary>
    public async Task<IHttpResponse> PrepareUploadAsync(
        Stream body, IReadOnlyDictionary<string, string> query, RequestClientInfo clientInfo, CancellationToken ct = default)
    {
        await PinChecker.CheckPinAsync(_state.Pin, _state.PinAttemptsLock, _state.PinAttempts, query, clientInfo.Ip)
            .ConfigureAwait(false);

        var payload = await ReadJsonAsync<PrepareUploadRequestDtoV2>(body, ct).ConfigureAwait(false);
        if (payload.Files.Count == 0)
        {
            throw AppError.BadRequest("No files provided");
        }

        var sessionId = Guid.NewGuid().ToString();

        // 占用唯一的会话槽位。
        SessionStateV2.PendingState? pendingState = null;
        await _state.SessionLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_state.Session != null)
            {
                throw AppError.WithMessage(HttpStatusCode.Conflict, "Blocked by another session");
            }
            pendingState = new SessionStateV2.PendingState { SenderIp = clientInfo.Ip };
            _state.Session = pendingState;
        }
        finally
        {
            _state.SessionLock.Release();
        }
        // 用 try/finally 在异常 / 取消时清理 pending 槽位，对应 Rust 端 PendingSessionGuard。
        bool armed = true;
        try
        {
            var prepareEvent = new ServerEventV2.PrepareUpload
            {
                SessionId = sessionId,
                Ip = clientInfo.Ip,
                Info = payload.Info,
                CertFingerprint = clientInfo.CertFingerprint,
                Files = payload.Files
            };
            await _state.EventTx.Writer.WriteAsync(prepareEvent, ct).ConfigureAwait(false);

            // 等待应用决策期间同时监听发送端断开（取消 / 退出）与服务停止：
            // 发送端断开时不再无限挂起，finally 会清理 pending 槽位并发出 PrepareUploadAborted。
            using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct, pendingState!.CancelSource.Token);
            var decisionTask = prepareEvent.DecisionTx.Task;
            var disconnectTask = WaitForPeerDisconnectAsync(clientInfo.ClientSocket, waitCts.Token);
            var cancelTask = Task.Delay(Timeout.Infinite, waitCts.Token);
            var completed = await Task.WhenAny(decisionTask, disconnectTask, cancelTask).ConfigureAwait(false);
            waitCts.Cancel();

            if (completed != decisionTask)
            {
                var peerDisconnected = completed == disconnectTask && await disconnectTask.ConfigureAwait(false);
                try { await cancelTask.ConfigureAwait(false); } catch (OperationCanceledException) { }
                throw new OperationCanceledException(peerDisconnected ? "发送端在接收确认前取消" : "接收确认已取消");
            }

            try { await disconnectTask.ConfigureAwait(false); } catch (OperationCanceledException) { }
            try { await cancelTask.ConfigureAwait(false); } catch (OperationCanceledException) { }
            var decision = await decisionTask.ConfigureAwait(false);

            HashSet<string> acceptedIds = decision switch
            {
                PrepareUploadDecisionV2.Decline _ =>
                    throw AppError.WithMessage(HttpStatusCode.Forbidden, "Rejected"),
                PrepareUploadDecisionV2.Accept a => a.FileIds,
                _ => throw AppError.WithMessage(HttpStatusCode.InternalServerError, "Invalid decision")
            };

            var files = payload.Files
                .Where(kv => acceptedIds.Contains(kv.Key))
                .ToDictionary(kv => kv.Key, kv => new SessionFileV2
                {
                    Dto = kv.Value,
                    Token = Guid.NewGuid().ToString(),
                    Status = FileStatusV2.Pending
                });

            if (files.Count == 0)
            {
                await ClearPendingSessionAsync().ConfigureAwait(false);
                return new EmptyResponse(HttpStatusCode.NoContent);
            }

            var tokens = files.ToDictionary(kv => kv.Key, kv => kv.Value.Token);

            await _state.SessionLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                _state.Session = new SessionStateV2.ActiveState
                {
                    Session = new UploadSessionV2
                    {
                        SessionId = sessionId,
                        SenderIp = clientInfo.Ip,
                        Files = files
                    }
                };
            }
            finally
            {
                _state.SessionLock.Release();
            }
            armed = false;

            var response = new PrepareUploadResponseDtoV2 { SessionId = sessionId, Files = tokens };
            return new JsonResponse(HttpStatusCode.OK, LsJson.SerializeToUtf8Bytes(response));
        }
        finally
        {
            try
            {
                if (armed)
                {
                    await ClearPendingSessionAsync().ConfigureAwait(false);
                    // 通知应用：prepare-upload 已中止。
                    await _state.EventTx.Writer.WriteAsync(
                        new ServerEventV2.PrepareUploadAborted { SessionId = sessionId }, CancellationToken.None)
                        .ConfigureAwait(false);
                }
            }
            finally
            {
                pendingState?.CancelSource.Dispose();
            }
        }
    }

    /// <summary>处理 <c>POST /api/localsend/v2/upload</c>。</summary>
    public async Task<IHttpResponse> UploadAsync(
        Stream body, IReadOnlyDictionary<string, string> query, RequestClientInfo clientInfo, CancellationToken ct = default)
    {
        if (!query.TryGetValue("sessionId", out var sessionId) ||
            !query.TryGetValue("fileId", out var fileId) ||
            !query.TryGetValue("token", out var token))
        {
            throw AppError.WithMessage(HttpStatusCode.BadRequest, "Missing parameters");
        }

        FileDto fileDto;
        await _state.SessionLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_state.Session is not SessionStateV2.ActiveState active)
            {
                throw InvalidTokenError();
            }
            var session = active.Session;
            if (session.SessionId != sessionId || !session.SenderIp.Equals(clientInfo.Ip))
            {
                throw InvalidTokenError();
            }
            if (!session.Files.TryGetValue(fileId, out var file))
            {
                throw InvalidTokenError();
            }
            if (file.Token != token || file.Status != FileStatusV2.Pending)
            {
                throw InvalidTokenError();
            }
            file.Status = FileStatusV2.InProgress;
            fileDto = file.Dto;
        }
        finally
        {
            _state.SessionLock.Release();
        }

        bool armed = true;
        try
        {
            var fileUploadEvent = new ServerEventV2.FileUpload
            {
                SessionId = sessionId,
                FileId = fileId,
                File = fileDto
            };
            await _state.EventTx.Writer.WriteAsync(fileUploadEvent, ct).ConfigureAwait(false);

            var target = await fileUploadEvent.TargetTx.Task.ConfigureAwait(false);

            bool success = await FileSaver.SaveReqToTargetAsync(body, target, fileDto.Size, ct).ConfigureAwait(false);
            await FinalizeFileAsync(sessionId, fileId, success).ConfigureAwait(false);
            armed = false;

            if (!success)
            {
                throw AppError.WithStatus(HttpStatusCode.InternalServerError);
            }
            return new EmptyResponse(HttpStatusCode.OK);
        }
        finally
        {
            if (armed)
            {
                await FinalizeFileAsync(sessionId, fileId, false).ConfigureAwait(false);
            }
        }
    }

    /// <summary>处理 <c>POST /api/localsend/v2/cancel</c>。</summary>
    public async Task<IHttpResponse> CancelAsync(
        IReadOnlyDictionary<string, string> query, RequestClientInfo clientInfo, CancellationToken ct = default)
    {
        var hasSessionId = query.TryGetValue("sessionId", out var sessionId) && !string.IsNullOrEmpty(sessionId);
        var cancelledActive = false;
        var cancelReceived = false;

        await _state.SessionLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_state.Session is SessionStateV2.ActiveState active)
            {
                if (hasSessionId && active.Session.SessionId == sessionId && active.Session.SenderIp.Equals(clientInfo.Ip))
                {
                    _state.Session = null;
                    cancelledActive = true;
                }
                else if (hasSessionId)
                {
                    cancelReceived = true;
                }
            }
            else if (_state.Session is SessionStateV2.PendingState pending)
            {
                // prepare-upload 等待确认期间发送端还不知道 sessionId（它随响应返回），
                // 官方客户端取消时可能直接 POST /cancel（不带 sessionId）；只允许同一发送方 IP 撤销。
                // 取消源触发后 PrepareUploadAsync 会退出等待，并在 finally 清槽 + 发出 PrepareUploadAborted。
                if (pending.SenderIp.Equals(clientInfo.Ip))
                {
                    try
                    {
                        pending.CancelSource.Cancel();
                    }
                    catch (ObjectDisposedException)
                    {
                        // 路由刚好退出并释放了取消源
                    }
                }
                else if (hasSessionId)
                {
                    cancelReceived = true;
                }
            }
            else if (hasSessionId)
            {
                cancelReceived = true;
            }
        }
        finally
        {
            _state.SessionLock.Release();
        }

        if (cancelledActive && hasSessionId)
        {
            await _state.EventTx.Writer.WriteAsync(
                new ServerEventV2.SessionEnd { SessionId = sessionId!, Reason = SessionEndReasonV2.Cancelled },
                ct).ConfigureAwait(false);
        }
        else if (cancelReceived && hasSessionId)
        {
            // 不是我方的接收会话：可能是远端取消我方正在发起的发送会话。
            await _state.EventTx.Writer.WriteAsync(
                new ServerEventV2.CancelReceived { Ip = clientInfo.Ip, SessionId = sessionId! },
                ct).ConfigureAwait(false);
        }

        return new EmptyResponse(HttpStatusCode.OK);
    }

    /// <summary>把 pending 槽位清空（如果当前是 pending）。</summary>
    private async Task ClearPendingSessionAsync()
    {
        await _state.SessionLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_state.Session is SessionStateV2.PendingState)
            {
                _state.Session = null;
            }
        }
        finally
        {
            _state.SessionLock.Release();
        }
    }

    /// <summary>标记文件最终状态；若所有文件都已结束则关闭会话并通知应用。</summary>
    private async Task FinalizeFileAsync(string sessionId, string fileId, bool success)
    {
        bool sessionEnded = false;
        await _state.SessionLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_state.Session is not SessionStateV2.ActiveState active) return;
            var session = active.Session;
            if (session.SessionId != sessionId) return;

            if (session.Files.TryGetValue(fileId, out var file) && file.Status == FileStatusV2.InProgress)
            {
                file.Status = success ? FileStatusV2.Finished : FileStatusV2.Failed;
            }
            if (session.IsComplete())
            {
                _state.Session = null;
                sessionEnded = true;
            }
        }
        finally
        {
            _state.SessionLock.Release();
        }

        if (sessionEnded)
        {
            await _state.EventTx.Writer.WriteAsync(
                new ServerEventV2.SessionEnd { SessionId = sessionId, Reason = SessionEndReasonV2.Finished })
                .ConfigureAwait(false);
        }
    }

    private static AppError InvalidTokenError() =>
        AppError.WithMessage(HttpStatusCode.Forbidden, "Invalid token or IP address");

    /// <summary>
    /// 等待发送端在接收确认前断开连接。使用 <see cref="SocketFlags.Peek"/> 不消费任何字节：
    /// prepare-upload 请求体已读完并等待确认时，客户端本不应再发送数据；一旦套接字可读
    /// （FIN 返回 0、TLS close_notify 有数据或 RST 异常）即说明发送端已取消 / 断开。
    /// </summary>
    private static async Task<bool> WaitForPeerDisconnectAsync(Socket? socket, CancellationToken ct)
    {
        if (socket is null)
        {
            try
            {
                await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 已做出决策或服务停止
            }

            return false;
        }

        var probe = new byte[1];
        try
        {
            _ = await socket.ReceiveAsync(probe.AsMemory(), SocketFlags.Peek, ct).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (SocketException ex) when (ex.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionAborted
                                           or SocketError.Shutdown or SocketError.NotConnected)
        {
            return true;
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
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

/// <summary>请求中的客户端信息，对应 Rust 端 <c>RequestClientInfo</c>。</summary>
public sealed class RequestClientInfo
{
    public IPAddress Ip { get; init; } = IPAddress.None;
    /// <summary>客户端证书 DER 字节（仅 TLS）。</summary>
    public byte[]? Cert { get; init; }

    /// <summary>承载当前 HTTP 请求的客户端套接字（仅真实服务器设置），用于检测发送端在等待确认时断开。</summary>
    public Socket? ClientSocket { get; init; }

    /// <summary>证书指纹（SHA-256 大写十六进制）；非 TLS 时为 null。</summary>
    public string? CertFingerprint =>
        Cert == null ? null : CertVerifier.FingerprintFromCertDer(Cert);
}

// IHttpResponse / JsonResponse / EmptyResponse 已拆到 IHttpResponse.cs。
// JsonResponse 构造时直接接收源生成序列化后的字节，AOT 下不再有反射序列化。
