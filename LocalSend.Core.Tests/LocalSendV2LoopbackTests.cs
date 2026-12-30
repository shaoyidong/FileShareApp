using System.Net.Sockets;
using System.Text;
using LocalSend.Core.Http.Client;
using LocalSend.Core.Http.Dto;
using LocalSend.Core.Http.DtoV2;
using LocalSend.Core.Http.Server;
using LocalSend.Core.Http.Server.Common;
using LocalSend.Core.Http.Server.V2;
using LocalSend.Core.Http.State;
using LocalSend.Core.Model;
using ProtocolType = LocalSend.Core.Http.Dto.ProtocolType;
using Xunit;

namespace LocalSend.Core.Tests;

/// <summary>
/// LocalSend v2 协议本机回路测试：真实启动 <see cref="LocalSendServer"/>，
/// 用 <see cref="LsHttpClientV2"/> 走完 register → prepare-upload → upload → 落盘，
/// 验证手写移植层的服务端、客户端与 JSON 契约在真实 TCP/HTTP 链路上协同工作。
/// </summary>
public class LocalSendV2LoopbackTests : IDisposable
{
    private readonly string _tempDir;

    public LocalSendV2LoopbackTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "LocalSendLoopback_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // 清理失败不影响测试结果
        }
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task V2Server_AndClient_RoundTrip_FileUpload()
    {
        var port = GetFreePort();
        var receiverInfo = new ClientInfo
        {
            Alias = "Test Receiver",
            Version = LocalSendProtocol.ServerVersion,
            DeviceType = DeviceType.Desktop,
            Token = "receiver-fingerprint"
        };

        using var server = new LocalSendServer(
            port: port,
            tlsConfig: null,
            info: receiverInfo,
            v2Config: new ServerConfigV2());

        using var serverCts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var serverTask = server.StartAsync(serverCts.Token);

        var registerSeen = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var eventLoop = Task.Run(async () =>
        {
            if (server.State.V2 == null)
            {
                return;
            }

            await foreach (var evt in server.State.V2.EventTx.Reader.ReadAllAsync(serverCts.Token))
            {
                switch (evt)
                {
                    case ServerEventV2.Register reg:
                        registerSeen.TrySetResult(reg.Info.Alias);
                        break;
                    case ServerEventV2.PrepareUpload prep:
                        prep.DecisionTx.TrySetResult(new PrepareUploadDecisionV2.Accept(prep.Files.Keys.ToHashSet()));
                        break;
                    case ServerEventV2.FileUpload upload:
                        var savePath = Path.Combine(_tempDir, upload.File.FileName);
                        upload.TargetTx.TrySetResult(new FileUploadTarget.PathTarget(
                            savePath,
                            new TaskCompletionSource<Result<Unit, string>>(TaskCreationOptions.RunContinuationsAsynchronously)));
                        break;
                }
            }
        }, serverCts.Token);

        try
        {
            using var client = new LsHttpClientV2();
            var senderPayload = new RegisterDtoV2
            {
                Alias = "Loopback Sender",
                Version = LocalSendProtocol.ServerVersion,
                DeviceType = DeviceType.Desktop,
                Fingerprint = "sender-fingerprint",
                Port = port,
                Protocol = ProtocolTypeV2.Http,
                Download = false
            };

            // 1. register
            var register = await client.RegisterAsync(
                ProtocolType.Http, "127.0.0.1", port, senderPayload, TestContext.Current.CancellationToken);
            Assert.Equal("Test Receiver", register.Body.Alias);
            Assert.Equal("Loopback Sender", await registerSeen.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));

            // 2. prepare-upload → 服务端自动接受所有文件
            var contentBytes = Encoding.UTF8.GetBytes("LocalSend v2 loopback payload " + Guid.NewGuid().ToString("N"));
            const string fileId = "1";
            const string fileName = "loopback.txt";
            var preparePayload = new PrepareUploadRequestDtoV2
            {
                Info = senderPayload,
                Files = new Dictionary<string, FileDto>
                {
                    [fileId] = new FileDto
                    {
                        Id = fileId,
                        FileName = fileName,
                        Size = (ulong)contentBytes.Length,
                        FileType = "text/plain"
                    }
                }
            };

            var prepared = await client.PrepareUploadAsync(
                ProtocolType.Http, "127.0.0.1", port, publicKey: null, preparePayload, pin: null,
                TestContext.Current.CancellationToken);
            Assert.NotNull(prepared.Response);
            Assert.True(prepared.Response!.Files.TryGetValue(fileId, out var uploadToken));
            Assert.False(string.IsNullOrEmpty(uploadToken));

            // 3. upload → 服务端按 PathTarget 落盘
            var sourceDir = Path.Combine(_tempDir, "source");
            Directory.CreateDirectory(sourceDir);
            var sourcePath = Path.Combine(sourceDir, fileName);
            await File.WriteAllBytesAsync(sourcePath, contentBytes, TestContext.Current.CancellationToken);

            ulong sentBytes = 0;
            using var uploadCts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            uploadCts.CancelAfter(TimeSpan.FromSeconds(15));
            await client.UploadAsync(
                ProtocolType.Http, "127.0.0.1", port, publicKey: null,
                sessionId: prepared.Response.SessionId,
                fileId: fileId,
                token: uploadToken!,
                content: new FileContent.FilePath(sourcePath),
                progress: bytes => sentBytes = bytes,
                cancel: uploadCts.Token);

            Assert.Equal((ulong)contentBytes.Length, sentBytes);
            var savedPath = Path.Combine(_tempDir, fileName);
            Assert.True(File.Exists(savedPath), $"上传应落盘到 {savedPath}");
            Assert.Equal(contentBytes, await File.ReadAllBytesAsync(savedPath, TestContext.Current.CancellationToken));
        }
        finally
        {
            serverCts.Cancel();
            await server.StopAsync();
            try
            {
                await serverTask;
            }
            catch (OperationCanceledException)
            {
                // 取消导致的正常退出
            }
            catch (SocketException)
            {
                // listener.Stop() 打断 Accept 的正常退出
            }

            try
            {
                await eventLoop;
            }
            catch (OperationCanceledException)
            {
                // 事件通道随服务取消而结束
            }
        }
    }

    private static ushort GetFreePort()
    {
        using var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = (ushort)((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
