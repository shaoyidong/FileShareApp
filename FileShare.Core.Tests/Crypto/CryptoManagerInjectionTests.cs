using FileShare.Core.Crypto;
using FileShare.Core.Models;
using FileShare.Core.Network;
using FileShare.Core.Services;
using Moq;

namespace FileShare.Core.Tests.Crypto;

/// <summary>
/// 加密管理器的依赖注入入口：传入独立 <see cref="CryptoManager"/> 时，
/// TLS 通道必须使用注入实例的信任库，而不是进程级单例。
/// </summary>
public class CryptoManagerInjectionTests
{
    [Fact]
    public void TcpFileTransferService_UsesInjectedCryptoManager_WhenTlsEnabled()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "fs-crypto-" + Guid.NewGuid().ToString("N"));
        try
        {
            var manager = new CryptoManager(tempDir);
            using var service = new TcpFileTransferService(
                "device-1",
                new Mock<IPlatformDirectoryService>().Object,
                port: 0,
                tlsEnabled: true,
                loggerFactory: null,
                conflictPolicy: FileNameConflictPolicy.Rename,
                rateLimitKBps: 0,
                cryptoManager: manager);

            Assert.True(service.TlsEnabled);
            Assert.Same(manager.FingerprintStore, service.FingerprintStore);
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
            catch (IOException)
            {
                // 清理失败不影响断言
            }
        }
    }
}
