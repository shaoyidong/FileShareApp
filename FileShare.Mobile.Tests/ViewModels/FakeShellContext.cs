using System;
using System.Threading;
using System.Threading.Tasks;
using FileShare.Mobile.ViewModels;
using FileShare.Presentation.Helpers;
using Xunit;

namespace FileShare.Mobile.Tests.ViewModels;

/// <summary>测试用外壳：只提供状态文本，UI 线程调度通过 <see cref="UiDispatcher"/> 内联执行。</summary>
internal sealed class FakeShellContext : IMobileShellContext
{
    public string StatusMessage { get; set; } = string.Empty;

    public UiThreadDispatcher UiDispatcher { get; } = new(new InlineSynchronizationContext());

    public static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 2000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline)
            {
                Assert.Fail("条件在超时时间内未满足");
            }

            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    private sealed class InlineSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => d(state);

        public override void Send(SendOrPostCallback d, object? state) => d(state);
    }
}
