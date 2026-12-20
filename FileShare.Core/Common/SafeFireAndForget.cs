namespace FileShare.Core.Common;

/// <summary>
/// 把「无法 await 的入口」（框架事件处理器、命令回调、取消订阅的回调）收敛到唯一一处异常观察点。
/// </summary>
/// <remarks>
/// 直接写 <c>async void</c> 时异常会进入未观察任务，轻则静默丢失、重则打崩进程；
/// 这里统一 await 并记录，让 fire-and-forget 变成「有日志的 fire-and-forget」。
/// 取消（<see cref="OperationCanceledException"/>）属于正常路径，不记录。
/// </remarks>
public static class SafeFireAndForget
{
    /// <summary>
    /// 启动一个不等待的任务，异常交给 <paramref name="onError"/>（未提供时写入调试输出）。
    /// </summary>
    public static void Run(Func<Task> operation, Action<Exception>? onError = null)
    {
        ArgumentNullException.ThrowIfNull(operation);
        _ = RunAsync(operation, onError);
    }

    private static async Task RunAsync(Func<Task> operation, Action<Exception>? onError)
    {
        try
        {
            await operation().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // 页面关闭 / 任务取消属于正常路径
        }
        catch (Exception ex)
        {
            if (onError is not null)
            {
                onError(ex);
                return;
            }

            System.Diagnostics.Debug.WriteLine($"[SafeFireAndForget] 未处理的异步异常: {ex}");
        }
    }
}
