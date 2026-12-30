using System.Diagnostics;
using System.Reflection;
using Serilog;
using Serilog.Events;

namespace FileShare.Logging;

/// <summary>
/// 三端统一的 Serilog 初始化：按天滚动文件 + 可选的调试输出。
/// <para>
/// 日志级别由编译配置决定：Debug 构建为 Debug，Release 构建为 Information；
/// 框架日志在 Debug 构建记录 Information 及以上，在 Release 构建只记录 Warning 及以上。
/// 调试输出 Sink 仅在运行时检测到调试器附加（<see cref="Debugger.IsAttached"/>）时启用。
/// </para>
/// </summary>
public static class SerilogSetup
{
    private const string FileOutputTemplate =
        "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}";

    private const string DebugOutputTemplate =
        "[{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}";

    /// <summary>
    /// 创建并配置 Serilog 日志器。应用名与日志文件名由入口程序集名自动推导，不在调用处写死。
    /// </summary>
    /// <param name="logDirectory">日志文件所在目录，不存在时自动创建。</param>
    /// <param name="extraFrameworkCategories">
    /// 除 <c>Microsoft</c> 外还需要按框架规则覆盖日志级别的类别（例如 Avalonia 端传 <c>"Avalonia"</c>）。
    /// </param>
    public static ILogger CreateLogger(
        string logDirectory,
        params string[] extraFrameworkCategories)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(logDirectory);

        var appName = ResolveAppName();
        var fileName = GetLogFileName(appName);

        Directory.CreateDirectory(logDirectory);

#if DEBUG
        const LogEventLevel minimumLevel = LogEventLevel.Debug;
        const LogEventLevel frameworkLevel = LogEventLevel.Information;
#else
        const LogEventLevel minimumLevel = LogEventLevel.Information;
        const LogEventLevel frameworkLevel = LogEventLevel.Warning;
#endif

        var config = new LoggerConfiguration()
            .MinimumLevel.Is(minimumLevel)
            .Enrich.FromLogContext()
            .Enrich.WithProperty("App", appName)
            .MinimumLevel.Override("Microsoft", frameworkLevel);

        foreach (var category in extraFrameworkCategories)
        {
            if (!string.IsNullOrWhiteSpace(category))
            {
                config = config.MinimumLevel.Override(category, frameworkLevel);
            }
        }

        config = config.WriteTo.File(
            path: Path.Combine(logDirectory, fileName),
            rollingInterval: RollingInterval.Day,
            retainedFileCountLimit: 7,
            fileSizeLimitBytes: 10 * 1024 * 1024,
            rollOnFileSizeLimit: true,
            outputTemplate: FileOutputTemplate);

        // Debug Sink 走平台调试输出（Windows 为 OutputDebugString）。
        // 只有调试器附加时才有查看者，平时不挂该 Sink，避免每条日志的额外开销。
        if (Debugger.IsAttached)
        {
            config = config.WriteTo.Debug(outputTemplate: DebugOutputTemplate);
        }

        return config.CreateLogger();
    }

    private static string ResolveAppName() =>
        Assembly.GetEntryAssembly()?.GetName().Name ?? "FileShare";

    /// <summary>
    /// 生成日志文件的滚动命名模板（Serilog File Sink 会在扩展名前拼接日期）。
    /// 应用名小写化并把路径不安全字符替换为 <c>-</c>，例如
    /// <c>FileShare.Desktop</c> → <c>fileshare-desktop-.log</c>。
    /// </summary>
    private static string GetLogFileName(string appName)
    {
        var name = appName.Trim();
        var normalized = new char[name.Length];
        for (var i = 0; i < name.Length; i++)
        {
            var c = char.ToLowerInvariant(name[i]);
            normalized[i] = char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-';
        }

        return $"{new string(normalized)}-.log";
    }
}