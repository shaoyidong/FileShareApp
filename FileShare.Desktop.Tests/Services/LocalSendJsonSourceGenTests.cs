using LocalSend.Core.Http.Dto;
using LocalSend.Core.Http.DtoV2;
using LocalSend.Core.Json;
using Xunit;

namespace FileShare.Desktop.Tests.Services;

/// <summary>
/// AOT JSON 源生成元数据自检：确保保留的 HTTP DTO 都能在不使用反射的前提下正确往返。
/// （WebRTC / 信令 union 报文已随未用模块裁剪移除，见 docs/LocalSend.Core上游同步映射.md）
/// </summary>
public class LocalSendJsonSourceGenTests
{
    [Fact]
    public void HttpDto_RoundTrip()
    {
        var dto = new RegisterDtoV2 { Alias = "device", Fingerprint = "abc", Port = 53317 };
        var json = LsJson.Serialize(dto);
        var back = LsJson.Deserialize<RegisterDtoV2>(json);

        Assert.NotNull(back);
        Assert.Equal("device", back!.Alias);
        Assert.Equal((ushort)53317, back.Port);
        Assert.Contains("\"alias\":\"device\"", json);
    }

    [Fact]
    public void V3RegisterDto_RoundTrip()
    {
        var dto = new RegisterDto
        {
            Alias = "v3-device",
            Version = "2.3",
            DeviceModel = "PC",
            DeviceType = global::LocalSend.Core.Model.DeviceType.Desktop,
            Token = "fp",
            Port = 53317,
            Protocol = ProtocolType.Http
        };

        var json = LsJson.Serialize(dto);
        var back = LsJson.Deserialize<RegisterDto>(json);

        Assert.NotNull(back);
        Assert.Equal("v3-device", back!.Alias);
        Assert.Equal(ProtocolType.Http, back.Protocol);
        Assert.Equal((ushort)53317, back.Port);
    }

    [Fact]
    public void V3NonceDto_RoundTrip()
    {
        var dto = new NonceRequest { Nonce = "bm9uY2U" };
        var json = LsJson.Serialize(dto);
        var back = LsJson.Deserialize<NonceRequest>(json);

        Assert.NotNull(back);
        Assert.Equal("bm9uY2U", back!.Nonce);
        Assert.Contains("\"nonce\":\"bm9uY2U\"", json);
    }

    [Fact]
    public void V3PrepareUploadDto_RoundTrip()
    {
        var dto = new PrepareUploadRequestDto
        {
            Info = new RegisterDto { Alias = "sender", Token = "fp", Port = 53317 },
            Files = new Dictionary<string, global::LocalSend.Core.Model.FileDto>
            {
                ["1"] = new() { Id = "1", FileName = "a.txt", Size = 3, FileType = "text/plain" }
            }
        };

        var json = LsJson.Serialize(dto);
        var back = LsJson.Deserialize<PrepareUploadRequestDto>(json);

        Assert.NotNull(back);
        Assert.Equal("sender", back!.Info.Alias);
        Assert.Equal("a.txt", back.Files["1"].FileName);
    }
}
