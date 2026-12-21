using System.Net.Sockets;

namespace FileShare.Core.Network;

/// <summary>
/// 入站连接套接字调优：关闭 Nagle 并启用 TCP keepalive，与 LocalSend 上游
/// <c>TCP_KEEPALIVE</c>（60 秒空闲 / 10 秒探测间隔）保持一致。
/// </summary>
/// <remarks>
/// 对端掉线、休眠或断电后不会发送 FIN/RST，半开连接会一直占用并发连接限额；
/// keepalive 探测失败后由内核回收套接字，避免连接名额长期泄漏。
/// 选项均为 best-effort：个别平台不支持细粒度参数时保留系统默认策略。
/// </remarks>
internal static class TcpSocketConfigurator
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
            // 对端在 accept 后立即断开时套接字可能已失效，交给后续读取自然失败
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
            // 平台不支持细粒度 keepalive：保留系统默认值即可，不影响服务
        }
    }
}
