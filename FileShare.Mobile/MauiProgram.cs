using FileShare.Core.Services;
using FileShare.Logging;
using FileShare.Mobile.Helpers;
using FileShare.Mobile.Localization;
using FileShare.Mobile.Services;
using FileShare.Presentation.Localization;
using FileShare.Mobile.ViewModels;
using Microsoft.Extensions.Logging;
using CommunityToolkit.Maui;
using Syncfusion.Maui.Toolkit.Hosting;
using System.IO;
using Microsoft.Maui.Storage;
using FileShare.Mobile.Views;
using Serilog;
using Shyd.Prism.Localization;
using FileShare.Presentation;
using FileShare.Presentation.Helpers;
using FileShare.Presentation.Services;

namespace FileShare.Mobile;

public static class MauiProgram
{
	public static MauiApp CreateMauiApp()
	{
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .UseMauiCommunityToolkit(
#if WINDOWS
	options =>
  {
    options.SetShouldEnableSnackbarOnWindows(true);
  }
#endif
            )
            .ConfigureSyncfusionToolkit()
            .ConfigureMauiHandlers(handlers =>
            {
#if WINDOWS
	    				Microsoft.Maui.Controls.Handlers.Items.CollectionViewHandler.Mapper.AppendToMapping("KeyboardAccessibleCollectionView", (handler, view) =>
	    				{
	    					handler.PlatformView.SingleSelectionFollowsFocus = false;
	    				});
#endif
            })
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
                fonts.AddFont("SegoeUI-Semibold.ttf", "SegoeSemibold");
                fonts.AddFont("FluentSystemIcons-Regular.ttf", FluentUI.FontFamily);
            });

        // 初始化 Serilog（Debug 输出 + 按天滚动文件），对齐 Desktop 项目
        var logDir = Path.Combine(FileSystem.AppDataDirectory, "logs");
        var serilogLogger = SerilogSetup.CreateLogger(logDir);
        Log.Logger = serilogLogger;
        builder.Logging.ClearProviders();
        builder.Logging.AddSerilog(serilogLogger, dispose: true);

        // 全局异常兜底：崩溃原因必须落盘，否则真机「闪退」后无从排查
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Log.Fatal(e.ExceptionObject as Exception, "AppDomain 未处理异常");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error(e.Exception, "未观察的任务异常");
            e.SetObserved();
        };
#if ANDROID
        Android.Runtime.AndroidEnvironment.UnhandledExceptionRaiser += (_, e) =>
            Log.Fatal(e.Exception, "Android 未处理异常");
#endif

        // Continue initializing your .NET MAUI App here
#if ANDROID
        // 注册服务
        builder.Services.AddSingleton<AndroidDirectoryService>();
        builder.Services.AddSingleton<IPlatformDirectoryService>(serviceProvider =>
            serviceProvider.GetRequiredService<AndroidDirectoryService>());
        builder.Services.AddSingleton<IAppManagementService, AndroidAppManagementService>();
        builder.Services.AddSingleton<IPermissionService, AndroidPermissionService>();
        builder.Services.AddSingleton<IFileTransferForegroundService, AndroidFileTransferForegroundService>();
#elif IOS
        // 注册服务
        builder.Services.AddSingleton<IPlatformDirectoryService, IosDirectoryService>();
        builder.Services.AddSingleton<IAppManagementService, DefaultAppManagementService>();
        builder.Services.AddSingleton<IPermissionService, IosPermissionService>();
        builder.Services.AddSingleton<IFileTransferForegroundService, IosFileTransferForegroundService>();
#else
		builder.Services.AddSingleton<IPlatformDirectoryService, DesktopDirectoryService>();
        builder.Services.AddSingleton<IAppManagementService, DefaultAppManagementService>();
        builder.Services.AddSingleton<IPermissionService, DefaultPermissionService>();
        builder.Services.AddSingleton<IFileTransferForegroundService, DefaultFileTransferForegroundService>();
#endif
        // 统一 UI 线程调度器：共享层只依赖 UiThreadDispatcher，不直接引用 MAUI MainThread
        builder.Services.AddSingleton<UiThreadDispatcher>(serviceProvider => new UiThreadDispatcher(
            new MainThreadSynchronizationContext(),
            serviceProvider.GetService<ILogger<UiThreadDispatcher>>()));

        // 设置 / 消息总线（三端共用）
        builder.Services.AddFileShareCommonServices(FileSystem.AppDataDirectory);

        builder.Services.AddSingleton<IDatabaseService>((serviceProvider) =>
        {
            // 获取应用数据目录
            var appDataDirectory = FileSystem.AppDataDirectory;
            var databasePath = Path.Combine(appDataDirectory, "fileshare.db");
#if ANDROID
            // Android 专属：接收文件写入应用专属暂存目录后，在写入历史前通过 MediaStore 发布到公共分类目录
            var databaseService = new DatabaseService(databasePath, serviceProvider.GetService<ILoggerFactory>());
            return new AndroidReceivedFileDatabaseService(
                databaseService,
                serviceProvider.GetRequiredService<AndroidDirectoryService>(),
                serviceProvider.GetService<ILoggerFactory>());
#else
            return new DatabaseService(databasePath);
#endif
        });

        builder.Services.AddSingleton<IFileShareServiceManager, FileShareServiceManager>((serviceProvider) =>
        {
            var platformDirectoryService = serviceProvider.GetRequiredService<IPlatformDirectoryService>();
            var databaseService = serviceProvider.GetRequiredService<IDatabaseService>();
            var isMobileOs = System.OperatingSystem.IsAndroid() || System.OperatingSystem.IsIOS();
            var isTablet = isMobileOs && FileShare.Mobile.Helpers.DeviceTypeHelper.IsTablet();
            var deviceType = isTablet ? Core.Models.DeviceType.Tablet :
                             isMobileOs ? Core.Models.DeviceType.Mobile :
                             Core.Models.DeviceType.Desktop;

            // 从 DI 容器获取日志工厂（DEBUG 下已注册 AddDebug），未注册时返回 null（使用 NullLogger）
            var loggerFactory = serviceProvider.GetService<ILoggerFactory>();

            // 设置：加密默认开启、端口、同名策略、限速、发现方式、设备名
            var settingsService = serviceProvider.GetRequiredService<IAppSettingsService>();
            var settings = settingsService.Current;

            // 移动端默认设备名：桌面端写入的 localhost / 空值在手机上不可读，改为系统设备名称
            if (string.IsNullOrWhiteSpace(settings.DeviceName)
                || string.Equals(settings.DeviceName, "localhost", StringComparison.OrdinalIgnoreCase))
            {
#if ANDROID
                // Android 的 DeviceInfo.Name 在部分设备（含 WSA）返回 localhost，改用型号
                var systemDeviceName = Android.OS.Build.Model;
#else
                var systemDeviceName = Microsoft.Maui.Devices.DeviceInfo.Name;
#endif
                if (string.IsNullOrWhiteSpace(systemDeviceName)
                    || string.Equals(systemDeviceName, "localhost", StringComparison.OrdinalIgnoreCase))
                {
                    systemDeviceName = "我的设备";
                }

                if (!string.IsNullOrWhiteSpace(systemDeviceName))
                {
                    settingsService.Update(current => current.DeviceName = systemDeviceName);
                    settings = settingsService.Current;
                }
            }

            // 本机实际设备类型写回设置：LocalSend 互通按 settings.DeviceType 宣告类型，
            // 若沿用默认 Desktop，手机/平板在官方 LocalSend 客户端上会被当成电脑。
            if (settings.DeviceType != deviceType)
            {
                settingsService.Update(current => current.DeviceType = deviceType);
                settings = settingsService.Current;
            }

            var deviceName = string.IsNullOrWhiteSpace(settings.DeviceName)
                ? Microsoft.Maui.Devices.DeviceInfo.Name
                : settings.DeviceName;

            var manager = new FileShareServiceManager(
                FileShareServiceManagerOptions.FromSettings(settings),
                platformDirectoryService,
                databaseService,
                loggerFactory);

            loggerFactory?.CreateLogger("MauiProgram").LogInformation(
                "FileShareServiceManager 已创建: 设备名={DeviceName}, 类型={DeviceType}, 端口={Port}, 加密={Tls}, 同名策略={ConflictPolicy}",
                deviceName,
                deviceType,
                settings.TransferPort,
                settings.TlsEnabled,
                settings.ConflictPolicy);

            return manager;
        });

        builder.Services.AddSingleton<INavigation>((serviceProvider) => Microsoft.Maui.Controls.Application.Current?.Windows?[0]?.Navigation!);
        builder.Services.AddSingleton<IAlertService,AlertService>();
        builder.Services.AddSingleton<MauiPickerService>();
        builder.Services.AddSingleton<IMobilePickerService>(serviceProvider => serviceProvider.GetRequiredService<MauiPickerService>());
        builder.Services.AddSingleton<IPickerService>(serviceProvider => serviceProvider.GetRequiredService<MauiPickerService>());
        builder.Services.AddSingleton<IClipboardService, MauiClipboardService>();

        // LocalSend 互通（接收端 + 主动发送），UI 交互通过 ILocalSendUiBridge 投递到 MAUI 主线程
        builder.Services.AddSingleton<LocalSendUiBridge>();
        builder.Services.AddSingleton<FileShare.LocalSend.ILocalSendUiBridge>(
            serviceProvider => serviceProvider.GetRequiredService<LocalSendUiBridge>());
        builder.Services.AddLocalSendInteropHost();

        // 网页分享宿主：与桌面端共用同一实现（接收文件写入数据库并交给系统发布）
        builder.Services.AddSingleton<IWebShareHost>(serviceProvider => new WebShareHost(
            serviceProvider.GetRequiredService<IAppSettingsService>(),
            serviceProvider.GetRequiredService<IPlatformDirectoryService>(),
            serviceProvider.GetRequiredService<ILoggerFactory>(),
            toastService: null,
            databaseService: serviceProvider.GetRequiredService<IDatabaseService>(),
            uiBridge: serviceProvider.GetRequiredService<LocalSendUiBridge>()));

        // 关于页动态内容（线上获取 + 本地缓存）
        builder.Services.AddSingleton<IAboutContentService, AboutContentService>();

        builder.Services.AddSingleton<ExternalShareCoordinator>();
        builder.Services.AddSingleton<MainPageViewModel>();
        builder.Services.AddSingleton<HistoryViewModel>();
        builder.Services.AddSingleton<SettingsViewModel>();
        builder.Services.AddSingleton<MainPage>();
        builder.Services.AddSingleton<HistoryPage>();
        builder.Services.AddSingleton<SettingsPage>();
        builder.Services.AddSingletonWithShellRoute<AppListPage, AppListViewModel>("AppListPage");
        builder.Services.AddTransientWithShellRoute<AboutPage, AboutViewModel>("AboutPage");

        // 注册 ViewLocator（对齐 Desktop 项目的 ViewLocator 模式）
        builder.Services.AddSingleton<ViewLocator>();

        var app = builder.Build();

        // 必须在任何 UI / ViewModel 创建之前完成 i18n 初始化，保证首帧就是用户选择的语言。
        // Loc.Initialize 要早于任何访问 Loc 的代码（语言包目录也在这里确定）。
        InitializeLocalization();

        // 准备关于页动态内容：生成本地 about.json 并后台拉取线上最新配置
        var aboutService = app.Services.GetRequiredService<IAboutContentService>();
        aboutService.Initialize(FileSystem.AppDataDirectory);
        _ = aboutService.RefreshAsync(force: true);

        return app;
	}

    /// <summary>
    /// 初始化多语言：加载内置语言包 → 读取设置中的语言代码 → 切换语言。
    /// 任何异常都回退到简体中文，绝不因 i18n 失败导致启动崩溃。
    /// </summary>
    private static void InitializeLocalization()
    {
        try
        {
            var dataDirectory = FileShare.Core.Services.AppPaths.GetDataDirectory();
            Loc.Initialize(dataDirectory, AppLanguagePacks.BuiltIn,
                new SourceLanguage("zh-CN", "简体中文"));

            // 界面语言属于 UI 层偏好（不放进 Core 的 AppSettings）
            Loc.SetLanguage(UiLanguagePreference.Get());
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "初始化多语言失败，回退简体中文");
            try
            {
                Loc.SetLanguage("zh-CN");
            }
            catch (Exception fallbackError)
            {
                Log.Warning(fallbackError, "回退简体中文失败");
            }
        }
    }
}
