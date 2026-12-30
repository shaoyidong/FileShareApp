using Avalonia;
using Avalonia.Media;
using Avalonia.Win32;
using FileShare.Desktop.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using System;
using FileShare.Presentation.Helpers;

namespace FileShare.Desktop
{
    internal sealed class Program
    {
        // Initialization code. Don't use any Avalonia, third-party APIs or any
        // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
        // yet and stuff might break.
        [STAThread]
        public static void Main(string[] args)
        {
            // 第零步：单实例检测——必须在任何初始化（本地库提取、日志、IoC、端口占用）之前。
            // 第二个实例在这里就弹原生提示并退出，绝不往下走，避免抢端口 / 重复托盘图标。
            // using 让守卫活到 Main 结束：正常 Shutdown、启动异常 thrown 两条路径都会释放 Mutex。
            // 崩溃 / 强杀则由 OS 在进程终止时回收句柄，不留下需要清理的状态文件。
            using var singleInstance = new SingleInstanceGuard();
            try
            {
                if (!singleInstance.TryAcquire())
                {
                    SingleInstanceNotice.Show();
                    return;
                }
            }
            catch (Exception ex)
            {
                // 检测本身出意外时放行启动（可用性优先），仅写 stderr。
                Console.Error.WriteLine($"[SingleInstance] 检测失败，放行启动: {ex.Message}");
            }

            // 第一步：先加载所有本地库
            NativeLibraryBootstrapper.ExtractAndLoad();

            var serviceProvider = ServiceCompositionRoot.Build();
            var logger = serviceProvider.GetRequiredService<ILogger<Program>>();
            // 第二步：再构建Avalonia应用（容器通过 App 构造函数注入，不经静态变量）
            try
            {
                BuildAvaloniaApp(serviceProvider)
                    .StartWithClassicDesktopLifetime(args);
            }
            catch (Exception ex)
            {
                logger.LogCritical(ex, "Application terminated unexpectedly during startup");
                throw;
            }
            finally
            {
                Log.CloseAndFlush();
            }
        }

        // Avalonia configuration, don't remove; also used by visual designer.
        public static AppBuilder BuildAvaloniaApp(IServiceProvider? serviceProvider = null)
        {
            var fontOptions = new FontManagerOptions();

            // 根据操作系统设置不同的默认字体
            if (OperatingSystem.IsWindows())
            {
                fontOptions.DefaultFamilyName = "Microsoft YaHei"; // Windows 上的微软雅黑
                fontOptions.FontFallbacks = new[]
                {
                    new FontFallback { FontFamily = "SimSun" },    // 宋体
                    new FontFallback { FontFamily = "Arial" }
                };
            }
            else if (OperatingSystem.IsLinux())
            {
                fontOptions.DefaultFamilyName = "Noto Sans CJK SC"; // Linux 上的思源黑体
                fontOptions.FontFallbacks = new[]
                {
                    new FontFallback { FontFamily = "WenQuanYi Micro Hei" }, // 文泉驿微米黑
                    new FontFallback { FontFamily = "DejaVu Sans" }
                };
            }
            else
            {
                // 其他操作系统的默认配置
                fontOptions.DefaultFamilyName = "PingFang SC"; // macOS 上的苹方
            }
            var builder = AppBuilder.Configure(() => new App(serviceProvider))
                .UsePlatformDetect()
                .With(fontOptions);

            if (OperatingSystem.IsWindows())
            {
                // 合成模式不覆盖，沿用 Avalonia 的默认优先级：
                //   WinUIComposition → DirectComposition → RedirectionSurface。
                // 显式写数组的唯一作用是调整优先级；本项目没有必须把某个模式提前的理由，
                // 交给运行时按系统能力自动挑更省心（也避免以后新增模式时漏配）。
                //
                // 各模式的能力边界（决定实际命中哪一个）：
                //   WinUIComposition   Win10 1803+，唯一支持亚克力 / Mica 的模式；
                //   DirectComposition  Win8+，纯 COM 调用，不依赖 WinRT；
                //   RedirectionSurface 兜底（Win7、无 GPU、ANGLE 初始化失败后的软件渲染）。
                //
                // 已知噪音：WinUIComposition 的 ICompositor5.RequestCommitAsync 在合成器提交超时时
                // 会打一条 Error，随后自行 force-trigger 下一个 tick —— 已自愈，不是应用异常。
                // 之前把 DirectComposition 提到首位就是为了绕开它；改回默认顺序后 Win10 1803+
                // 会走 WinUIComposition，这条日志可能在极端情况下重新出现（实测 5 次冷启动未复现）。
                builder = builder.With(new Win32PlatformOptions());
            }

            return builder;
        }
    }
}
