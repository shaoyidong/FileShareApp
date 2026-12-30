using System;
using System.IO;
using CommunityToolkit.Mvvm.Messaging;
using FileShare.Core.Services;
using FileShare.LocalSend;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FileShare.Presentation.Services;

/// <summary>
/// 三端（Avalonia / MewUI / MAUI）共用的基础组合注册：设置、消息总线与 LocalSend 互通宿主。
/// 平台专属的目录、数据库包装、UI 服务与文件传输管理器仍由各端组合根注册。
/// </summary>
public static class CompositionExtensions
{
    /// <summary>注册三端共用的设置服务与消息总线。</summary>
    /// <param name="services">服务集合。</param>
    /// <param name="dataDirectory">应用数据目录（settings.json 所在目录）。</param>
    public static IServiceCollection AddFileShareCommonServices(this IServiceCollection services, string dataDirectory)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);

        var settingsPath = Path.Combine(dataDirectory, "settings.json");
        services.AddSingleton<IMessenger>(WeakReferenceMessenger.Default);
        services.AddSingleton<IAppSettingsService>(sp => new JsonAppSettingsService(
            settingsPath,
            sp.GetService<ILoggerFactory>()));
        return services;
    }

    /// <summary>
    /// 注册 LocalSend 互通宿主。调用方需先注册 <see cref="ILocalSendUiBridge"/>、
    /// <see cref="IPlatformDirectoryService"/> 与 <see cref="IDatabaseService"/>。
    /// </summary>
    public static IServiceCollection AddLocalSendInteropHost(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<IAppUiBridge>(sp => sp.GetRequiredService<ILocalSendUiBridge>());
        services.AddSingleton<ILocalSendInteropHost>(sp => new LocalSendInteropHost(
            sp.GetRequiredService<IAppSettingsService>(),
            sp.GetRequiredService<IPlatformDirectoryService>(),
            sp.GetRequiredService<IDatabaseService>(),
            sp.GetRequiredService<ILoggerFactory>(),
            sp.GetRequiredService<ILocalSendUiBridge>()));
        return services;
    }
}