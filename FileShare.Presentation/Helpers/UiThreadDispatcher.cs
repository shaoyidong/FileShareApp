using System;
using System.Threading;
using System.Threading.Tasks;
using FileShare.Core.Common;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FileShare.Presentation.Helpers;

/// <summary>
/// 基于 <see cref="SynchronizationContext"/> 的统一 UI 线程调度器。
/// 共享层只依赖 SynchronizationContext，不直接引用 Avalonia / MewUI / MAUI 的 Dispatcher 或 MainThread。
/// </summary>
public sealed class UiThreadDispatcher
{
    private readonly SynchronizationContext _uiContext;
    private readonly ILogger _logger;

    public UiThreadDispatcher(SynchronizationContext uiContext, ILogger? logger = null)
    {
        _uiContext = uiContext ?? throw new ArgumentNullException(nameof(uiContext));
        _logger = logger ?? NullLogger.Instance;
    }

    /// <summary>当前线程是否就是调度器绑定的 UI 线程。</summary>
    public bool IsCurrentThread => SynchronizationContext.Current == _uiContext;

    /// <summary>在 UI 线程执行操作；已在 UI 线程时直接执行，否则投递到 UI 上下文。异常会被捕获并记录日志。</summary>
    public void Run(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        if (IsCurrentThread)
        {
            InvokeSafely(action);
            return;
        }

        _uiContext.Post(_ => InvokeSafely(action), null);
    }

    /// <summary>把异步操作投递到 UI 线程执行；异常由 <see cref="SafeFireAndForget"/> 观察并记录日志。</summary>
    public void Run(Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        Run(() => SafeFireAndForget.Run(
            action,
            ex => _logger.LogWarning(ex, "在 UI 线程执行异步操作失败")));
    }

    /// <summary>在 UI 线程执行有返回值的操作；已在 UI 线程时直接执行，否则异步投递到 UI 上下文。</summary>
    public Task<T> InvokeAsync<T>(Func<T> func)
    {
        ArgumentNullException.ThrowIfNull(func);

        if (IsCurrentThread)
        {
            try
            {
                return Task.FromResult(func());
            }
            catch (Exception ex)
            {
                return Task.FromException<T>(ex);
            }
        }

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _uiContext.Post(_ =>
        {
            try
            {
                tcs.TrySetResult(func());
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        }, null);
        return tcs.Task;
    }

    private void InvokeSafely(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "在 UI 线程执行操作失败");
        }
    }
}
