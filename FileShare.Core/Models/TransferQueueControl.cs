namespace FileShare.Core.Models;

/// <summary>
/// 发送队列控制器：支持「暂停 / 继续 / 取消」一批文件（在文件之间生效，当前文件不会被中断）。
/// <para>用于「发送文件夹」这类长任务：用户可以先暂停，等对端准备好再继续。</para>
/// </summary>
/// <remarks>
/// 暂停等待由 <see cref="TaskCompletionSource"/> 事件唤醒（<see cref="Resume"/> / <see cref="Cancel"/> /
/// <see cref="Dispose"/>），不再以固定间隔轮询；暂停与恢复的并发切换由 <see cref="_gate"/> 串行化。
/// </remarks>
public sealed class TransferQueueControl : IDisposable
{
    private readonly object _gate = new();
    private readonly CancellationTokenSource _cts = new();
    private TaskCompletionSource _resumeSignal = NewSignal();
    private bool _paused;
    private bool _disposed;

    /// <summary>本队列的取消令牌。</summary>
    public CancellationToken Token => _cts.Token;

    /// <summary>是否处于暂停状态。</summary>
    public bool IsPaused
    {
        get
        {
            lock (_gate)
            {
                return _paused;
            }
        }
    }

    /// <summary>是否已取消。</summary>
    public bool IsCancelled => _cts.IsCancellationRequested;

    /// <summary>暂停（当前文件传完后停在下一个文件之前）。</summary>
    public void Pause()
    {
        lock (_gate)
        {
            _paused = true;
        }
    }

    /// <summary>继续。</summary>
    public void Resume()
    {
        TaskCompletionSource signal;
        lock (_gate)
        {
            _paused = false;
            signal = _resumeSignal;
            _resumeSignal = NewSignal();
        }

        signal.TrySetResult();
    }

    /// <summary>取消整批发送。</summary>
    public void Cancel()
    {
        try
        {
            _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 已释放
        }

        SignalWaiters();
    }

    /// <summary>
    /// 若处于暂停状态则等待，直到继续、取消或外部取消。
    /// </summary>
    internal async Task WaitWhilePausedAsync(CancellationToken cancellationToken)
    {
        var queueToken = _cts.Token;

        while (true)
        {
            Task signal;
            lock (_gate)
            {
                queueToken.ThrowIfCancellationRequested();
                if (!_paused)
                {
                    break;
                }

                signal = _resumeSignal.Task;
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, queueToken);
            await signal.WaitAsync(linked.Token).ConfigureAwait(false);
        }

        // 与旧实现一致：即使未处于暂停态，取消后也必须让调用方观察到取消。
        queueToken.ThrowIfCancellationRequested();
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _paused = false;
        }

        try
        {
            _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 已释放
        }

        SignalWaiters();
        _cts.Dispose();
    }

    private void SignalWaiters()
    {
        TaskCompletionSource signal;
        lock (_gate)
        {
            signal = _resumeSignal;
            _resumeSignal = NewSignal();
        }

        signal.TrySetResult();
    }

    private static TaskCompletionSource NewSignal()
        => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
