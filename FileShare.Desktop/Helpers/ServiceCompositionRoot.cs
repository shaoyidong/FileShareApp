using FileShare.Presentation.Dialogs;
using ITrayService = FileShare.Desktop.Services.ITrayService;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Messaging;
using FileShare.Core.Services;
using FileShare.Desktop.Services;
using FileShare.Desktop.ViewModels;
using FileShare.Desktop.Views;
using FileShare.LocalSend;
using FileShare.Logging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using Shyd.Prism.Dialogs;
using Shyd.Prism.Regions;
using System;
using System.IO;
using System.Threading;
using FileShare.Presentation.Helpers;
using FileShare.Presentation.Services;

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
            var logDir = AppPaths.GetLogDirectory();

            // 2. 初始化 Serilog（统一配置；Avalonia 端额外接管框架内部日志）
            var serilogLogger = SerilogSetup.CreateLogger(logDir, "Avalonia");
            AvaloniaLoggingBridge.RouteAvaloniaToSerilog(serilogLogger);
            Log.Logger = serilogLogger;

            // 3. 配置 DI 容器
            var services = new ServiceCollection();

            // 日志
            services.AddLogging(builder =>
            {
                builder.ClearProviders();
                builder.AddSerilog(serilogLogger, dispose: true);
            });

            // 桌面两端共用的核心服务（设置 / UI 偏好 / 数据库 / 平台目录 / 外壳 / LocalSend / 网页分享 / 核心服务管理器）
            services.AddDesktopCoreServices(fileShareDir);

            // Avalonia 端专属：主题与关于内容服务
            services.AddSingleton<IThemeService, ThemeService>();
            services.AddSingleton<IAboutContentService, AboutContentService>();

            // LocalSend 适配层通过 UI 桥反向注入通知 / 文案，适配层本身不依赖 Avalonia
            services.AddSingleton<ILocalSendUiBridge>(sp => new LocalSendUiBridge(
                sp.GetRequiredService<IToastService>(),
                sp.GetRequiredService<IAppSettingsService>(),
                sp.GetRequiredService<IDialogService>(),
                sp.GetRequiredService<IMessenger>(),
                sp.GetRequiredService<IClassicDesktopStyleApplicationLifetime>(),
                sp.GetRequiredService<UiThreadDispatcher>()));

            // 通知卡片：用应用侧皮肤主题化的 AppToastWindow（DynamicResource 绑定 Fs* 资源，随皮肤换肤）；
            // 内容注入与点击行为由框架的 ToastWindowBase 负责，工厂只需提供窗口
            services.AddSingleton<Shyd.Prism.Notifications.IToastService>(_ => new Shyd.Prism.Notifications.ToastService(
                () => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow,
                () => new Views.AppToastWindow()));
            services.AddSingleton<FileShare.Presentation.Services.IToastService>(sp =>
                new DesktopToastServiceAdapter(sp.GetRequiredService<Shyd.Prism.Notifications.IToastService>()));

            // Avalonia 生命周期与 UI 线程调度器（App 初始化时才就绪，工厂在解析时才取）
            services.AddSingleton<IClassicDesktopStyleApplicationLifetime>(sp =>
                (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)
                ?? throw new InvalidOperationException("ApplicationLifetime 未初始化"));

            services.AddSingleton<UiThreadDispatcher>(sp => new UiThreadDispatcher(
                SynchronizationContext.Current ?? new AvaloniaSynchronizationContext(),
                sp.GetService<ILogger<UiThreadDispatcher>>()));

            // 平台选择器（Avalonia StorageProvider）
            services.AddSingleton<IPickerService>(sp => new AvaloniaPickerService(
                sp.GetRequiredService<IClassicDesktopStyleApplicationLifetime>()));

            // 消息框（MsBox）
            services.AddSingleton<IMessageBoxService>(sp => new AvaloniaMessageBoxService(
                sp.GetRequiredService<IClassicDesktopStyleApplicationLifetime>()));

            // Avalonia Application（需要 UI 宿主的服务懒解析；组合根之外不再用 Application.Current）
            services.AddSingleton<Application>(_ =>
                Application.Current ?? throw new InvalidOperationException("Application 未初始化"));

            // 剪贴板（平台实现，ViewModel 只依赖接口）
            services.AddSingleton<IClipboardService, DesktopClipboardService>();

            // 托盘（MainViewModel / MainWindow / SettingsViewModel 都注入使用）
            services.AddSingleton<ITrayService>(sp => new TrayService(
                sp.GetRequiredService<Application>(),
                sp.GetRequiredService<ILogger<TrayService>>()));

            // 主 ViewModel：完全由容器构造（原 App 手工 new + 静态 App.MainViewModel 已移除）
            services.AddSingleton<MainViewModel>();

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

            // 导航与弹窗统一使用名称常量（NavigationPages / DialogContracts）注册与打开：
            // 调用方无需引用弹窗 ViewModel 所在项目，也避免依赖具体类型。
            // SendText / ReceiveRequest / MessageReceived 是 UserControl 内容弹窗
            // （放入 DialogWindow 宿主；MessageReceived 的不抢焦点由 VM 配置宿主）；
            // About 保留 Window 形态以维持无边框浮动卡片的自定义 chrome
            services.AddDialog<SendTextView, SendTextViewModel>(DialogContracts.SendText.Name);
            services.AddDialog<ReceiveRequestView, ReceiveRequestViewModel>(DialogContracts.ReceiveRequest.Name);
            services.AddDialog<MessageReceivedView, MessageReceivedViewModel>(DialogContracts.MessageReceived.Name);
            services.AddDialog<AboutWindow, AboutViewModel>(DialogContracts.About.Name, activateExisting: true);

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
