using FileShare.Core.Models;
using FileShare.Core.Network;
using FileShare.Core.Network.Discovery;
using FileShare.LocalSend;

namespace FileShare.Cli.Commands;

/// <summary>probe：探测指定地址上的 FileShare / LocalSend 服务。</summary>
internal static class ProbeCommand
{
    public static async Task<int> RunAsync(CliContext ctx)
    {
        ctx.Args.EnsurePositionalCount(1, "fileshare probe <地址> [--protocol all|fileshare|localsend] [--timeout <秒>] [--json]");
        var target = ctx.Parsed.Positionals[0].Trim();
        var protocol = ctx.Args.GetChoice("--protocol", "all", "fileshare", "localsend") ?? "all";
        var timeoutSeconds = ctx.Args.GetDouble("--timeout", 0.1, 600) ?? 10;
        var includeFileShare = protocol is "all" or "fileshare";
        var includeLocalSend = protocol is "all" or "localsend";

        var effective = CliSettings.Load(ctx);
        var settings = effective.Settings;
        var fileShareDefaultPort = settings.TransferPort;
        var localSendDefaultPort = LocalSendDefaults.DefaultPort;

        if (!DeviceAddress.TryParse(target, fileShareDefaultPort, out var fileShareAddress, out var parseError))
        {
            throw new CliUsageException($"无法解析地址 '{target}': {parseError}");
        }

        if (!DeviceAddress.TryParse(target, localSendDefaultPort, out var localSendAddress, out _))
        {
            localSendAddress = fileShareAddress;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ctx.CancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        var fsInfo = includeFileShare ? new FileShareProbeInfo { Found = false } : null;
        LocalSendProbeInfo? lsInfo = includeLocalSend ? new LocalSendProbeInfo { Found = false } : null;

        var tcpTargetPort = includeFileShare ? fileShareAddress.Port : localSendAddress.Port;
        var tcpReachable = false;
        string? tcpError = null;
        try
        {
            (tcpReachable, tcpError) = await CliServices
                .CheckTcpReachableAsync(fileShareAddress.Host, tcpTargetPort, 900, timeoutCts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ctx.CancellationToken.IsCancellationRequested)
        {
            tcpError = "连接超时";
        }

        if (includeFileShare)
        {
            DeviceInfo? probed = null;
            try
            {
                var localDevice = new DeviceInfo
                {
                    DeviceId = "cli-probe-" + Environment.ProcessId,
                    DeviceName = settings.DeviceName,
                    DeviceType = settings.DeviceType,
                    IpAddress = LocalNetworkHelper.GetPreferredIPv4Address(),
                    Port = settings.TransferPort,
                    SupportsTls = settings.TlsEnabled
                };

                var probeService = new DeviceProbeService(localDevice, fileShareAddress.Port, ctx.LoggerFactory);
                probed = await probeService.ProbeAsync(target, timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ctx.CancellationToken.IsCancellationRequested)
            {
                // 整体超时按未找到处理
            }
            catch (Exception ex)
            {
                ctx.WriteError($"FileShare 探测异常: {ex.Message}");
            }

            fsInfo = new FileShareProbeInfo
            {
                Found = probed is not null,
                Device = probed is null ? null : CliServices.ToDto(probed),
                Note = probed is not null
                    ? null
                    : LocalNetworkHelper.IsLocalAddress(ParseHostOrNone(fileShareAddress.Host))
                        ? "本机回环/本机地址不参与 UDP 设备探测（可参考 tcpReachable，或直接用 send 连接）"
                        : "未探测到 FileShare 设备（可能未运行、端口不可达或被防火墙拦截）"
            };
        }

        if (includeLocalSend)
        {
            LocalSendPeer? peer = null;
            try
            {
                var sender = CliServices.CreateLocalSendSender(
                    ctx.DataDir,
                    settings,
                    ctx.LoggerFactory,
                    TimeSpan.FromSeconds(Math.Min(5, timeoutSeconds)));
                var probeTimeout = TimeSpan.FromSeconds(Math.Min(5, timeoutSeconds));
                using var lsCts = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token);
                lsCts.CancelAfter(probeTimeout);
                peer = await sender.ProbeAsync(localSendAddress.Host, localSendAddress.Port, lsCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ctx.CancellationToken.IsCancellationRequested)
            {
                // 探测超时视为未找到
            }
            catch (Exception ex)
            {
                ctx.WriteError($"LocalSend 探测异常: {ex.Message}");
            }

            lsInfo = new LocalSendProbeInfo
            {
                Found = peer is not null,
                Peer = peer is null ? null : CliServices.ToDto(peer)
            };
        }

        var ok = (fsInfo?.Found ?? false) || (lsInfo?.Found ?? false);
        var result = new ProbeResult
        {
            Ok = ok,
            Address = target,
            Protocol = protocol,
            TcpReachable = tcpReachable,
            TcpError = tcpReachable ? null : tcpError,
            FileShare = fsInfo,
            LocalSend = lsInfo
        };

        ctx.WriteResult(result, CliJsonContext.Default.ProbeResult, RenderHuman);
        return ok ? 0 : 4;
    }

    private static System.Net.IPAddress ParseHostOrNone(string host)
    {
        return System.Net.IPAddress.TryParse(host, out var address) ? address : System.Net.IPAddress.None;
    }

    private static void RenderHuman(ProbeResult result)
    {
        Console.WriteLine($"探测 {result.Address}（协议 {result.Protocol}）: {(result.Ok ? "发现目标" : "未发现目标")}");
        Console.WriteLine($"  TCP 可达: {(result.TcpReachable ? "是" : $"否（{result.TcpError}）")}");

        if (result.FileShare is { } fileShare)
        {
            if (fileShare.Found && fileShare.Device is { } device)
            {
                Console.WriteLine(
                    $"  FileShare: {device.DeviceName} [{device.DeviceType}] {device.IpAddress}:{device.Port} " +
                    $"TLS={(device.SupportsTls ? "是" : "否")} id={device.DeviceId}");
            }
            else
            {
                Console.WriteLine($"  FileShare: 未找到（{fileShare.Note}）");
            }
        }

        if (result.LocalSend is { } localSend)
        {
            if (localSend.Found && localSend.Peer is { } peer)
            {
                Console.WriteLine(
                    $"  LocalSend: {peer.Alias} [{peer.DeviceType}/{peer.Protocol}] {peer.IpAddress}:{peer.Port} " +
                    $"指纹={(peer.Fingerprint.Length > 16 ? peer.Fingerprint[..16] + "…" : peer.Fingerprint)}");
            }
            else
            {
                Console.WriteLine("  LocalSend: 未找到");
            }
        }
    }
}
