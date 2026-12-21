using System.Net.Sockets;

namespace LocalSend.Core.Http.Server;

/// <summary>
/// 入站连接套接字调优：关闭 Nagle 并启用 TCP keepalive（60 秒空闲 / 10 秒探测间隔），
/// 与上游 <c>packages/core/src/http/server/mod.rs</c> 的 <c>TCP_KEEPALIVE</c> 对齐。
/// </summary>
/// <remarks>
/// 掉线对端留下的半开连接会持续占用连接限额（全局 64 / 单 IP 8），
/// keepalive 探测失败后由内核回收套接字。选项为 best-effort。
/// </remarks>
internal static class AcceptedSocketConfigurator
{
    private const int KeepAliveIdleSeconds = 60;
    private const int KeepAliveIntervalSeconds = 10;

    public static void ConfigureAccepted(Socket socket)
    {
        try
        {
            socket.NoDelay = true;
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            // 对端立即断开：交给后续读取失败路径处理
        }

        try
        {
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, KeepAliveIdleSeconds);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, KeepAliveIntervalSeconds);
        }
        catch (Exception ex) when (ex is SocketException or PlatformNotSupportedException
                                       or NotSupportedException or ObjectDisposedException)
        {
            // 个别平台不支持细粒度 keepalive：保留系统默认策略
        }
    }
}
