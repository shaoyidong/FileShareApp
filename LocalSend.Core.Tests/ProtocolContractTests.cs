using System.Text.Json;
using LocalSend.Core;
using LocalSend.Core.Http.Client;
using LocalSend.Core.Http.DtoV2;
using LocalSend.Core.Json;
using LocalSend.Core.Model;
using Xunit;

namespace LocalSend.Core.Tests;

/// <summary>
/// LocalSend 协议契约守卫：路径、字段名与版本号一旦与官方实现漂移，这里必须失败，
/// 降低手工同步 Rust 实现时漏改 / 改错的风险。
/// </summary>
public class ProtocolContractTests
{
    [Theory]
    [InlineData("/api/localsend/v2/register")]
    [InlineData("/api/localsend/v2/info")]
    [InlineData("/api/localsend/v2/prepare-upload")]
    [InlineData("/api/localsend/v2/upload")]
    [InlineData("/api/localsend/v2/cancel")]
    [InlineData("/api/localsend/v2/prepare-download")]
    [InlineData("/api/localsend/v2/download")]
    [InlineData("/api/localsend/v2/show")]
    public void V2RouteConstants_MatchOfficialPaths(string expected)
    {
        var all = new[]
        {
            LocalSendProtocol.V2Register,
            LocalSendProtocol.V2Info,
            LocalSendProtocol.V2PrepareUpload,
            LocalSendProtocol.V2Upload,
            LocalSendProtocol.V2Cancel,
            LocalSendProtocol.V2PrepareDownload,
            LocalSendProtocol.V2Download,
            LocalSendProtocol.V2Show
        };

        Assert.Contains(expected, all);
    }

    [Theory]
    [InlineData("/api/localsend/v3/nonce")]
    [InlineData("/api/localsend/v3/register")]
    [InlineData("/api/localsend/v3/prepare-upload")]
    [InlineData("/api/localsend/v3/upload")]
    [InlineData("/api/localsend/v3/cancel")]
    public void V3RouteConstants_MatchOfficialPaths(string expected)
    {
        var all = new[]
        {
            LocalSendProtocol.V3Nonce,
            LocalSendProtocol.V3Register,
            LocalSendProtocol.V3PrepareUpload,
            LocalSendProtocol.V3Upload,
            LocalSendProtocol.V3Cancel
        };

        Assert.Contains(expected, all);
    }

    [Fact]
    public void TargetUrl_BuildsExpectedV2Path_WithQueryAndIpv6()
    {
        var url = new TargetUrl(
            ApiVersion.V2, "https", "fe80::1", 53317, LocalSendProtocol.PathPrepareUpload,
            new List<(string, string)> { ("pin", "1234") });

        Assert.Equal("https://[fe80::1]:53317/api/localsend/v2/prepare-upload?pin=1234", url.ToString());
    }

    [Fact]
    public void RegisterDtoV2_JsonFieldNames_MatchOfficialContract()
    {
        var json = LsJson.Serialize(new RegisterDtoV2
        {
            Alias = "a",
            Version = LocalSendProtocol.AnnounceVersion,
            DeviceModel = "m",
            DeviceType = DeviceType.Mobile,
            Fingerprint = "f",
            Port = 53317,
            Protocol = ProtocolTypeV2.Https,
            Download = true
        });

        using var doc = JsonDocument.Parse(json);
        var names = doc.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(x => x).ToArray();
#pragma warning disable CA1861 // 不要将常量数组作为参数
        Assert.Equal(
            new[] { "alias", "deviceModel", "deviceType", "download", "fingerprint", "port", "protocol", "version" },
            names);
#pragma warning restore CA1861 // 不要将常量数组作为参数
    }

    [Fact]
    public void FileDto_JsonFieldNames_MatchOfficialContract()
    {
        var json = LsJson.Serialize(new FileDto
        {
            Id = "1",
            FileName = "a.txt",
            Size = 10,
            FileType = "text/plain",
            Sha256 = "abc",
            Preview = "p",
            Metadata = new FileMetadata { Modified = "2026-01-01T00:00:00Z" }
        });

        using var doc = JsonDocument.Parse(json);
        var names = doc.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(x => x).ToArray();
#pragma warning disable CA1861 // 不要将常量数组作为参数
        Assert.Equal(
            new[] { "fileName", "fileType", "id", "metadata", "preview", "sha256", "size" },
            names);
#pragma warning restore CA1861 // 不要将常量数组作为参数
    }

    [Fact]
    public void ProtocolVersion_Constants_AreConsistent()
    {
        Assert.Equal(LocalSendProtocol.ServerVersion, ProtocolVersionV2.Version);
        Assert.Equal("2.3", LocalSendProtocol.AnnounceVersion);
        Assert.Equal("2.1", LocalSendProtocol.ServerVersion);
    }
}
