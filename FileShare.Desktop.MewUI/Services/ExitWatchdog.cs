using System;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace FileShare.Desktop.MewUI.Services;

/// <summary>
/// 进程退出兜底看门狗：窗口已关闭但清理阶段因平台后端 / 原生资源释放卡住时，强制结束进程。
/// <para>
/// Win7 的 Win32+GDI 后端在个别环境下会在消息循环结束后的清理阶段阻塞，导致窗口与托盘都消失、
/// 进程却残留并占着单实例互斥量与端口，下一次启动失败。正常清理会远快于超时时间，
/// 只有卡死时才会走到强制退出，已经先把日志刷盘。
/// </para>
/// </summary>
internal static class ExitWatchdog
{
    /// <summary>
    /// 退出看门狗默认超时：Linux 清理 MewUI X11 后端可能较慢，保持 1.5 秒；
    /// Windows / macOS 给足 3 秒优雅停止传输。
    /// </summary>
    public static int DefaultDelayMs => OperatingSystem.IsLinux() ? 1500 : 3000;

    private static int _armed;

    /// <summary>启动一次性退出看门狗（重复调用只生效第一次）。</summary>
    public static void Arm(int delayMs)
    {
        if (Interlocked.Exchange(ref _armed, 1) != 0)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delayMs).ConfigureAwait(false);
            }
            catch
            {
                // 忽略取消/计时异常，直接兜底退出
            }

            try
            {
                Log.Information("退出清理超过 {Delay}ms 仍未结束，强制结束进程", delayMs);
                Log.CloseAndFlush();
            }
            catch
            {
                // 退出阶段不抛异常
            }

            try
            {
                // 直接终止当前进程：不等待托管 Finalizer / ProcessExit 处理器，
                // 避免这些阶段同样卡死时看门狗失效。OS 会回收 Mutex 与端口。
                using var process = System.Diagnostics.Process.GetCurrentProcess();
                process.Kill();
                return;
            }
            catch
            {
                Environment.Exit(0);
            }
        });
    }
}