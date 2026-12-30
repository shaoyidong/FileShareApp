using FileShare.Core.Crypto;
using FileShare.Core.Models;

namespace FileShare.Core.Network;

/// <summary>
/// 文件传输服务契约（<see cref="Services.FileShareServiceManager"/> 面向的抽象）。
/// <para>
/// 管理器只依赖本接口编排收发生命周期、转发事件；默认实现为
/// <see cref="TcpFileTransferService"/>，测试可注入替身而不绑定真实端口。
/// </para>
/// </summary>
public interface IFileTransferService : IDisposable
{
    /// <summary>收到传输请求（发送或接收）时触发。</summary>
    event Action<FileTransferInfo>? OnTransferRequestSendAndReceive;

    /// <summary>传输进度更新时触发。</summary>
    event Action<FileTransferInfo>? OnTransferProgressUpdated;

    /// <summary>传输完成（成功 / 失败 / 取消）时触发。</summary>
    event Action<FileTransferInfo, string?>? OnTransferCompleted;

    /// <summary>是否启用 TLS 加密传输。</summary>
    bool TlsEnabled { get; }

    /// <summary>证书指纹信任库（仅启用 TLS 时非空）。</summary>
    FingerprintStore? FingerprintStore { get; }

    /// <summary>启动服务（开始监听）。</summary>
    Task StartAsync();

    /// <summary>优雅停止服务。</summary>
    Task StopAsync();

    /// <summary>带超时的优雅停止。</summary>
    Task StopAsync(TimeSpan gracefulTimeout);

    /// <summary>立即强制停止。</summary>
    void Stop();

    /// <summary>发送单个文件到目标设备。</summary>
    /// <param name="senderDeviceName">发送方设备名（随请求带给对端，供对端在未发现设备时仍能显示「来自 xxx」）。</param>
    Task<bool> SendFileAsync(
        string filePath,
        DeviceInfo targetDevice,
        string senderId,
        string? relativePath = null,
        string? fileNameOverride = null,
        string? senderDeviceName = null,
        CancellationToken cancellationToken = default);

    /// <summary>发送一条原生文本消息。</summary>
    Task<bool> SendTextMessageAsync(
        string text,
        DeviceInfo targetDevice,
        string senderId,
        string? senderDeviceName = null);

    /// <summary>处理用户对传输请求的选择。</summary>
    void HandleTransferRequest(string transferId, bool accept, string? savePath = null);

    /// <summary>取消一笔传输。</summary>
    void CancelTransfer(string transferId);
}
