using FileShare.Core.Network.Discovery;
using FileShare.LocalSend;
using Microsoft.Extensions.Logging;

namespace FileShare.Presentation.LocalSend;

/// <summary>
/// 手动连接时对 LocalSend 设备的兜底探测：桌面端与移动端共用同一套地址解析与异常处理规则。
/// </summary>
public static class LocalSendProbe
{
    /// <summary>
    /// 尝试把用户输入的地址按 LocalSend 协议探测一次（仅在互通服务运行时有效）。
    /// </summary>
    /// <param name="host">LocalSend 互通宿主。</param>
    /// <param name="input">用户输入的地址（支持 ip、ip:port、[ipv6]:port、主机名）。</param>
    /// <param name="defaultPort">未显式指定端口时使用的 LocalSend 默认端口。</param>
    /// <param name="logger">可选日志。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public static async Task<LocalSendPeer?> TryProbeAsync(
        ILocalSendInteropHost? host,
        string? input,
        int defaultPort,
        ILogger? logger = null,
        CancellationToken cancellationToken = default)
    {
        if (host is null || !host.IsRunning || string.IsNullOrWhiteSpace(input))
        {
            return null;
        }

        if (!DeviceAddress.TryParse(input.Trim(), defaultPort, out var address, out _))
        {
            return null;
        }

        try
        {
            return await host.ProbePeerAsync(address.Host, address.Port, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger?.LogDebug(ex, "探测 LocalSend 设备失败: {Address}:{Port}", address.Host, address.Port);
            return null;
        }
    }
}
