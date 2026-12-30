using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using CommunityToolkit.Mvvm.Messaging;
using FileShare.Core.Services;
using FileShare.Desktop.MewUI.Helpers;
using FileShare.Presentation.Localization;
using FileShare.Desktop.MewUI.Services;
using FileShare.Desktop.MewUI.ViewModels;
using FileShare.Desktop.MewUI.Views;
using FileShare.LocalSend;
using FileShare.Logging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using Shyd.Prism.Localization;
using FileShare.Presentation.Helpers;
using FileShare.Presentation.Services;

namespace FileShare.Desktop.MewUI;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // 冒烟自检：`FileShare.Desktop.MewUI[.exe] --smoke` 启动后渲染主窗口 8 秒自动退出（WSL 发布脚本用）
        var smokeMode = Array.Exists(args, a => string.Equals(a, "--smoke", StringComparison.OrdinalIgnoreCase));

        // 单实例检测：必须在任何初始化（日志、IoC、端口占用）之前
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
            Console.Error.WriteLine($"[SingleInstance] 检测失败，放行启动: {ex.Message}");
        }

        // 路径与日志
        var dataDirectory = AppPaths.GetDataDirectory();
        Directory.CreateDirectory(dataDirectory);

        // 原生库引导：把按平台嵌入程序集的 SQLite 等原生库解压到数据目录 native/ 并加载。
        // 必须早于 DI、日志与 MewUI 初始化（AOT 单文件发布产物不携带散落的原生库文件）。
        try
        {
            NativeLibraryBootstrapper.ExtractAndLoad();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[Native] 原生库引导失败: {ex.Message}");
        }

        var serilogLogger = SerilogSetup.CreateLogger(AppPaths.GetLogDirectory());
        Log.Logger = serilogLogger;

        IServiceProvider? provider = null;
        try
        {
            // 语言包初始化：必须早于任何访问 Loc 的代码（源语言 zh-CN）
            Loc.Initialize(dataDirectory, AppLanguagePacks.BuiltIn, new SourceLanguage("zh-CN", "简体中文"));

            provider = BuildServiceProvider(dataDirectory, serilogLogger);

            // 关于窗口动态内容：启动即生成/读取数据目录 about.json 并应用本地内容（与原 Avalonia 版一致）
            provider.GetRequiredService<IAboutContentService>().Initialize(dataDirectory);

            // 读取用户上次选择的语言（UIPreferences 构造时会校验语言代码，故在 Loc 初始化之后）
            var uiPreferences = provider.GetRequiredService<IUiPreferencesService>();
            var preferredLanguage = uiPreferences.Current.LanguageCode;
            Loc.SetLanguage(preferredLanguage);
            if (!string.Equals(preferredLanguage, Loc.LanguageCode, StringComparison.OrdinalIgnoreCase))
            {
                // 偏好里记录的语言包在当前平台/数据目录不可用，Loc 回退到了源语言（简体中文）；
                // 把偏好同步成实际生效的语言，保证设置页下拉框显示与界面一致，不会出现「界面中文、下拉框英文」。
                serilogLogger.Warning("偏好语言 {Preference} 不可用，回退并同步为 {Current}", preferredLanguage, Loc.LanguageCode);
                uiPreferences.SetLanguage(Loc.LanguageCode);
            }

            serilogLogger.Information("启动语言: 偏好 {Preference}，当前 {Current}，可选 {Packs}",
                uiPreferences.Current.LanguageCode, Loc.LanguageCode, string.Join(",", Loc.Packs.Select(p => p.Code)));

            var initialThemeVariant = ThemeModeHelper.ToVariant(uiPreferences.Current.ThemeMode);
            serilogLogger.Information("启动主题: 偏好 {Preference}，生效 {Mode}",
                uiPreferences.Current.ThemeMode, initialThemeVariant);

            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                if (e.ExceptionObject is Exception ex)
                {
                    serilogLogger.Fatal(ex, "Unhandled AppDomain exception");
                }
            };
            TaskScheduler.UnobservedTaskException += (_, e) =>
            {
                serilogLogger.Error(e.Exception, "Unobserved task exception");
                e.SetObserved();
            };

            var appHost = (AppHost)provider.GetRequiredService<IAppHost>();
            var mainViewModel = provider.GetRequiredService<MainViewModel>();
            var serviceManager = provider.GetRequiredService<IFileShareServiceManager>();

            // 网页分享 / LocalSend 互通（按设置启动，失败只记日志）
            try
            {
                provider.GetRequiredService<IWebShareHost>().Apply();
                provider.GetRequiredService<ILocalSendInteropHost>().Apply();
            }
            catch (Exception ex)
            {
                serilogLogger.Warning(ex, "启动网页分享 / LocalSend 互通失败");
            }

            // MewUI 平台与绘图后端按操作系统选择：
            //   Windows → Win32 + Direct2D/GDI（由 WIN_GDI 编译常量选择后端）；
            //   Linux → X11 + MewVG(X11)；macOS → AppKit(MacOS) + MewVG(Metal)。
            var appBuilder = ConfigurePlatform(Application.Create())
                .UseTheme(initialThemeVariant)
                .WithShutdownMode(ShutdownMode.OnLastWindowClose)
                .OnStartup(() =>
                {
                    // 系统级退出（关机 / 注销）也要放行关闭
                    Application.Current.ShutdownRequested += _ => appHost.IsExiting = true;

                    if (smokeMode)
                    {
                        serilogLogger.Information("Smoke 模式：窗口渲染 8 秒后自动退出");
                        var smokeTimer = new DispatcherTimer(TimeSpan.FromSeconds(8));
                        smokeTimer.Tick += () =>
                        {
                            smokeTimer.Stop();
                            serilogLogger.Information("Smoke 模式计时结束，退出（退出码 0）");
                            // 主窗口默认「关闭即隐藏到托盘」，自检退出前必须先放行关闭，否则 Shutdown 会卡在窗口关闭拦截上
                            appHost.IsExiting = true;
                            Application.Shutdown(0);
                            // 退出清理看门狗：正常清理远快于超时；平台后端清理阶段阻塞时强制以 0 退出。
                            ExitWatchdog.Arm(ExitWatchdog.DefaultDelayMs);
                        };
                        smokeTimer.Start();
                    }
                })
                .BuildMainWindow(() =>
                {
                    var window = new MainWindow(
                        mainViewModel,
                        appHost,
                        provider.GetRequiredService<IUiPreferencesService>(),
                        provider.GetRequiredService<ITrayService>(),
                        serviceManager,
                        provider.GetService<ILogger<MainWindow>>());

                    appHost.AttachMainWindow(window);
                    return window;
                });

            appBuilder.Run();
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Application terminated unexpectedly");
            throw;
        }
        finally
        {
            serilogLogger.Information("应用清理开始，释放依赖注入服务");
            (provider as IDisposable)?.Dispose();
            Log.CloseAndFlush();
        }
    }

    /// <summary>按目标操作系统注册 MewUI 平台与绘图后端。</summary>
    private static ApplicationBuilder ConfigurePlatform(ApplicationBuilder builder)
    {
        if (OperatingSystem.IsWindows())
        {
#if WIN_GDI
            Log.Debug("WIN_GDI defined: Use Win32 + GDI");
            return builder.UseWin32().UseGdi();
#else
            Log.Debug("WIN_GDI not defined: Use Win32 + Direct2D");
            return builder.UseWin32().UseDirect2D();
#endif
        }

        if (OperatingSystem.IsMacOS())
        {
            return builder.UseMacOS().UseMewVGMetal();
        }

        if (OperatingSystem.IsLinux())
        {
            return builder.UseX11().UseMewVGX11();
        }

        return builder.ThrowPlatformNotSupported("FileShare 暂不支持当前操作系统");
    }

    private static ServiceProvider BuildServiceProvider(string dataDirectory, Serilog.ILogger serilogLogger)
    {
        var services = new ServiceCollection();

        services.AddLogging(builder =>
        {
            builder.ClearProviders();
            builder.AddSerilog(serilogLogger, dispose: true);
        });

        // 应用宿主 / UI 线程调度器 / 弹窗 / 通知 / 托盘 / 剪贴板 / 外壳 / 关于内容
        var appHost = new AppHost();
        services.AddSingleton<IAppHost>(appHost);
        services.AddSingleton<UiThreadDispatcher>(sp => new UiThreadDispatcher(
            appHost.UiSynchronizationContext,
            sp.GetService<ILogger<UiThreadDispatcher>>()));
        services.AddSingleton<IPickerService>(sp => new MewPickerService(appHost));
        services.AddSingleton<IMessageBoxService>(sp => new MewMessageBoxService(appHost));
        services.AddSingleton<IToastService>(sp => new FileShare.Desktop.MewUI.Services.ToastService(appHost));
        services.AddSingleton<ITrayService>(sp => new TrayService(appHost, sp.GetService<ILogger<TrayService>>()));
        services.AddSingleton<IClipboardService>(sp => new MewClipboardService(sp.GetService<ILogger<MewClipboardService>>()));
        services.AddSingleton<IAboutContentService>(sp => new AboutContentService(
            sp.GetRequiredService<UiThreadDispatcher>(),
            sp.GetRequiredService<ILogger<AboutContentService>>()));
        services.AddSingleton<IAppDialogService>(sp => new AppDialogService(
            appHost,
            sp.GetRequiredService<IClipboardService>(),
            sp.GetRequiredService<IAboutContentService>(),
            sp.GetRequiredService<IShellService>()));

        // LocalSend 互通 + 网页分享
        services.AddSingleton<ILocalSendUiBridge>(sp => new LocalSendUiBridge(
            sp.GetRequiredService<IToastService>(),
            sp.GetRequiredService<IAppSettingsService>(),
            sp.GetRequiredService<IAppDialogService>(),
            sp.GetRequiredService<IMessenger>(),
            appHost,
            sp.GetRequiredService<UiThreadDispatcher>()));

        // 桌面两端共用：设置 / UI 偏好 / 数据库 / 平台目录 / 外壳 / LocalSend 宿主 / 网页分享 / 核心服务管理器
        services.AddDesktopCoreServices(dataDirectory);

        // 主 ViewModel（单例：外壳、设备列表、发送入口、传输列表）
        services.AddSingleton<MainViewModel>();

        return services.BuildServiceProvider();
    }
}
