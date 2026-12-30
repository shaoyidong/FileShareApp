using Avalonia.Logging;
using Serilog;

namespace FileShare.Desktop.Helpers;

/// <summary>把 Avalonia 内部日志桥接到 Serilog（仅 Avalonia 桌面端需要）。</summary>
public static class AvaloniaLoggingBridge
{
    /// <summary>将 Avalonia 内部日志路由到 Serilog。</summary>
    public static void RouteAvaloniaToSerilog(ILogger serilogLogger)
    {
        Logger.Sink = new AvaloniaSerilogSink(serilogLogger);
    }
}