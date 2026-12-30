using System.Text.Json;
using LocalSend.Core;
using LocalSend.Core.Http.DtoV2;
using LocalSend.Core.Json;
using LocalSend.Core.Model;
using Xunit;

namespace LocalSend.Core.Tests;

public class LsJsonTests
{
    [Fact]
    public void RegisterDtoV2_RoundTrips_WithCamelCaseAndLowercaseDeviceType()
    {
        var dto = new RegisterDtoV2
        {
            Alias = "Test PC",
            Version = LocalSendProtocol.AnnounceVersion,
            DeviceModel = "PC",
            DeviceType = DeviceType.Mobile,
            Fingerprint = "abc123",
            Port = 53317,
            Protocol = ProtocolTypeV2.Https,
            Download = true
        };

        var json = LsJson.Serialize(dto);
        var back = LsJson.Deserialize<RegisterDtoV2>(json);

        Assert.Contains("\"alias\":\"Test PC\"", json);
        Assert.Contains("\"deviceModel\":\"PC\"", json);
        Assert.Contains("\"deviceType\":\"mobile\"", json);
        Assert.Contains("\"protocol\":\"https\"", json);
        Assert.NotNull(back);
        Assert.Equal("Test PC", back!.Alias);
        Assert.Equal(DeviceType.Mobile, back.DeviceType);
        Assert.Equal(ProtocolTypeV2.Https, back.Protocol);
        Assert.Equal((ushort)53317, back.Port);
        Assert.True(back.Download);
    }

    [Fact]
    public void RegisterDtoV2_UnknownDeviceType_FallsBackToDesktop_AndReadsPortFromString()
    {
        const string json = """
            {"alias":"X","version":"2.1","deviceType":"toaster","fingerprint":"f","port":"53317","protocol":"http","download":false}
            """;

        var dto = LsJson.Deserialize<RegisterDtoV2>(json);

        Assert.NotNull(dto);
        Assert.Equal(DeviceType.Desktop, dto!.DeviceType);
        Assert.Equal((ushort)53317, dto.Port);
        Assert.Equal(ProtocolTypeV2.Http, dto.Protocol);
    }

    [Fact]
    public void PrepareUploadRequestDtoV2_SerializesFilesDictionary()
    {
        var dto = new PrepareUploadRequestDtoV2
        {
            Info = new RegisterDtoV2 { Alias = "Sender", Version = "2.1", Fingerprint = "fp", Port = 53317 },
            Files = new Dictionary<string, FileDto>
            {
                ["1"] = new FileDto
                {
                    Id = "1",
                    FileName = "photo.png",
                    Size = 1024,
                    FileType = "image/png",
                    Sha256 = "deadbeef"
                }
            }
        };

        var json = LsJson.Serialize(dto);
        var back = LsJson.Deserialize<PrepareUploadRequestDtoV2>(json);

        Assert.Contains("\"files\":{\"1\":", json);
        Assert.Contains("\"fileName\":\"photo.png\"", json);
        Assert.NotNull(back);
        Assert.Equal("Sender", back!.Info.Alias);
        Assert.Equal(1024UL, back.Files["1"].Size);
        Assert.Equal("deadbeef", back.Files["1"].Sha256);
    }

    [Fact]
    public void MulticastMessageV2_IncludesAnnounceFlag_AndOmitsNullAnnouncement()
    {
        var message = new MulticastMessageV2
        {
            Alias = "Laptop",
            Version = LocalSendProtocol.ServerVersion,
            DeviceType = DeviceType.Desktop,
            Fingerprint = "fp",
            Port = 53317,
            Protocol = ProtocolTypeV2.Http,
            Announce = true
        };

        var json = LsJson.Serialize(message);

        Assert.Contains("\"announce\":true", json);
        Assert.Contains("\"deviceType\":\"desktop\"", json);
        Assert.DoesNotContain("\"announcement\"", json);
    }

    [Fact]
    public void DeviceTypeJsonConverter_UsesScreamingSnakeCase_AndFallsBackToDesktop()
    {
        var options = new JsonSerializerOptions { Converters = { new DeviceTypeJsonConverter() } };

        Assert.Equal("\"MOBILE\"", JsonSerializer.Serialize(DeviceType.Mobile, options));

        var mobile = JsonSerializer.Deserialize<DeviceType>("\"mobile\"", options);
        var unknown = JsonSerializer.Deserialize<DeviceType>("\"WATCH\"", options);

        Assert.Equal(DeviceType.Mobile, mobile);
        Assert.Equal(DeviceType.Desktop, unknown);
    }
}
