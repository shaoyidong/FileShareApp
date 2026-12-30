using FileShare.LocalSend;
using FileShare.Presentation;
using Xunit;
using CoreDeviceType = FileShare.Core.Models.DeviceType;
using FileShare.Presentation.LocalSend;

namespace FileShare.Core.Tests.Presentation;

public class LocalSendDeviceMapperTests
{
    [Theory]
    [InlineData(true, CoreDeviceType.Mobile)]
    [InlineData(false, CoreDeviceType.Desktop)]
    public void ToDeviceInfo_MapsMobileAndFallsBackToDesktop(bool isMobileDevice, CoreDeviceType expected)
    {
        var peer = LocalSendPeer.Create(
            "localsend:abc", "Peer", "192.168.1.20", 53317, usesHttps: true, "fp",
            isMobileDevice: isMobileDevice);

        Assert.Equal(expected, LocalSendDeviceMapper.ToDeviceInfo(peer).DeviceType);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void ToDeviceInfo_UsesHttpsFlagForTlsSupport(bool usesHttps, bool expectedTls)
    {
        var peer = LocalSendPeer.Create(
            "localsend:abc", "Peer", "192.168.1.20", 53317, usesHttps, "fp",
            isMobileDevice: true);

        var device = LocalSendDeviceMapper.ToDeviceInfo(peer);

        Assert.Equal("localsend:abc", device.DeviceId);
        Assert.Equal("Peer", device.DeviceName);
        Assert.Equal("192.168.1.20", device.IpAddress);
        Assert.Equal(53317, device.Port);
        Assert.Equal(CoreDeviceType.Mobile, device.DeviceType);
        Assert.Equal(expectedTls, device.SupportsTls);
    }

    [Fact]
    public void ToDeviceInfo_UsesAliasFallback_OnlyWhenAliasBlank()
    {
        var blankAlias = LocalSendPeer.Create(
            "localsend:1", "  ", "192.168.1.30", 53317, usesHttps: true, "fp");

        Assert.Equal("LocalSend 设备", LocalSendDeviceMapper.ToDeviceInfo(blankAlias, "LocalSend 设备").DeviceName);
        Assert.Equal("  ", LocalSendDeviceMapper.ToDeviceInfo(blankAlias).DeviceName);
        Assert.Equal("Peer", LocalSendDeviceMapper.ToDeviceInfo(blankAlias with { Alias = "Peer" }, "LocalSend 设备").DeviceName);
    }

    [Theory]
    [InlineData("localsend:abc", true)]
    [InlineData("localsend:", true)]
    [InlineData("fs-123", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsLocalSendDeviceId_UsesFixedPrefix(string? deviceId, bool expected)
    {
        Assert.Equal(expected, LocalSendDeviceMapper.IsLocalSendDeviceId(deviceId));
    }

    [Theory]
    [InlineData("192.168.1.20", "192.168.1.20", true)]
    [InlineData("192.168.1.20", "192.168.1.21", false)]
    [InlineData("", "", false)]
    [InlineData(null, "192.168.1.20", false)]
    [InlineData("FE80::1", "fe80::1", true)]
    public void SameIp_ComparesCaseInsensitively_ButRejectsBlanks(string? a, string? b, bool expected)
    {
        Assert.Equal(expected, LocalSendDeviceMapper.SameIp(a, b));
    }
}
