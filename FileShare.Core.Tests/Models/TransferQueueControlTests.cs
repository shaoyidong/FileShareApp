using FileShare.Core.Models;

namespace FileShare.Core.Tests.Models;

/// <summary>
/// <see cref="TransferQueueControl"/> 的暂停/恢复/取消语义：
/// 等待必须是事件唤醒而非轮询延时，因此未恢复时应保持未完成，恢复/取消/释放后立即完成。
/// </summary>
public class TransferQueueControlTests
{
    [Fact]
    public async Task WaitWhilePausedAsync_CompletesImmediately_WhenNotPaused()
    {
        using var queue = new TransferQueueControl();

        var waitTask = queue.WaitWhilePausedAsync(TestContext.Current.CancellationToken);

        Assert.True(waitTask.IsCompletedSuccessfully);
        await waitTask;
    }

    [Fact]
    public async Task WaitWhilePausedAsync_BlocksUntilResume()
    {
        using var queue = new TransferQueueControl();
        queue.Pause();

        var waitTask = queue.WaitWhilePausedAsync(TestContext.Current.CancellationToken);

        // 未恢复前不应完成（旧实现每 150ms 轮询一次，这里只验证阻塞语义）
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.False(waitTask.IsCompleted);

        queue.Resume();

        await waitTask.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.True(queue.IsPaused == false);
    }

    [Fact]
    public async Task WaitWhilePausedAsync_PauseAgain_AfterResume_BlocksAgain()
    {
        using var queue = new TransferQueueControl();
        queue.Pause();

        var firstWait = queue.WaitWhilePausedAsync(TestContext.Current.CancellationToken);
        queue.Resume();
        await firstWait.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        queue.Pause();
        var secondWait = queue.WaitWhilePausedAsync(TestContext.Current.CancellationToken);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.False(secondWait.IsCompleted);

        queue.Resume();
        await secondWait.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task WaitWhilePausedAsync_ThrowsOperationCanceled_WhenQueueCancelled()
    {
        using var queue = new TransferQueueControl();
        queue.Pause();

        var waitTask = queue.WaitWhilePausedAsync(TestContext.Current.CancellationToken);
        Assert.False(waitTask.IsCompleted);

        queue.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => waitTask.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
        Assert.True(queue.IsCancelled);
    }

    [Fact]
    public async Task WaitWhilePausedAsync_ThrowsOperationCanceled_WhenCallerTokenCancelled()
    {
        using var queue = new TransferQueueControl();
        queue.Pause();
        using var callerCts = new CancellationTokenSource();

        var waitTask = queue.WaitWhilePausedAsync(callerCts.Token);
        Assert.False(waitTask.IsCompleted);

        callerCts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => waitTask.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
        Assert.False(queue.IsCancelled);
    }

    [Fact]
    public async Task WaitWhilePausedAsync_Unblocks_WhenDisposedWhilePaused()
    {
        var queue = new TransferQueueControl();
        queue.Pause();
        var waitTask = queue.WaitWhilePausedAsync(TestContext.Current.CancellationToken);

        queue.Dispose();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => waitTask.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
    }
}
