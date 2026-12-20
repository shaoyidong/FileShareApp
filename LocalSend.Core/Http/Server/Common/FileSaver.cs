using System.IO;
using System.Threading.Channels;

namespace LocalSend.Core.Http.Server.Common;

/// <summary>
/// 把上传请求体保存到 <see cref="FileUploadTarget"/> 的工具，
/// 对应 Rust 端 <c>src/http/server/common/save.rs</c> 中的
/// <c>save_req_to_target</c> 和 <c>write_file_from_receiver</c>。
/// </summary>
public static class FileSaver
{
    /// <summary>上传通道容量，对应 Rust 端 UPLOAD_CHANNEL_CAPACITY。</summary>
    public const int UploadChannelCapacity = 16;

    /// <summary>
    /// 从 <paramref name="input"/> 读取上传数据块并转发到 <paramref name="target"/>，
    /// 等待目标报告结果后返回是否成功。
    /// </summary>
    public static async Task<bool> SaveReqToTargetAsync(
        Stream input, FileUploadTarget target, ulong fileSize, CancellationToken ct = default)
    {
        // 把 target 解析成统一的 (binary_tx, result_task) 二元组。
        Channel<byte[]> binaryTx;
        Task<Result<Unit, string>> resultTask;

        switch (target)
        {
            case FileUploadTarget.StreamTarget s:
                binaryTx = s.BinaryTx;
                resultTask = s.ResultRx.Task;
                break;
            case FileUploadTarget.PathTarget p:
                var (tx, rx) = SpawnFileWriter(p.Path, fileSize, p.ResultTx, p.ProgressTx);
                binaryTx = tx;
                resultTask = rx;
                break;
            default:
                throw new InvalidOperationException("Unknown FileUploadTarget");
        }

        bool streamError = false;
        byte[] buffer = new byte[64 * 1024];
        try
        {
            while (true)
            {
                int n = await input.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (n == 0) break;
                var chunk = new byte[n];
                Buffer.BlockCopy(buffer, 0, chunk, 0, n);
                if (!await binaryTx.Writer.WaitToWriteAsync(ct).ConfigureAwait(false)
                    || !binaryTx.Writer.TryWrite(chunk))
                {
                    streamError = true;
                    break;
                }
            }
        }
        // 读取端失败（对端断开、请求体不完整、取消）统一转成落盘失败；
        // 异常来源限定为流读取/通道写入，其余异常继续向上抛给路由层处理。
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or System.Net.Sockets.SocketException)
        {
            streamError = true;
        }
        finally
        {
            binaryTx.Writer.TryComplete();
        }

        if (streamError)
        {
            return false;
        }

        var result = await resultTask.ConfigureAwait(false);
        return result.IsOk;
    }

    /// <summary>
    /// 启动后台任务，把接收到的数据块写入 <paramref name="path"/>。
    /// 返回写入通道与最终结果的 Task；<paramref name="progressTx"/> 非空时每写入一块上报累计字节数。
    /// 对应 Rust 端 <c>spawn_file_writer</c>。
    /// </summary>
    private static (Channel<byte[]> Tx, Task<Result<Unit, string>> Result) SpawnFileWriter(
        string path, ulong expectedSize, TaskCompletionSource<Result<Unit, string>> resultTcs,
        Channel<ulong>? progressTx)
    {
        var channel = Channel.CreateBounded<byte[]>(UploadChannelCapacity);
        var internalTcs = new TaskCompletionSource<Result<Unit, string>>();

        _ = Task.Run(async () =>
        {
            try
            {
                var dir = System.IO.Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                using var fs = File.Create(path);
                ulong written = 0;
                await foreach (var chunk in channel.Reader.ReadAllAsync().ConfigureAwait(false))
                {
                    written += (ulong)chunk.Length;
                    if (written > expectedSize)
                    {
                        var err = Result<Unit, string>.Err(
                            $"Expected {expectedSize} bytes, received at least {written}");
                        resultTcs.TrySetResult(err);
                        internalTcs.TrySetResult(err);
                        return;
                    }
                    await fs.WriteAsync(chunk).ConfigureAwait(false);
                    progressTx?.Writer.TryWrite(written);
                }
                await fs.FlushAsync().ConfigureAwait(false);
                if (written != expectedSize)
                {
                    var err = Result<Unit, string>.Err(
                        $"Expected {expectedSize} bytes, received {written}");
                    resultTcs.TrySetResult(err);
                    internalTcs.TrySetResult(err);
                    return;
                }
                var ok = Result<Unit, string>.Ok(default);
                resultTcs.TrySetResult(ok);
                internalTcs.TrySetResult(ok);
            }
            catch (Exception ex)
            {
                var err = Result<Unit, string>.Err(ex.Message);
                resultTcs.TrySetResult(err);
                internalTcs.TrySetResult(err);
            }
            finally
            {
                // 无论成功/失败都关闭进度通道，消费者据此结束监听（不再轮询文件大小）。
                progressTx?.Writer.TryComplete();
            }
        });

        return (channel, internalTcs.Task);
    }
}
