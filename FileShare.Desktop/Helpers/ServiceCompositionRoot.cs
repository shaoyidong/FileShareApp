using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using CommunityToolkit.Mvvm.Messaging;
using FileShare.Core.Network.Discovery;
using FileShare.Core.Services;
using FileShare.Desktop.Services;
using FileShare.Desktop.ViewModels;
using FileShare.Desktop.Views;
using FileShare.LocalSend;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Serilog;
using Shyd.Prism.Dialogs;
using Shyd.Prism.Notifications;
using Shyd.Prism.Regions;
using System;
using System.IO;
using System.Threading;

namespace FileShare.Desktop.Helpers
{
    /// <summary>
    /// 桌面端组合根：初始化日志并注册全部服务、视图与弹窗。
    /// 与 <see cref="Program"/> 分离，保持入口只负责进程级启动顺序。
    /// </summary>
    internal static class ServiceCompositionRoot
    {
        /// <summary>构建桌面端服务容器（同时初始化 Serilog 全局日志）。</summary>
        public static IServiceProvider Build()
        {
            // 1. 准备路径
            var fileShareDir = AppPaths.GetDataDirectory();
            Directory.CreateDirectory(fileShareDir);
            var databasePath = AppPaths.GetDatabaseFilePath();
            var logDir = AppPaths.GetLogDirectory();

            // 2. 初始化 Serilog
            var serilogLogger = SerilogSetup.CreateLogger(logDir);
            SerilogSetup.RouteAvaloniaToSerilog(serilogLogger);
            Log.Logger = serilogLogger;

            // 3. 配置 DI 容器
            var services = new ServiceCollection();

            // 日志
            services.AddLogging(builder =>
            {
                builder.ClearProviders();
                builder.AddSerilog(serilogLogger, dispose: true);
            });

            services.Configure<DiscoveryOptions>(_ => { });

            // 用户设置（设备名 / 端口 / TLS / 保存目录 / 收藏 / 皮肤）
            var settingsPath = Path.Combine(fileShareDir, "settings.json");
            services.AddSingleton<IAppSettingsService>(sp =>
                new JsonAppSettingsService(settingsPath, sp.GetRequiredService<ILoggerFactory>()));
            // 桌面端 UI 偏好（皮肤）单独持久化，不放进 Core 的 AppSettings
            services.AddSingleton<IUiPreferencesService>(sp => new JsonUiPreferencesService(
                AppPaths.GetDataDirectory(),
                sp.GetRequiredService<ILoggerFactory>()));
            services.AddSingleton<IThemeService, ThemeService>();
            services.AddSingleton<IAboutContentService, AboutContentService>();

            // LocalSend 适配层通过 UI 桥反向注入通知 / 文案，适配层本身不依赖 Avalonia
            services.AddSingleton<ILocalSendUiBridge>(sp => new LocalSendUiBridge(
                sp.GetRequiredService<IToastService>(),
                sp.GetRequiredService<IAppSettingsService>(),
                sp.GetRequiredService<IDialogService>(),
                sp.GetRequiredService<IMessenger>(),
                sp.GetRequiredService<IClassicDesktopStyleApplicationLifetime>(),
                sp.GetRequiredService<SynchronizationContext>()));
            services.AddSingleton<IAppUiBridge>(sp => sp.GetRequiredService<ILocalSendUiBridge>());

            // 通知卡片（懒解析 lifetime：解析发生在 App 初始化之后）
            services.AddSingleton<ILocalSendInteropHost>(sp => new LocalSendInteropHost(
                sp.GetRequiredService<IAppSettingsService>(),
                sp.GetRequiredService<IPlatformDirectoryService>(),
                sp.GetRequiredService<IDatabaseService>(),
                sp.GetRequiredService<ILoggerFactory>(),
                sp.GetRequiredService<ILocalSendUiBridge>()));

            services.AddSingleton<IWebShareHost>(sp => new WebShareHost(
                sp.GetRequiredService<IAppSettingsService>(),
                sp.GetRequiredService<IPlatformDirectoryService>(),
                sp.GetRequiredService<ILoggerFactory>(),
                sp.GetRequiredService<IToastService>(),
                sp.GetRequiredService<IDatabaseService>(),
                sp.GetRequiredService<IAppUiBridge>()));

            // 通知卡片：用应用侧皮肤主题化的 AppToastWindow（DynamicResource 绑定 Fs* 资源，随皮肤换肤）；
            // 内容注入与点击行为由框架的 ToastWindowBase 负责，工厂只需提供窗口
            services.AddSingleton<IToastService>(_ => new ToastService(
                () => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow,
                () => new Views.AppToastWindow()));

            // 数据库
            services.AddSingleton<IDatabaseService>(sp =>
                new DatabaseService(databasePath, sp.GetRequiredService<ILoggerFactory>()));

            // 平台服务
            services.AddSingleton<IPlatformDirectoryService, DesktopDirectoryService>();

            // Avalonia 生命周期与 UI 线程上下文（App 初始化时才就绪，工厂在解析时才取）
            services.AddSingleton<IClassicDesktopStyleApplicationLifetime>(sp =>
                (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)
                ?? throw new InvalidOperationException("ApplicationLifetime 未初始化"));

            services.AddSingleton<SynchronizationContext>(sp =>
                SynchronizationContext.Current ?? new SynchronizationContext());

            // 平台对话框（选择器 / MsBox）
            services.AddSingleton<IPlatformDialogService>(sp => new PlatformDialogService(
                sp.GetRequiredService<IClassicDesktopStyleApplicationLifetime>()));

            // Avalonia Application（需要 UI 宿主的服务懒解析；组合根之外不再用 Application.Current）
            services.AddSingleton<Application>(_ =>
                Application.Current ?? throw new InvalidOperationException("Application 未初始化"));

            // 剪贴板 / 系统外壳（平台实现，ViewModel 只依赖接口）
            services.AddSingleton<IClipboardService, DesktopClipboardService>();
            services.AddSingleton<IShellService, DesktopShellService>();

            // 托盘（MainViewModel / MainWindow / SettingsViewModel 都注入使用）
            services.AddSingleton<ITrayService>(sp => new TrayService(
                sp.GetRequiredService<Application>(),
                sp.GetRequiredService<ILogger<TrayService>>()));

            // 外部协议传输事件总线（解耦协议桥与主 ViewModel，避免循环依赖）
            // 用 CommunityToolkit 的 WeakReferenceMessenger：订阅者对消息总线是弱引用，
            // 视图模型忘记退订也不会被长期持有；框架层已移除自研 EventAggregator。
            services.AddSingleton<IMessenger>(WeakReferenceMessenger.Default);

            // 主 ViewModel：完全由容器构造（原 App 手工 new + 静态 App.MainViewModel 已移除）
            services.AddSingleton<MainViewModel>();

            // 核心服务管理器
            services.AddSingleton<IFileShareServiceManager>(sp =>
            {
                var dirSvc = sp.GetRequiredService<IPlatformDirectoryService>();
                var dbSvc = sp.GetRequiredService<IDatabaseService>();
                var fac = sp.GetRequiredService<ILoggerFactory>();
                var settings = sp.GetRequiredService<IAppSettingsService>().Current;

                // 发现方式、组播地址/端口等都来自用户设置（修改后需重启生效）
                return new FileShareServiceManager(
                    FileShareServiceManagerOptions.FromSettings(settings),
                    dirSvc,
                    dbSvc,
                    fac);
            });

            // 注册视图（供区域导航 / ViewLocator 类机制从 DI 解析）
            services.AddTransient<MainWindow>();

            // 区域导航（仿 Prism RegionManager）：显式泛型注册页面，无反射扫描，NativeAOT 安全
            // 主界面 VM 必须传工厂走单例：否则扩展方法会把 MainViewModel 重注册为 Transient，
            // App 启动（MainWindow.DataContext）与区域导航各解析出一个实例，服务被启动两遍、
            // 事件重复订阅，从历史/设置返回主界面还会再造新实例重启服务（日志双打的根因）
            services.AddPageForNavigation<MainView, MainViewModel>(
                NavigationPages.Main, sp => sp.GetRequiredService<MainViewModel>());
            services.AddPageForNavigation<HistoryView, HistoryViewModel>(NavigationPages.History);
            services.AddPageForNavigation<SettingsView, SettingsViewModel>(NavigationPages.Settings);

            // 弹窗（仿 Prism DialogService）：显式泛型注册，无反射扫描，NativeAOT 安全
            // SendText / ReceiveRequest / MessageReceived 是 UserControl 内容弹窗
            // （放入 DialogWindow 宿主，仿 ShowDialog；MessageReceived 的不抢焦点由 VM 配置宿主）；
            // About 保留 Window 形态以维持无边框浮动卡片的自定义 chrome（行为同 ShowDialogWindow）
            services.AddDialog<SendTextView, SendTextViewModel>(SendTextViewModel.DialogKeys.DialogName);
            services.AddDialog<ReceiveRequestView, ReceiveRequestViewModel>();
            services.AddDialog<MessageReceivedView, MessageReceivedViewModel>();
            services.AddDialog<AboutWindow, AboutViewModel>(activateExisting: true);

            // 弹窗服务：懒取主窗口作默认 owner（解析发生在 App 初始化之后，仿 ToastService）
            services.AddSingleton<IDialogService>(sp => new DialogService(
                sp.GetRequiredService<DialogRegistry>(),
                sp,
                () => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow));

            // 构建并返回容器
            return services.BuildServiceProvider();
        }
    }
}
