using System.Net;
using System.Net.Sockets;
using FileShare.Crypto;
using LocalSend.Core.Http.Client;
using LocalSend.Core.Http.DtoV2;
using LocalSend.Core.Http.Server;
using LocalSend.Core.Http.Server.V2;
using LocalSend.Core.Http.State;
using LocalSend.Core.Model;
using ProtocolType = LocalSend.Core.Http.Dto.ProtocolType;
using Xunit;

namespace LocalSend.Core.Tests;

/// <summary>
/// mTLS 客户端证书校验守卫（对齐上游 <c>CustomClientCertVerifier</c>）：
/// 服务端必须校验并在 <see cref="RequestClientInfo.Cert"/> 中携带客户端证书，
/// register 声明的指纹与证书不一致时不得触发设备注册事件。
/// </summary>
public class LocalSendServerMtlsTests
{
    [Fact]
    public async Task Register_FingerprintMustMatchClientCertificate_WhenHttpsEnabled()
    {
        var (serverCertPem, serverKeyPem, _) = TlsCertificateGenerator.Generate();
        using (var probe = TlsCertificateLoader.LoadWithPrivateKey(serverCertPem, serverKeyPem))
        {
            if (TlsCertificateLoader.LastLoadUsedEphemeralKey)
            {
                Assert.Skip("本机密钥容器不可用，无法建立 HTTPS 服务端；在密钥容器可写的环境会自动执行");
            }
        }

        var (clientCertPem, clientKeyPem, clientFingerprint) = TlsCertificateGenerator.Generate();
        var port = GetFreePort();

        using var server = new LocalSendServer(
            port: port,
            tlsConfig: new TlsConfig { Cert = serverCertPem, PrivateKey = serverKeyPem },
            info: new ClientInfo
            {
                Alias = "Mtls Receiver",
                Version = LocalSendProtocol.ServerVersion,
                DeviceType = DeviceType.Desktop,
                Token = "receiver-fp"
            },
            v2Config: new ServerConfigV2());

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(25));
        var serverTask = server.StartAsync(cts.Token);

        var registered = new TaskCompletionSource<ServerEventV2.Register>(TaskCreationOptions.RunContinuationsAsynchronously);
        var registerCount = 0;
        var eventLoop = Task.Run(async () =>
        {
            if (server.State.V2 is null)
            {
                return;
            }

            try
            {
                await foreach (var evt in server.State.V2.EventTx.Reader.ReadAllAsync(cts.Token))
                {
                    if (evt is ServerEventV2.Register register)
                    {
                        Interlocked.Increment(ref registerCount);
                        registered.TrySetResult(register);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // 正常停止
            }
        }, CancellationToken.None);

        try
        {
            using var client = new LsHttpClientV2(clientKeyPem, clientCertPem, TimeSpan.FromSeconds(10));

            // 1) 声明伪造指纹：TLS 握手成功（证书本身有效），但服务端不得发布注册事件
            var forgedPayload = new RegisterDtoV2
            {
                Alias = "Forged Sender",
                Version = LocalSendProtocol.ServerVersion,
                DeviceType = DeviceType.Desktop,
                Fingerprint = new string('0', 64),
                Port = port,
                Protocol = ProtocolTypeV2.Https
            };
            var forged = await WaitForServerAndRegisterAsync(
                client, port, forgedPayload, TestContext.Current.CancellationToken);
            Assert.Equal("Mtls Receiver", forged.Alias);
            Assert.Equal(0, Volatile.Read(ref registerCount));

            // 2) 声明真实证书指纹：服务端发布注册事件
            var validPayload = new RegisterDtoV2
            {
                Alias = "Real Sender",
                Version = LocalSendProtocol.ServerVersion,
                DeviceType = DeviceType.Desktop,
                Fingerprint = clientFingerprint,
                Port = port,
                Protocol = ProtocolTypeV2.Https
            };
            var valid = await WaitForServerAndRegisterAsync(
                client, port, validPayload, TestContext.Current.CancellationToken);
            Assert.Equal("Mtls Receiver", valid.Alias);

            var evt = await registered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Equal("Real Sender", evt.Info.Alias);
            Assert.Equal(1, Volatile.Read(ref registerCount));
        }
        finally
        {
            cts.Cancel();
            await server.StopAsync();
            try
            {
                await serverTask;
            }
            catch (OperationCanceledException)
            {
                // 正常退出
            }
            catch (SocketException)
            {
                // listener.Stop() 打断 Accept 的正常退出
            }

            await eventLoop;
        }
    }

    private static async Task<RegisterResponseDtoV2> WaitForServerAndRegisterAsync(
        LsHttpClientV2 client, ushort port, RegisterDtoV2 payload, CancellationToken ct)
    {
        // 服务端监听端口可能尚未就绪：重试瞬时连接失败
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var result = await client.RegisterAsync(
                    ProtocolType.Https, "127.0.0.1", port, payload, ct);
                return result.Body;
            }
            catch (ClientError) when (attempt < 20)
            {
                await Task.Delay(50, ct);
            }
        }
    }

    private static ushort GetFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
