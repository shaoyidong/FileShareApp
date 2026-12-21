using System.Text;
using System.Text.Json;
using FileShare.Cli.Commands;
using FileShare.Core.Services;
using Microsoft.Extensions.Logging;

namespace FileShare.Cli;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            Console.OutputEncoding = new UTF8Encoding(false);
        }
        catch (Exception)
        {
            // 无控制台或宿主不支持时忽略
        }

        ParsedCommandLine parsed;
        try
        {
            parsed = CommandCatalog.Parse(args);
        }
        catch (CliUsageException ex)
        {
            return ReportParseError(args, ex.Message);
        }

        if (parsed.Version)
        {
            Console.WriteLine($"fileshare {CommandCatalog.Version}");
            return 0;
        }

        if (string.IsNullOrEmpty(parsed.Command))
        {
            Console.WriteLine(CommandCatalog.RenderRootHelp());
            return 0;
        }

        if (string.Equals(parsed.Command, "help", StringComparison.OrdinalIgnoreCase))
        {
            if (parsed.Positionals.Count == 0)
            {
                Console.WriteLine(CommandCatalog.RenderRootHelp());
                return 0;
            }

            if (CommandCatalog.Commands.TryGetValue(parsed.Positionals[0], out var helpTarget))
            {
                Console.WriteLine(CommandCatalog.RenderCommandHelp(helpTarget));
                return 0;
            }

            Console.Error.WriteLine($"未知命令: {parsed.Positionals[0]}");
            return 2;
        }

        if (!CommandCatalog.Commands.TryGetValue(parsed.Command, out var definition))
        {
            if (parsed.Help)
            {
                Console.Error.WriteLine($"未知命令: {parsed.Command}");
                return 2;
            }

            return ReportParseError(args, $"未知命令: {parsed.Command}", "使用 'fileshare --help' 查看可用命令");
        }

        if (parsed.Help)
        {
            Console.WriteLine(CommandCatalog.RenderCommandHelp(definition));
            return 0;
        }

        try
        {
            CommandCatalog.ValidateOptions(parsed, definition);
        }
        catch (CliUsageException ex)
        {
            return ReportParseError(args, ex.Message, $"使用 'fileshare {definition.Name} --help' 查看用法");
        }

        var isSmoke = string.Equals(parsed.Command, "smoke", StringComparison.Ordinal);
        var explicitDataDir = parsed.GetValue("--data-dir");
        var ephemeralDataDir = false;
        string dataDir;

        if (isSmoke && string.IsNullOrWhiteSpace(explicitDataDir))
        {
            dataDir = Path.Combine(Path.GetTempPath(), "fileshare-smoke-" + Guid.NewGuid().ToString("N")[..12]);
            ephemeralDataDir = true;
        }
        else if (!string.IsNullOrWhiteSpace(explicitDataDir))
        {
            dataDir = Path.GetFullPath(explicitDataDir.Trim());
        }
        else
        {
            var env = Environment.GetEnvironmentVariable(AppPaths.DataDirectoryVariable);
            dataDir = !string.IsNullOrWhiteSpace(env)
                ? Path.GetFullPath(env.Trim())
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FileShare.Cli");
        }

        // 必须在任何 Core 服务（尤其是 CryptoManager 单例）初始化前设置，
        // 保证证书、数据库、配置、LocalSend 身份全部落在同一个数据目录。
        Environment.SetEnvironmentVariable(AppPaths.DataDirectoryVariable, dataDir);

        try
        {
            Directory.CreateDirectory(dataDir);
        }
        catch (Exception ex)
        {
            return ReportParseError(args, $"无法创建数据目录 {dataDir}: {ex.Message}");
        }

        LogLevel minLevel;
        var logLevelText = parsed.GetValue("--log-level");
        if (logLevelText is not null)
        {
            if (!TryParseLogLevel(logLevelText, out minLevel))
            {
                var message = $"选项 --log-level 只能是 debug | info | warn | error | off，实际为: {logLevelText}";
                return ReportParseError(args, message);
            }
        }
        else
        {
            minLevel = parsed.HasFlag("--verbose") ? LogLevel.Information : LogLevel.Warning;
        }

        using var cts = new CancellationTokenSource();
        void cancelHandler(object? _, ConsoleCancelEventArgs e)
        {
            e.Cancel = true;
            cts.Cancel();
        }
        Console.CancelKeyPress += cancelHandler;

        var loggerFactory = new CliLoggerFactory(minLevel);
        var ctx = new CliContext(parsed, definition, dataDir, loggerFactory, cts.Token);
        var exitCode = 1;
        try
        {
            exitCode = await DispatchAsync(ctx).ConfigureAwait(false);
        }
        catch (CliUsageException ex)
        {
            exitCode = ReportParseError(args, ex.Message, $"使用 'fileshare {definition.Name} --help' 查看用法");
        }
        catch (OperationCanceledException)
        {
            exitCode = 1;
            if (!ctx.Json)
            {
                ctx.WriteError("已取消");
            }
            else
            {
                ctx.WriteJson(
                    new CliErrorResult { Ok = false, Error = "已取消", Code = "cancelled" },
                    CliJsonContext.Default.CliErrorResult);
            }
        }
        catch (Exception ex)
        {
            exitCode = 1;
            ctx.WriteError($"执行失败: {ex.Message}");
            if (ctx.LoggerFactory.MinLevel <= LogLevel.Debug)
            {
                ctx.WriteError(ex.ToString());
            }

            if (ctx.Json)
            {
                ctx.WriteJson(
                    new CliErrorResult { Ok = false, Error = ex.Message, Code = "internal" },
                    CliJsonContext.Default.CliErrorResult);
            }
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
        }

        if (ephemeralDataDir && !parsed.HasFlag("--keep"))
        {
            TryDeleteDirectory(dataDir);
        }

        return exitCode;
    }

    private static Task<int> DispatchAsync(CliContext ctx)
    {
        return ctx.Definition.Name switch
        {
            "doctor" => DoctorCommand.RunAsync(ctx),
            "discover" => DiscoverCommand.RunAsync(ctx),
            "probe" => ProbeCommand.RunAsync(ctx),
            "send" => SendCommand.RunAsync(ctx),
            "receive" => ReceiveCommand.RunAsync(ctx),
            "history" => HistoryCommand.RunAsync(ctx),
            "settings" => SettingsCommand.RunAsync(ctx),
            "trust" => TrustCommand.RunAsync(ctx),
            "smoke" => SmokeCommand.RunAsync(ctx),
            _ => throw new CliUsageException($"未知命令: {ctx.Definition.Name}")
        };
    }

    private static bool TryParseLogLevel(string text, out LogLevel level)
    {
        switch (text.Trim().ToLowerInvariant())
        {
            case "debug":
                level = LogLevel.Debug;
                return true;
            case "info":
                level = LogLevel.Information;
                return true;
            case "warn":
            case "warning":
                level = LogLevel.Warning;
                return true;
            case "error":
                level = LogLevel.Error;
                return true;
            case "off":
            case "none":
                level = LogLevel.None;
                return true;
            default:
                level = LogLevel.Warning;
                return false;
        }
    }

    private static int ReportParseError(string[] args, string message, string? hint = null)
    {
        CliStderr.Write(message);
        if (!string.IsNullOrEmpty(hint))
        {
            CliStderr.Write(hint);
        }

        if (args.Contains("--json", StringComparer.Ordinal))
        {
            var json = JsonSerializer.Serialize(
                new CliErrorResult { Ok = false, Error = message, Code = "usage" },
                CliJsonContext.Default.CliErrorResult);
            Console.Out.WriteLine(json);
            Console.Out.Flush();
        }

        return 2;
    }

    private static void TryDeleteDirectory(string path)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive: true);
                }

                return;
            }
            catch (Exception)
            {
                Thread.Sleep(100);
            }
        }
    }
}
