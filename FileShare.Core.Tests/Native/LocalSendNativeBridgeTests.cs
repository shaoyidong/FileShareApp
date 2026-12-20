using FileShare.LocalSend.Native;
using Xunit;

namespace FileShare.Core.Tests.Native;

/// <summary>
/// Rust FFI PoC 的 C# 桥接测试：
/// - 原生库缺失时必须安全降级（默认 CI / 未构建 Rust 环境）；
/// - 原生库存在时返回值需与上游 DTO 契约一致。
/// </summary>
public class LocalSendNativeBridgeTests
{
    [Fact]
    public void TryGetAbiVersion_NeverThrows_AndReportsExpectedVersionWhenAvailable()
    {
        var available = LocalSendNativeBridge.TryGetAbiVersion(out var version);

        if (available)
        {
            Assert.Equal(LocalSendNativeBridge.ExpectedAbiVersion, version);
        }
        else
        {
            Assert.Equal(0u, version);
        }
    }

    [Fact]
    public void TrySerializeRegisterMessage_RejectsNullArguments()
    {
        Assert.Throws<ArgumentNullException>(() =>
            LocalSendNativeBridge.TrySerializeRegisterMessage(null!, 53317, "fp"));
        Assert.Throws<ArgumentNullException>(() =>
            LocalSendNativeBridge.TrySerializeRegisterMessage("alias", 53317, null!));
    }

    [Fact]
    public void TrySerializeRegisterMessage_WhenNativeMissing_ReturnsNullWithoutThrowing()
    {
        if (LocalSendNativeBridge.TryGetAbiVersion(out _))
        {
            return; // 已构建原生库的环境由下面的契约用例覆盖
        }

        Assert.Null(LocalSendNativeBridge.TrySerializeRegisterMessage("FileShare PC", 53317, "fp"));
    }

    [Fact]
    public void TrySerializeRegisterMessage_WhenNativeAvailable_MatchesUpstreamDtoContract()
    {
        if (!LocalSendNativeBridge.TryGetAbiVersion(out _))
        {
            return;
        }

        var json = LocalSendNativeBridge.TrySerializeRegisterMessage("FileShare PC", 53317, "fp-1", https: true);

        Assert.NotNull(json);
        Assert.Contains("\"alias\":\"FileShare PC\"", json);
        Assert.Contains("\"fingerprint\":\"fp-1\"", json);
        Assert.Contains("\"port\":53317", json);
        Assert.Contains("\"protocol\":\"https\"", json);
        Assert.Contains("\"download\":false", json);
    }
}
