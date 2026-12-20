using System.Text.Json.Serialization;
using FileShare.Core.Services;

namespace FileShare.Cli;

internal sealed class CliErrorResult
{
    public bool Ok { get; init; }
    public string Error { get; init; } = string.Empty;
    public string? Code { get; init; }
}

internal sealed class DeviceDto
{
    public string DeviceId { get; init; } = string.Empty;
    public string DeviceName { get; init; } = string.Empty;
    public string IpAddress { get; init; } = string.Empty;
    public int Port { get; init; }
    public string DeviceType { get; init; } = string.Empty;
    public bool SupportsTls { get; init; }
    public DateTime LastSeen { get; init; }
}

internal sealed class PeerDto
{
    public string DeviceId { get; init; } = string.Empty;
    public string Alias { get; init; } = string.Empty;
    public string IpAddress { get; init; } = string.Empty;
    public int Port { get; init; }
    public string Protocol { get; init; } = string.Empty;
    public string Fingerprint { get; init; } = string.Empty;
    public string DeviceType { get; init; } = string.Empty;
    public bool UsesHttps { get; init; }
    public bool IsMobile { get; init; }
}

internal sealed class SettingsDto
{
    public string DeviceName { get; init; } = string.Empty;
    public string DeviceType { get; init; } = string.Empty;
    public int TransferPort { get; init; }
    public bool TlsEnabled { get; init; }
    public bool AutoAcceptFromFavorites { get; init; }
    public string? SaveDirectory { get; init; }
    public List<string> FavoriteDeviceIds { get; init; } = new();
    public string ConflictPolicy { get; init; } = string.Empty;
    public bool EnableMdns { get; init; }
    public bool EnableMulticast { get; init; }
    public bool EnableBroadcast { get; init; }
    public string MulticastAddress { get; init; } = string.Empty;
    public int MulticastPort { get; init; }
    public int BroadcastPort { get; init; }
    public int ParallelTransfers { get; init; }
    public int UploadLimitKBps { get; init; }
    public bool WebShareEnabled { get; init; }
    public int WebSharePort { get; init; }
    public string WebSharePin { get; init; } = string.Empty;
    public string NetworkWhitelist { get; init; } = string.Empty;
    public string NetworkBlacklist { get; init; } = string.Empty;
    public bool LocalSendEnabled { get; init; }
    public int LocalSendPort { get; init; }
    public string LocalSendPin { get; init; } = string.Empty;

    public static SettingsDto FromSettings(AppSettings settings)
    {
        return new SettingsDto
        {
            DeviceName = settings.DeviceName,
            DeviceType = settings.DeviceType.ToString().ToLowerInvariant(),
            TransferPort = settings.TransferPort,
            TlsEnabled = settings.TlsEnabled,
            AutoAcceptFromFavorites = settings.AutoAcceptFromFavorites,
            SaveDirectory = settings.SaveDirectory,
            FavoriteDeviceIds = new List<string>(settings.FavoriteDeviceIds),
            ConflictPolicy = settings.ConflictPolicy.ToString().ToLowerInvariant(),
            EnableMdns = settings.EnableMdns,
            EnableMulticast = settings.EnableMulticast,
            EnableBroadcast = settings.EnableBroadcast,
            MulticastAddress = settings.MulticastAddress,
            MulticastPort = settings.MulticastPort,
            BroadcastPort = settings.BroadcastPort,
            ParallelTransfers = settings.ParallelTransfers,
            UploadLimitKBps = settings.UploadLimitKBps,
            WebShareEnabled = settings.WebShareEnabled,
            WebSharePort = settings.WebSharePort,
            WebSharePin = settings.WebSharePin,
            NetworkWhitelist = settings.NetworkWhitelist,
            NetworkBlacklist = settings.NetworkBlacklist,
            LocalSendEnabled = settings.LocalSendEnabled,
            LocalSendPort = settings.LocalSendPort,
            LocalSendPin = settings.LocalSendPin
        };
    }
}

internal sealed class SettingsResult
{
    public bool Ok { get; init; } = true;
    public string DataDir { get; init; } = string.Empty;
    public string SettingsPath { get; init; } = string.Empty;
    public SettingsDto Settings { get; init; } = new();
}

internal sealed class DoctorCheck
{
    public string Name { get; init; } = string.Empty;
    public string Status { get; init; } = "ok";
    public string Message { get; init; } = string.Empty;
}

internal sealed class DoctorResult
{
    public bool Ok { get; init; }
    public string Version { get; init; } = string.Empty;
    public string Os { get; init; } = string.Empty;
    public string Runtime { get; init; } = string.Empty;
    public string Architecture { get; init; } = string.Empty;
    public string DataDir { get; init; } = string.Empty;
    public string SettingsPath { get; init; } = string.Empty;
    public string DatabasePath { get; init; } = string.Empty;
    public string CryptoDir { get; init; } = string.Empty;
    public string? DeviceId { get; init; }
    public List<string> LocalIps { get; init; } = new();
    public string? PreferredIp { get; init; }
    public SettingsDto Settings { get; init; } = new();
    public List<DoctorCheck> Checks { get; init; } = new();
}

internal sealed class DiscoverResult
{
    public bool Ok { get; init; } = true;
    public string Protocol { get; init; } = "all";
    public double DurationSeconds { get; init; }
    public int? ScannedCidrCount { get; init; }
    public List<DeviceDto> FileShareDevices { get; init; } = new();
    public List<PeerDto> LocalSendPeers { get; init; } = new();
    public List<string> Warnings { get; init; } = new();
}

internal sealed class FileShareProbeInfo
{
    public bool Found { get; init; }
    public DeviceDto? Device { get; init; }
    public string? Note { get; init; }
}

internal sealed class LocalSendProbeInfo
{
    public bool Found { get; init; }
    public PeerDto? Peer { get; init; }
}

internal sealed class ProbeResult
{
    public bool Ok { get; init; }
    public string Address { get; init; } = string.Empty;
    public string Protocol { get; init; } = "all";
    public bool TcpReachable { get; init; }
    public string? TcpError { get; init; }
    public FileShareProbeInfo? FileShare { get; init; }
    public LocalSendProbeInfo? LocalSend { get; init; }
}

internal sealed class SendItemResult
{
    public string Kind { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? Path { get; init; }
    public long? Size { get; init; }
    public bool Success { get; init; }
    public string? Error { get; init; }
}

internal sealed class SendTransferDto
{
    public string TransferId { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public long FileSize { get; init; }
    public long TransferredSize { get; init; }
    public string Status { get; init; } = string.Empty;
    public string? Error { get; init; }
    public bool IsMessage { get; init; }
    public string? Message { get; init; }
}

internal sealed class SendResult
{
    public bool Ok { get; init; }
    public string Protocol { get; init; } = "fileshare";
    public string Target { get; init; } = string.Empty;
    public string TargetIp { get; init; } = string.Empty;
    public int TargetPort { get; init; }
    public bool UsedTls { get; init; }
    public long DurationMs { get; init; }
    public string? Error { get; init; }
    public List<SendItemResult> Items { get; init; } = new();
    public List<SendTransferDto> Transfers { get; init; } = new();
}

internal sealed class HistoryItemDto
{
    public int Id { get; init; }
    public string Direction { get; init; } = string.Empty;
    public string? PeerId { get; init; }
    public string? PeerName { get; init; }
    public string FileName { get; init; } = string.Empty;
    public long FileSize { get; init; }
    public string Status { get; init; } = string.Empty;
    public string? ErrorMessage { get; init; }
    public DateTime CreatedAt { get; init; }
    public string SavePath { get; init; } = string.Empty;
    public string? FilePath { get; init; }
    public string? Message { get; init; }
    public bool IsMessage { get; init; }
}

internal sealed class HistoryResult
{
    public bool Ok { get; init; } = true;
    public int Total { get; init; }
    public int Count { get; init; }
    public int Limit { get; init; }
    public int? BeforeId { get; init; }
    public string Direction { get; init; } = "all";
    public List<HistoryItemDto> Items { get; init; } = new();
}

internal sealed class HistoryClearResult
{
    public bool Ok { get; init; }
    public int Removed { get; init; }
}

internal sealed class TrustEntryDto
{
    public string Id { get; init; } = string.Empty;
    public string Fingerprint { get; init; } = string.Empty;
    public string? NotAfterUtc { get; init; }
}

internal sealed class TrustResult
{
    public bool Ok { get; init; } = true;
    public string DataDir { get; init; } = string.Empty;
    public List<TrustEntryDto> FileShare { get; init; } = new();
    public List<TrustEntryDto> LocalSend { get; init; } = new();
}

internal sealed class TrustMutationResult
{
    public bool Ok { get; init; }
    public string Protocol { get; init; } = "all";
    public bool FileShareChanged { get; init; }
    public bool LocalSendChanged { get; init; }
    public string? Error { get; init; }
}

internal sealed class SmokeStepResult
{
    public string Name { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public long DurationMs { get; init; }
    public string? Detail { get; init; }
    public string? Error { get; init; }
}

internal sealed class SmokeResult
{
    public bool Ok { get; init; }
    public long DurationMs { get; init; }
    public string DataDir { get; init; } = string.Empty;
    public bool Kept { get; init; }
    public int Total { get; init; }
    public int Passed { get; init; }
    public int Failed { get; init; }
    public List<SmokeStepResult> Steps { get; init; } = new();
}

/// <summary>长驻命令（receive）输出的事件行（NDJSON）。空字段不序列化。</summary>
internal sealed class CliEvent
{
    public string Event { get; init; } = string.Empty;
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
    public string? Source { get; init; }
    public string? TransferId { get; init; }
    public string? Direction { get; init; }
    public string? FileName { get; init; }
    public long? FileSize { get; init; }
    public long? TransferredSize { get; init; }
    public string? Status { get; init; }
    public string? Error { get; init; }
    public string? SenderId { get; init; }
    public string? SenderName { get; init; }
    public string? PeerId { get; init; }
    public string? PeerName { get; init; }
    public bool? IsMessage { get; init; }
    public string? Message { get; init; }
    public string? FilePath { get; init; }
    public string? SavePath { get; init; }
    public string? SavedFileName { get; init; }
    public string? SaveDirectory { get; init; }
    public string? Sha256 { get; init; }
    public string? DeviceId { get; init; }
    public string? DeviceName { get; init; }
    public string? Alias { get; init; }
    public string? IpAddress { get; init; }
    public int? Port { get; init; }
    public string? Protocol { get; init; }
    public string? DeviceType { get; init; }
    public bool? SupportsTls { get; init; }
    public bool? Tls { get; init; }
    public string? Fingerprint { get; init; }
    public string? KnownFingerprint { get; init; }
    public string? NewFingerprint { get; init; }
    public bool? UsesHttps { get; init; }
    public string? Endpoint { get; init; }
    public string? LocalSendEndpoint { get; init; }
    public int? LocalSendPort { get; init; }
    public string? DataDir { get; init; }
    public string? Decision { get; init; }
    public string? Reason { get; init; }
    public int? Completed { get; init; }
    public int? Requested { get; init; }
    public int? Pid { get; init; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(CliErrorResult))]
[JsonSerializable(typeof(DoctorResult))]
[JsonSerializable(typeof(DoctorCheck))]
[JsonSerializable(typeof(SettingsResult))]
[JsonSerializable(typeof(SettingsDto))]
[JsonSerializable(typeof(DiscoverResult))]
[JsonSerializable(typeof(DeviceDto))]
[JsonSerializable(typeof(PeerDto))]
[JsonSerializable(typeof(ProbeResult))]
[JsonSerializable(typeof(FileShareProbeInfo))]
[JsonSerializable(typeof(LocalSendProbeInfo))]
[JsonSerializable(typeof(SendResult))]
[JsonSerializable(typeof(SendItemResult))]
[JsonSerializable(typeof(SendTransferDto))]
[JsonSerializable(typeof(HistoryResult))]
[JsonSerializable(typeof(HistoryItemDto))]
[JsonSerializable(typeof(HistoryClearResult))]
[JsonSerializable(typeof(TrustResult))]
[JsonSerializable(typeof(TrustEntryDto))]
[JsonSerializable(typeof(TrustMutationResult))]
[JsonSerializable(typeof(SmokeResult))]
[JsonSerializable(typeof(SmokeStepResult))]
[JsonSerializable(typeof(CliEvent))]
[JsonSerializable(typeof(Dictionary<string, string>), TypeInfoPropertyName = "StringMap")]
internal partial class CliJsonContext : JsonSerializerContext
{
}
