using FileShare.Core.Services;
using FileShare.Desktop.Services;
using FileShare.LocalSend;
using FileShare.Crypto;
using LocalSend.Core.Http.DtoV2;
using LocalSend.Core.Http.Server;
using LocalSend.Core.Http.Server.Common;
using LocalSend.Core.Http.Server.V2;
using LocalSend.Core.Http.State;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using Xunit;

namespace FileShare.Desktop.Tests.Services;

/// <summary>
/// LocalSend 发送方向端到端测试：进程内起 LocalSend v2 服务端（模拟官方客户端），
/// 覆盖 HTTP、HTTPS + mTLS、以及指纹不匹配（TOFU 拒绝）三种情况。
/// </summary>
public class LocalSendSendTests
{
    [Fact]
    public async Task SendFile_OverHttp_SavesFile()
    {
        var root = CreateRoot();
        try
        {
            var receiveDirectory = Path.Combine(root, "received");
            Directory.CreateDirectory(receiveDirectory);
            var sourcePath = Path.Combine(root, "send-me.txt");
            await File.WriteAllTextAsync(sourcePath, "hello localsend", TestContext.Current.CancellationToken);

            var port = GetFreePort();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            using var server = StartServer(port, tls: null, out _);
            var serverTask = server.StartAsync(cts.Token);
            var accept = StartAcceptLoop(server, receiveDirectory, cts.Token);

            await WaitForServerAsync(port, cts.Token, serverTask);

            var sender = CreateSender(root);
            var peer = new LocalSendPeer("localsend:http", "Receiver", "127.0.0.1", (ushort)port, ProtocolTypeV2.Http, string.Empty);

            var result = await sender.SendAsync(peer, sourcePath, cancellationToken: TestContext.Current.CancellationToken);

            Assert.True(result.Success, "发送失败: " + result.Error);
            await AssertFileAsync(receiveDirectory, "send-me.txt", "hello localsend");
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task SendFile_OverHttps_WithMutualTls_SavesFile()
    {
        SkipUnlessPlatformTlsAvailable();
        var root = CreateRoot();
        try
        {
            var receiveDirectory = Path.Combine(root, "received");
            Directory.CreateDirectory(receiveDirectory);
            var sourcePath = Path.Combine(root, "secure.txt");
            await File.WriteAllTextAsync(sourcePath, "encrypted hello", TestContext.Current.CancellationToken);

            var (certPem, keyPem, fingerprint) = TlsCertificateGenerator.Generate();
            var port = GetFreePort();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            using var server = StartServer(port, new TlsConfig { Cert = certPem, PrivateKey = keyPem }, out _);
            var serverTask = server.StartAsync(cts.Token);
            _ = StartAcceptLoop(server, receiveDirectory, cts.Token);

            await WaitForServerAsync(port, cts.Token, serverTask);

            var sender = CreateSender(root);
            var peer = new LocalSendPeer("localsend:" + fingerprint, "SecureReceiver", "127.0.0.1", (ushort)port, ProtocolTypeV2.Https, fingerprint);

            var result = await sender.SendAsync(peer, sourcePath, cancellationToken: TestContext.Current.CancellationToken);

            Assert.True(result.Success, "HTTPS 发送失败: " + result.Error);
            await AssertFileAsync(receiveDirectory, "secure.txt", "encrypted hello");

            // TOFU：首次成功后应记录该对端指纹
            var trustStore = LocalSendTrustStore.LoadOrCreate(Path.Combine(root, "trust.json"));
            Assert.Equal(1, trustStore.Count);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task SendFile_OverHttps_FingerprintMismatch_IsRefused()
    {
        SkipUnlessPlatformTlsAvailable();
        var root = CreateRoot();
        try
        {
            var receiveDirectory = Path.Combine(root, "received");
            Directory.CreateDirectory(receiveDirectory);
            var sourcePath = Path.Combine(root, "blocked.txt");
            await File.WriteAllTextAsync(sourcePath, "should not arrive", TestContext.Current.CancellationToken);

            var (certPem, keyPem, _) = TlsCertificateGenerator.Generate();
            var port = GetFreePort();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var server = StartServer(port, new TlsConfig { Cert = certPem, PrivateKey = keyPem }, out _);
            var serverTask = server.StartAsync(cts.Token);
            _ = StartAcceptLoop(server, receiveDirectory, cts.Token);

            await WaitForServerAsync(port, cts.Token, serverTask);

            var sender = CreateSender(root);

            // 对端声明的指纹与证书不一致 → 必须在握手阶段被拒绝
            var peer = new LocalSendPeer(
                "localsend:forged",
                "Forged",
                "127.0.0.1",
                (ushort)port,
                ProtocolTypeV2.Https,
                "0000000000000000000000000000000000000000000000000000000000000000");

            var result = await sender.SendAsync(peer, sourcePath, cancellationToken: TestContext.Current.CancellationToken);

            Assert.False(result.Success);
            Assert.Contains("指纹", result.Error);
            Assert.False(File.Exists(Path.Combine(receiveDirectory, "blocked.txt")), "不应向不可信对端发送任何文件");
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task SendFile_PrepareUploadCancelled_AbortsRequestAndNotifiesServer()
    {
        var root = CreateRoot();
        try
        {
            var sourcePath = Path.Combine(root, "cancel-before-accept.txt");
            await File.WriteAllTextAsync(sourcePath, "should not arrive", TestContext.Current.CancellationToken);

            var port = GetFreePort();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var server = StartServer(port, tls: null, out _);
            var serverTask = server.StartAsync(cts.Token);

            var prepareSeen = new TaskCompletionSource<ServerEventV2.PrepareUpload>(TaskCreationOptions.RunContinuationsAsynchronously);
            var abortedSeen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var eventLoop = Task.Run(async () =>
            {
                if (server.State.V2 is null)
                {
                    return;
                }

                await foreach (var evt in server.State.V2.EventTx.Reader.ReadAllAsync(cts.Token))
                {
                    switch (evt)
                    {
                        case ServerEventV2.PrepareUpload prepare:
                            // 模拟接收端尚未选择接收/拒绝（不完成 DecisionTx）
                            prepareSeen.TrySetResult(prepare);
                            break;
                        case ServerEventV2.PrepareUploadAborted:
                            abortedSeen.TrySetResult(true);
                            break;
                    }
                }
            }, cts.Token);

            await WaitForServerAsync(port, cts.Token, serverTask);

            var sender = CreateSender(root);
            var peer = new LocalSendPeer("localsend:http", "SlowReceiver", "127.0.0.1", (ushort)port, ProtocolTypeV2.Http, string.Empty);

            using var sendCts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            var sendTask = sender.SendAsync(peer, sourcePath, cancellationToken: sendCts.Token);

            await prepareSeen.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            // 发送方取消：HTTP 连接被中止，等待中的 prepare-upload 立即结束，服务端发出 PrepareUploadAborted
            sendCts.Cancel();
            var result = await sendTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.False(result.Success);
            await abortedSeen.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task SendFile_CancelledWhileWaitingForDecision_SendsSessionlessCancelCommand()
    {
        var root = CreateRoot();
        try
        {
            var sourcePath = Path.Combine(root, "cancel-command.txt");
            await File.WriteAllTextAsync(sourcePath, "should not arrive", TestContext.Current.CancellationToken);

            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;

            var prepareSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelRequestLine = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

            async Task HandleConnectionAsync(TcpClient client)
            {
                using (client)
                {
                    try
                    {
                        var stream = client.GetStream();
                        var buffer = new byte[8192];
                        var sb = new StringBuilder();
                        while (true)
                        {
                            var n = await stream.ReadAsync(buffer, serverCts.Token);
                            if (n == 0)
                            {
                                return;
                            }

                            sb.Append(Encoding.ASCII.GetString(buffer, 0, n));
                            var text = sb.ToString();
                            if (!text.Contains("\r\n\r\n", StringComparison.Ordinal))
                            {
                                continue;
                            }

                            var firstLine = text.Split("\r\n", 2)[0];
                            if (text.Contains("/prepare-upload", StringComparison.Ordinal))
                            {
                                // 模拟接收端等待用户确认：不返回响应，保持请求挂起
                                prepareSeen.TrySetResult();
                                await Task.Delay(Timeout.Infinite, serverCts.Token);
                            }

                            if (firstLine.Contains("/cancel", StringComparison.Ordinal))
                            {
                                cancelRequestLine.TrySetResult(firstLine);
                                var resp = Encoding.ASCII.GetBytes(
                                    "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                                await stream.WriteAsync(resp, serverCts.Token);
                                return;
                            }

                            return;
                        }
                    }
                    catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
                    {
                        // 服务端关闭 / 客户端中止连接
                    }
                }
            }

            var acceptLoop = Task.Run(async () =>
            {
                try
                {
                    while (!serverCts.IsCancellationRequested)
                    {
                        var client = await listener.AcceptTcpClientAsync(serverCts.Token);
                        _ = HandleConnectionAsync(client);
                    }
                }
                catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
                {
                    // 测试结束
                }
            }, TestContext.Current.CancellationToken);

            var sender = CreateSender(root);
            var peer = new LocalSendPeer(
                "localsend:http", "SlowReceiver", "127.0.0.1", (ushort)port, ProtocolTypeV2.Http, string.Empty);
            using var sendCts = new CancellationTokenSource();
            var sendTask = sender.SendAsync(peer, sourcePath, cancellationToken: sendCts.Token);

            await prepareSeen.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            sendCts.Cancel();

            var result = await sendTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.False(result.Success);
            Assert.Equal("已取消", result.Error);

            // 取消时必须显式发送 /cancel 命令（pending 阶段不带 sessionId），
            // 官方 LocalSend 接收端据此撤销待确认请求并切换为「发送方已取消」
            var requestLine = await cancelRequestLine.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.StartsWith("POST /api/localsend/v2/cancel ", requestLine);
            Assert.DoesNotContain("sessionId", requestLine, StringComparison.OrdinalIgnoreCase);

            serverCts.Cancel();
            listener.Stop();
            await acceptLoop;
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task SendFile_CancelledDuringUpload_SendsCancelWithSessionId()
    {
        var root = CreateRoot();
        try
        {
            var sourcePath = Path.Combine(root, "cancel-upload.txt");
            await File.WriteAllTextAsync(sourcePath, "uploading", TestContext.Current.CancellationToken);

            var port = GetFreePort();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var server = StartServer(port, tls: null, out _);
            var serverTask = server.StartAsync(cts.Token);

            var uploadSeen = new TaskCompletionSource<ServerEventV2.FileUpload>(TaskCreationOptions.RunContinuationsAsynchronously);
            var sessionCancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var eventLoop = Task.Run(async () =>
            {
                if (server.State.V2 is null)
                {
                    return;
                }

                await foreach (var evt in server.State.V2.EventTx.Reader.ReadAllAsync(cts.Token))
                {
                    switch (evt)
                    {
                        case ServerEventV2.PrepareUpload prepare:
                            prepare.DecisionTx.TrySetResult(
                                new PrepareUploadDecisionV2.Accept(prepare.Files.Keys.ToHashSet()));
                            break;
                        case ServerEventV2.FileUpload upload:
                            // 不完成 TargetTx：模拟接收端正在准备/挂起，上传请求保持未响应
                            uploadSeen.TrySetResult(upload);
                            break;
                        case ServerEventV2.SessionEnd end when end.Reason == SessionEndReasonV2.Cancelled:
                            sessionCancelled.TrySetResult(true);
                            break;
                    }
                }
            }, cts.Token);

            await WaitForServerAsync(port, cts.Token, serverTask);

            var sender = CreateSender(root);
            var peer = new LocalSendPeer("localsend:http", "SlowReceiver", "127.0.0.1", (ushort)port, ProtocolTypeV2.Http, string.Empty);
            using var sendCts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            var sendTask = sender.SendAsync(peer, sourcePath, cancellationToken: sendCts.Token);

            await uploadSeen.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            // 上传阶段取消：显式发送带 sessionId 的 /cancel，接收方据此结束活动会话
            sendCts.Cancel();
            var result = await sendTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.False(result.Success);
            Assert.Equal("已取消", result.Error);
            await sessionCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task SendFile_PrepareUploadCancelledViaCancelEndpoint_EmitsAborted()
    {
        var root = CreateRoot();
        try
        {
            var sourcePath = Path.Combine(root, "cancel-endpoint.txt");
            await File.WriteAllTextAsync(sourcePath, "should not arrive", TestContext.Current.CancellationToken);

            var port = GetFreePort();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var server = StartServer(port, tls: null, out _);
            var serverTask = server.StartAsync(cts.Token);

            var prepareSeen = new TaskCompletionSource<ServerEventV2.PrepareUpload>(TaskCreationOptions.RunContinuationsAsynchronously);
            var abortedSeen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var eventLoop = Task.Run(async () =>
            {
                if (server.State.V2 is null)
                {
                    return;
                }

                await foreach (var evt in server.State.V2.EventTx.Reader.ReadAllAsync(cts.Token))
                {
                    switch (evt)
                    {
                        case ServerEventV2.PrepareUpload prepare:
                            prepareSeen.TrySetResult(prepare);
                            break;
                        case ServerEventV2.PrepareUploadAborted:
                            abortedSeen.TrySetResult(true);
                            break;
                    }
                }
            }, cts.Token);

            await WaitForServerAsync(port, cts.Token, serverTask);

            var sender = CreateSender(root);
            var peer = new LocalSendPeer("localsend:http", "SlowReceiver", "127.0.0.1", (ushort)port, ProtocolTypeV2.Http, string.Empty);
            var sendTask = sender.SendAsync(peer, sourcePath, cancellationToken: TestContext.Current.CancellationToken);

            await prepareSeen.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            // 官方客户端在 prepare-upload 等待确认时取消：POST /cancel（不带 sessionId，因为此时还没拿到）
            using var http = new HttpClient();
            using var cancelResponse = await http.PostAsync(
                $"http://127.0.0.1:{port}/api/localsend/v2/cancel", content: null,
                TestContext.Current.CancellationToken);
            Assert.True(cancelResponse.IsSuccessStatusCode);

            await abortedSeen.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            var result = await sendTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.False(result.Success);
        }
        finally
        {
            TryDelete(root);
        }
    }

    /// <summary>
    /// HTTPS 服务端需要能把私钥导入平台密钥容器；密钥容器不可用（受限环境）时退化为临时密钥，
    /// Schannel 无法用临时密钥做服务端 TLS，此时在运行期跳过而不是永久禁用测试。
    /// </summary>
    private static void SkipUnlessPlatformTlsAvailable()
    {
        var (certPem, keyPem, _) = TlsCertificateGenerator.Generate();
        using var certificate = TlsCertificateLoader.LoadWithPrivateKey(certPem, keyPem);
        if (TlsCertificateLoader.LastLoadUsedEphemeralKey)
        {
            Assert.Skip("本机密钥容器不可用，无法建立 HTTPS 服务端；在密钥容器可写的环境会自动执行");
        }
    }

    private static LocalSendServer StartServer(int port, TlsConfig? tls, out string fingerprint)
    {
        var identity = LocalSendIdentity.LoadOrCreate(Path.Combine(Path.GetTempPath(), "FileShareLsServer_" + Guid.NewGuid().ToString("N") + ".json"));
        fingerprint = identity.Fingerprint;

        return new LocalSendServer(
            port: (ushort)port,
            tlsConfig: tls,
            info: new ClientInfo
            {
                Alias = "Receiver",
                Version = "2.3",
                DeviceType = global::LocalSend.Core.Model.DeviceType.Desktop,
                Token = tls is null ? "http-fingerprint" : fingerprint
            },
            v2Config: new ServerConfigV2());
    }

    private static Task StartAcceptLoop(LocalSendServer server, string receiveDirectory, CancellationToken ct)
    {
        return Task.Run(async () =>
        {
            var v2 = server.State.V2;
            if (v2 is null)
            {
                return;
            }

            await foreach (var evt in v2.EventTx.Reader.ReadAllAsync(ct))
            {
                switch (evt)
                {
                    case ServerEventV2.PrepareUpload prepare:
                        prepare.DecisionTx.TrySetResult(new PrepareUploadDecisionV2.Accept(prepare.Files.Keys.ToHashSet()));
                        break;

                    case ServerEventV2.FileUpload upload:
                        Directory.CreateDirectory(receiveDirectory);
                        var target = new FileUploadTarget.PathTarget(
                            Path.Combine(receiveDirectory, upload.File.FileName),
                            new TaskCompletionSource<Result<Unit, string>>(TaskCreationOptions.RunContinuationsAsynchronously));
                        upload.TargetTx.TrySetResult(target);
                        break;
                }
            }
        }, ct);
    }

    private static LocalSendSender CreateSender(string root)
    {
        var identity = LocalSendIdentity.LoadOrCreate(Path.Combine(root, "sender-identity.json"));
        var trustStore = LocalSendTrustStore.LoadOrCreate(Path.Combine(root, "trust.json"));
        return new LocalSendSender("Sender", identity, trustStore, NullLogger<LocalSendSender>.Instance);
    }

    private static async Task AssertFileAsync(string directory, string fileName, string expectedContent)
    {
        var path = Path.Combine(directory, fileName);
        await WaitForAsync(() => Task.FromResult(File.Exists(path)), TimeSpan.FromSeconds(10));
        Assert.True(File.Exists(path), "对端应保存文件");
        Assert.Equal(expectedContent, await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task ProbePeer_RecognizesLocalSendServer()
    {
        SkipUnlessPlatformTlsAvailable();
        var root = CreateRoot();
        var port = GetFreePort();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var (certPem, keyPem, fingerprint) = TlsCertificateGenerator.Generate();
        using var server = new LocalSendServer(
            port: (ushort)port,
            tlsConfig: new TlsConfig { Cert = certPem, PrivateKey = keyPem },
            info: new ClientInfo
            {
                Alias = "ProbeTarget",
                Version = "2.3",
                DeviceType = global::LocalSend.Core.Model.DeviceType.Mobile,
                Token = fingerprint
            },
            v2Config: new ServerConfigV2());

        try
        {
            _ = server.StartAsync(cts.Token);
            await WaitForServerAsync(port, cts.Token);

            var settings = new Mock<IAppSettingsService>();
            settings.SetupGet(s => s.Current).Returns(new AppSettings());

            using var host = new LocalSendInteropHost(
                settings.Object,
                new Mock<IPlatformDirectoryService>().Object,
                new Mock<IDatabaseService>().Object,
                NullLoggerFactory.Instance);

            var sender = CreateSender(root);
            var peer = await sender.ProbeAsync("127.0.0.1", port, TestContext.Current.CancellationToken);

            Assert.NotNull(peer);
            Assert.Equal("ProbeTarget", peer!.Alias);
            Assert.Equal(ProtocolTypeV2.Https, peer.Protocol);
            Assert.Equal(fingerprint, peer.Fingerprint);
        }
        finally
        {
            cts.Cancel();
            server.Dispose();
            TryDelete(root);
        }
    }

    private static string CreateRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "FileShareLocalSendSend_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void TryDelete(string root)
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (Exception)
        {
            // 清理失败不影响断言
        }
    }

    private static async Task WaitForServerAsync(int port, CancellationToken ct, Task? serverTask = null)
    {
        for (var i = 0; i < 50; i++)
        {
            try
            {
                using var client = new System.Net.Sockets.TcpClient();
                await client.ConnectAsync(System.Net.IPAddress.Loopback, port, ct);
                return;
            }
            catch (Exception)
            {
                // 还没起来
            }

            if (serverTask is { IsFaulted: true })
            {
                throw new InvalidOperationException("LocalSend 服务端启动失败: " + serverTask.Exception);
            }

            await Task.Delay(100, ct);
        }

        throw new InvalidOperationException("LocalSend 服务端未在预期时间内启动");
    }
    private static async Task WaitForAsync(Func<Task<bool>> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(100);
        }
    }

    private static int GetFreePort()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
