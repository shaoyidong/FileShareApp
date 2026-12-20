using System.Text;
using System.Text.Json;
using FileShare.Core.Common;
using Microsoft.Extensions.Logging;

namespace FileShare.Core.Network;

/// <summary>
/// 传输协议的帧编解码：4 字节长度前缀 + UTF-8 JSON 正文。
/// </summary>
/// <remarks>
/// 从 <see cref="TcpFileTransferService"/> 抽出：连接编排不该关心字节布局，
/// 帧格式（长度上限、短包、JSON 解析失败）集中在这里，收发两侧共用同一套规则。
/// </remarks>
internal static class TransferFrameCodec
{
    /// <summary>单帧正文上限（10MB）。超过视为异常流量，直接断开连接。</summary>
    public const int MaxFrameBytes = 10 * 1024 * 1024;

    /// <summary>发送一个请求帧。</summary>
    public static Task SendRequestAsync(Stream stream, TransferRequest request, CancellationToken cancellationToken = default)
    {
        var json = JsonSerializer.Serialize(request, SourceGenerationContext.Default.TransferRequest);
        return WriteFrameAsync(stream, json, cancellationToken);
    }

    /// <summary>发送一个响应帧。</summary>
    public static Task SendResponseAsync(Stream stream, TransferResponse response, CancellationToken cancellationToken = default)
    {
        var json = JsonSerializer.Serialize(response, SourceGenerationContext.Default.TransferResponse);
        return WriteFrameAsync(stream, json, cancellationToken);
    }

    /// <summary>发送一个拒绝响应帧。</summary>
    public static Task SendErrorResponseAsync(
        string transferId,
        Stream stream,
        string message,
        CancellationToken cancellationToken)
    {
        return SendResponseAsync(stream, new TransferResponse
        {
            TransferId = transferId,
            Accepted = false,
            Message = message
        }, cancellationToken);
    }

    /// <summary>
    /// 读取一个响应帧。连接正常关闭或帧非法时返回 <c>null</c>，由调用方按「无响应」处理。
    /// </summary>
    public static async Task<TransferResponse?> ReceiveResponseAsync(
        Stream stream,
        ILogger logger,
        CancellationToken cancellationToken = default)
    {
        var headerBytes = await ReadExactlyAsync(stream, 4, cancellationToken).ConfigureAwait(false);
        // 读到短包说明对端在写完长度头之前就关了连接；直接 BitConverter.ToInt32 会抛
        // ArgumentOutOfRangeException，把一次正常关闭误报成异常失败。
        if (headerBytes.Length < 4)
        {
            logger.LogWarning("接收响应时连接已关闭（只读到 {Count}/4 字节头）", headerBytes.Length);
            return null;
        }

        var headerLength = BitConverter.ToInt32(headerBytes, 0);
        if (headerLength <= 0 || headerLength > MaxFrameBytes)
        {
            logger.LogWarning("无效的响应头长度: {Length}", headerLength);
            return null;
        }

        var responseBytes = await ReadExactlyAsync(stream, headerLength, cancellationToken).ConfigureAwait(false);
        if (responseBytes.Length < headerLength)
        {
            logger.LogWarning("接收响应时连接被提前关闭（{Read}/{Total} 字节）", responseBytes.Length, headerLength);
            return null;
        }

        try
        {
            var responseJson = Encoding.UTF8.GetString(responseBytes);
            return JsonSerializer.Deserialize<TransferResponse>(
                responseJson, SourceGenerationContext.Default.TransferResponse);
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "响应 JSON 解析失败");
            return null;
        }
    }

    /// <summary>
    /// 读取指定长度的字节；对端提前关闭时返回已读到的短包（长度可能小于 <paramref name="length"/>）。
    /// </summary>
    public static async Task<byte[]> ReadExactlyAsync(
        Stream stream,
        int length,
        CancellationToken cancellationToken = default)
    {
        var buffer = new byte[length];
        var totalBytesRead = 0;

        while (totalBytesRead < length)
        {
            var bytesRead = await stream.ReadAsync(
                buffer.AsMemory(totalBytesRead, length - totalBytesRead),
                cancellationToken).ConfigureAwait(false);
            if (bytesRead == 0)
            {
                return buffer[..totalBytesRead];
            }

            totalBytesRead += bytesRead;
        }

        return buffer;
    }

    private static async Task WriteFrameAsync(Stream stream, string json, CancellationToken cancellationToken)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var header = BitConverter.GetBytes(body.Length);

        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(body, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
}
