using System;
using System.IO;
using CommunityToolkit.Mvvm.Messaging;
using FileShare.Core.Services;
using FileShare.LocalSend;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FileShare.Presentation.Services;

/// <summary>
/// 桌面两端（Avalonia / MewUI）共用的 DI 注册：设置、UI 偏好、数据库、平台目录、
/// 外壳、LocalSend 互通宿主、网页分享与核心服务管理器。
/// 平台专属的 UI 服务（托盘、弹窗、剪贴板、Toast、关于内容等）仍由各端组合根注册。
/// </summary>
public static class DesktopCompositionExtensions
{
    /// <summary>注册桌面两端公共的核心服务。</summary>
    /// <param name="services">服务集合。</param>
    /// <param name="dataDirectory">应用数据目录（settings.json / UI 偏好 / fileshare.db 所在目录）。</param>
    public static IServiceCollection AddDesktopCoreServices(this IServiceCollection services, string dataDirectory)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);

        var databasePath = Path.Combine(dataDirectory, "fileshare.db");

        // 设置 / 消息总线（三端共用）
        services.AddFileShareCommonServices(dataDirectory);

        // UI 偏好 / 数据库 / 平台目录 / 外壳
        services.AddSingleton<IUiPreferencesService>(sp => new JsonUiPreferencesService(
            dataDirectory,
            sp.GetRequiredService<ILoggerFactory>()));
        services.AddSingleton<IDatabaseService>(sp => new DatabaseService(
            databasePath,
            sp.GetRequiredService<ILoggerFactory>()));
        services.AddSingleton<IPlatformDirectoryService, DesktopDirectoryService>();
        services.AddSingleton<IShellService, DesktopShellService>();

        // LocalSend 互通（各端先注册 ILocalSendUiBridge） + 桌面端网页分享
        services.AddLocalSendInteropHost();
        services.AddSingleton<IWebShareHost>(sp => new WebShareHost(
            sp.GetRequiredService<IAppSettingsService>(),
            sp.GetRequiredService<IPlatformDirectoryService>(),
            sp.GetRequiredService<ILoggerFactory>(),
            sp.GetRequiredService<IToastService>(),
            sp.GetRequiredService<IDatabaseService>(),
            sp.GetRequiredService<IAppUiBridge>()));

        // 核心服务管理器（发现方式、端口等来自用户设置，修改后需重启生效）
        services.AddSingleton<IFileShareServiceManager>(sp => new FileShareServiceManager(
            FileShareServiceManagerOptions.FromSettings(sp.GetRequiredService<IAppSettingsService>().Current),
            sp.GetRequiredService<IPlatformDirectoryService>(),
            sp.GetRequiredService<IDatabaseService>(),
            sp.GetRequiredService<ILoggerFactory>()));

        return services;
    }
}