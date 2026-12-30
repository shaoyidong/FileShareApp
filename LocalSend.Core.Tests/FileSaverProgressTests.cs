using System.IO;
using System.Threading.Channels;
using LocalSend.Core.Http.Server.Common;
using Xunit;

namespace LocalSend.Core.Tests;

/// <summary>
/// FileSaver 向 <see cref="FileUploadTarget.PathTarget.ProgressTx"/> 上报累计写入字节数：
/// 接收端据此事件驱动刷新进度，不再轮询目标文件大小。
/// </summary>
public class FileSaverProgressTests
{
    [Fact]
    public async Task SaveReqToTargetAsync_WritesProgress_AndCompletesChannel()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "ls-filesaver-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var targetPath = Path.Combine(tempRoot, "payload.bin");
            var data = new byte[200 * 1024];
            Random.Shared.NextBytes(data);

            var progress = Channel.CreateBounded<ulong>(new BoundedChannelOptions(1)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = true
            });
            var resultTx = new TaskCompletionSource<Result<Unit, string>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var target = new FileUploadTarget.PathTarget(targetPath, resultTx, progress);

            await using var input = new MemoryStream(data);
            var ok = await FileSaver.SaveReqToTargetAsync(
                input, target, (ulong)data.Length, TestContext.Current.CancellationToken);

            Assert.True(ok);

            var reported = new List<ulong>();
            await foreach (var bytes in progress.Reader.ReadAllAsync(TestContext.Current.CancellationToken))
            {
                reported.Add(bytes);
            }

            Assert.NotEmpty(reported);
            Assert.Equal((ulong)data.Length, reported[^1]);
            Assert.Equal((ulong)data.Length, (ulong)new FileInfo(targetPath).Length);
        }
        finally
        {
            try
            {
                Directory.Delete(tempRoot, recursive: true);
            }
            catch (IOException)
            {
                // 清理失败不影响断言
            }
        }
    }

    [Fact]
    public async Task SaveReqToTargetAsync_SizeMismatch_StillCompletesProgressChannel()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "ls-filesaver-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var targetPath = Path.Combine(tempRoot, "short.bin");
            var data = new byte[8 * 1024];

            var progress = Channel.CreateBounded<ulong>(8);
            var resultTx = new TaskCompletionSource<Result<Unit, string>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var target = new FileUploadTarget.PathTarget(targetPath, resultTx, progress);

            await using var input = new MemoryStream(data);
            // 声明比实际大：写入端以校验失败结束，但进度通道仍应关闭，消费者不会挂起
            var ok = await FileSaver.SaveReqToTargetAsync(
                input, target, (ulong)data.Length + 1024, TestContext.Current.CancellationToken);

            Assert.False(ok);
            await foreach (var _ in progress.Reader.ReadAllAsync(TestContext.Current.CancellationToken))
            {
                // 排空通道；若未关闭这里会超时
            }
        }
        finally
        {
            try
            {
                Directory.Delete(tempRoot, recursive: true);
            }
            catch (IOException)
            {
                // 清理失败不影响断言
            }
        }
    }
}
