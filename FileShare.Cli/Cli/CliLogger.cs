using Microsoft.Extensions.Logging;

namespace FileShare.Cli;

/// <summary>
/// 极简日志工厂：把 Core / LocalSend 的 ILogger 输出写到 stderr，保持 stdout 纯净（只输出结果/事件）。
/// 零第三方依赖，便于 NativeAOT 裁剪。
/// </summary>
internal sealed class CliLoggerFactory : ILoggerFactory
{
    private readonly LogLevel _minLevel;

    public CliLoggerFactory(LogLevel minLevel)
    {
        _minLevel = minLevel;
    }

    public LogLevel MinLevel => _minLevel;

    public ILogger CreateLogger(string categoryName)
    {
        return new CliLogger(categoryName, _minLevel);
    }

    public void AddProvider(ILoggerProvider provider)
    {
        // 不接入第三方日志提供器
    }

    public void Dispose()
    {
    }

    private sealed class CliLogger : ILogger
    {
        private readonly string _category;
        private readonly LogLevel _minLevel;

        public CliLogger(string category, LogLevel minLevel)
        {
            _category = ShortCategory(category);
            _minLevel = minLevel;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel)
        {
            return logLevel != LogLevel.None && logLevel >= _minLevel;
        }

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var message = formatter(state, exception);
            var line = $"[{DateTime.Now:HH:mm:ss.fff} {LevelTag(logLevel)}] {_category}: {message}";
            CliStderr.Write(line);
            if (exception is not null)
            {
                CliStderr.Write(exception.ToString());
            }
        }

        private static string LevelTag(LogLevel level) => level switch
        {
            LogLevel.Trace => "TRC",
            LogLevel.Debug => "DBG",
            LogLevel.Information => "INF",
            LogLevel.Warning => "WRN",
            LogLevel.Error => "ERR",
            LogLevel.Critical => "CRT",
            _ => "???"
        };

        private static string ShortCategory(string category)
        {
            var index = category.LastIndexOf('.');
            return index >= 0 && index + 1 < category.Length ? category[(index + 1)..] : category;
        }
    }
}

/// <summary>线程安全的 stderr 写入器（多线程日志不会互相插行）。</summary>
internal static class CliStderr
{
    private static readonly object Gate = new();

    public static void Write(string line)
    {
        lock (Gate)
        {
            Console.Error.WriteLine(line);
            Console.Error.Flush();
        }
    }
}
