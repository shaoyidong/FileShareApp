using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace FileShare.Cli;

/// <summary>一次命令执行的上下文：解析结果、数据目录、日志与输出辅助。</summary>
internal sealed class CliContext
{
    public CliContext(
        ParsedCommandLine parsed,
        CommandDefinition definition,
        string dataDir,
        CliLoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        Parsed = parsed;
        Definition = definition;
        Args = new CommandArgs(parsed);
        DataDir = dataDir;
        LoggerFactory = loggerFactory;
        CancellationToken = cancellationToken;
    }

    public ParsedCommandLine Parsed { get; }

    public CommandArgs Args { get; }

    public CommandDefinition Definition { get; }

    public string DataDir { get; }

    public bool Json => Parsed.Json;

    public CliLoggerFactory LoggerFactory { get; }

    public CancellationToken CancellationToken { get; }

    public void WriteJson<T>(T value, JsonTypeInfo<T> typeInfo)
    {
        Console.Out.WriteLine(JsonSerializer.Serialize(value, typeInfo));
        Console.Out.Flush();
    }

    public void WriteLine(string text)
    {
        Console.Out.WriteLine(text);
        Console.Out.Flush();
    }

    /// <summary>输出一次性命令的结果：JSON 模式序列化对象，否则调用人读格式渲染。</summary>
    public void WriteResult<T>(T value, JsonTypeInfo<T> typeInfo, Action<T> humanRenderer)
    {
        if (Json)
        {
            WriteJson(value, typeInfo);
        }
        else
        {
            humanRenderer(value);
        }
    }

    public void WriteError(string message)
    {
        CliStderr.Write(message);
    }
}

/// <summary>NDJSON / 人读事件流输出器（线程安全，逐行刷新）。</summary>
internal sealed class EventStream
{
    private readonly object _gate = new();
    private readonly bool _json;

    public EventStream(bool json)
    {
        _json = json;
    }

    public bool IsJson => _json;

    public void Emit(CliEvent evt, string? humanLine = null)
    {
        lock (_gate)
        {
            if (_json)
            {
                Console.Out.WriteLine(JsonSerializer.Serialize(evt, CliJsonContext.Default.CliEvent));
            }
            else if (!string.IsNullOrEmpty(humanLine))
            {
                Console.Out.WriteLine(humanLine);
            }

            Console.Out.Flush();
        }
    }
}

/// <summary>完成项计数器：收到指定数量的成功项（文件或文本消息）时触发完成信号。</summary>
internal sealed class CompletionWaiter
{
    private readonly object _gate = new();
    private readonly int? _target;
    private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _count;

    public CompletionWaiter(int? target)
    {
        _target = target;
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _count;
            }
        }
    }

    public Task Completed => _done.Task;

    public void Record()
    {
        lock (_gate)
        {
            _count++;
            if (_target.HasValue && _count >= _target.Value)
            {
                _done.TrySetResult();
            }
        }
    }
}
