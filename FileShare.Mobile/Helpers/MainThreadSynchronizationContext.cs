using System;
using System.Runtime.ExceptionServices;
using System.Threading;
using Microsoft.Maui.ApplicationModel;

namespace FileShare.Mobile.Helpers;

/// <summary>
/// 把 MAUI 主线程封装为标准的 <see cref="SynchronizationContext"/>，
/// 作为移动端 <see cref="FileShare.Presentation.Helpers.UiThreadDispatcher"/> 的底层上下文。
/// </summary>
public sealed class MainThreadSynchronizationContext : SynchronizationContext
{
    public override void Post(SendOrPostCallback d, object? state)
    {
        ArgumentNullException.ThrowIfNull(d);

        if (MainThread.IsMainThread)
        {
            d(state);
            return;
        }

        MainThread.BeginInvokeOnMainThread(() => d(state));
    }

    public override void Send(SendOrPostCallback d, object? state)
    {
        ArgumentNullException.ThrowIfNull(d);

        if (MainThread.IsMainThread)
        {
            d(state);
            return;
        }

        Exception? error = null;
        using var completed = new ManualResetEventSlim();
        MainThread.BeginInvokeOnMainThread(() =>
        {
            try
            {
                d(state);
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                completed.Set();
            }
        });

        completed.Wait();
        if (error is not null)
        {
            ExceptionDispatchInfo.Capture(error).Throw();
        }
    }
}
