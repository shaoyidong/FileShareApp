using FileShare.Core.Models;
using FileShare.Core.Models.Entities;
using FileShare.Core.Services;

namespace FileShare.Cli.Commands;

/// <summary>history：查看 / 清空当前数据目录下的传输历史。</summary>
internal static class HistoryCommand
{
    public static async Task<int> RunAsync(CliContext ctx)
    {
        var action = ctx.Args.RequirePositional(0, "子命令（list | clear）").ToLowerInvariant();
        var databasePath = Path.Combine(ctx.DataDir, "fileshare.db");
        var database = new DatabaseService(databasePath, ctx.LoggerFactory);

        switch (action)
        {
            case "list":
                return await RunListAsync(ctx, database).ConfigureAwait(false);
            case "clear":
                return await RunClearAsync(ctx, database).ConfigureAwait(false);
            default:
                throw new CliUsageException($"未知子命令: {action}（可用: list | clear）");
        }
    }

    private static async Task<int> RunListAsync(CliContext ctx, DatabaseService database)
    {
        ctx.Args.EnsurePositionalCount(1, "fileshare history list [--limit <数量>] [--before-id <ID>] [--direction send|receive] [--json]");
        var limit = ctx.Args.GetInt("--limit", 1, 500) ?? 20;
        var beforeId = ctx.Args.GetInt("--before-id", 1, int.MaxValue);
        var directionText = ctx.Args.GetChoice("--direction", "all", "send", "receive") ?? "all";
        TransferDirection? direction = directionText switch
        {
            "send" => TransferDirection.Send,
            "receive" => TransferDirection.Receive,
            _ => null
        };

        var total = await database.CountReceiveHistoryAsync(direction).ConfigureAwait(false);
        var page = await database.GetReceiveHistoryPageAsync(limit, beforeId, direction).ConfigureAwait(false);
        var result = new HistoryResult
        {
            Ok = true,
            Total = total,
            Count = page.Count,
            Limit = limit,
            BeforeId = beforeId,
            Direction = directionText,
            Items = page.Select(ToDto).ToList()
        };

        ctx.WriteResult(result, CliJsonContext.Default.HistoryResult, human =>
        {
            Console.WriteLine($"传输历史（共 {human.Total} 条，本次返回 {human.Count} 条，方向 {human.Direction}）:");
            if (human.Items.Count == 0)
            {
                Console.WriteLine("  （无记录）");
                return;
            }

            foreach (var item in human.Items)
            {
                var content = item.IsMessage
                    ? $"消息: {item.Message}"
                    : item.FilePath ?? Path.Combine(item.SavePath, item.FileName);
                var error = string.IsNullOrEmpty(item.ErrorMessage) ? string.Empty : $" 错误={item.ErrorMessage}";
                Console.WriteLine(
                    $"  #{item.Id} [{item.Direction}] [{item.Status}] {item.PeerName ?? item.PeerId ?? "?"} | " +
                    $"{item.FileName} ({item.FileSize} B) | {item.CreatedAt:yyyy-MM-dd HH:mm:ss}Z | {content}{error}");
            }
        });
        return 0;
    }

    private static async Task<int> RunClearAsync(CliContext ctx, DatabaseService database)
    {
        ctx.Args.EnsurePositionalCount(1, "fileshare history clear [--json]");
        if (ctx.Args.HasOption("--limit") || ctx.Args.HasOption("--before-id") || ctx.Args.HasOption("--direction"))
        {
            throw new CliUsageException("history clear 不支持分页或方向筛选选项");
        }

        var removed = await database.CountReceiveHistoryAsync(null).ConfigureAwait(false);
        var ok = await database.ClearReceiveHistoryAsync().ConfigureAwait(false);
        var result = new HistoryClearResult { Ok = ok, Removed = removed };
        ctx.WriteResult(result, CliJsonContext.Default.HistoryClearResult, human =>
        {
            Console.WriteLine(human.Ok ? $"已清空传输历史（{human.Removed} 条）" : "清空传输历史失败");
        });
        return ok ? 0 : 1;
    }

    private static HistoryItemDto ToDto(ReceiveHistoryEntity entity) => new()
    {
        Id = entity.Id,
        Direction = entity.Direction == TransferDirection.Send ? "send" : "receive",
        PeerId = entity.PeerId ?? entity.SenderId,
        PeerName = entity.PeerName ?? entity.SenderDeviceName,
        FileName = entity.FileName,
        FileSize = entity.FileSize,
        Status = entity.Status.ToString().ToLowerInvariant(),
        ErrorMessage = entity.ErrorMessage,
        CreatedAt = entity.CreatedAt,
        SavePath = entity.SavePath,
        FilePath = entity.FilePath,
        Message = entity.Message,
        IsMessage = entity.Message is not null
    };
}
