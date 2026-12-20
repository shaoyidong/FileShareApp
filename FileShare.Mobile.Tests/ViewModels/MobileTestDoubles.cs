using System;
using System.Threading.Tasks;
using FileShare.Mobile.ViewModels;

namespace FileShare.Mobile.Tests.ViewModels;

/// <summary>测试用外壳：UI 线程投递同步执行，避免依赖固定 Sleep 等待。</summary>
internal sealed class FakeShellContext : IMobileShellContext
{
    public string StatusMessage { get; set; } = string.Empty;

    public void RunOnUiThread(Action action) => action();

    public void RunOnUiThread(Func<Task> action) => action().GetAwaiter().GetResult();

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
}
