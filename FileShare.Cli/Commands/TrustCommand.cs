using System.Text.Json;
using FileShare.Core.Crypto;
using FileShare.LocalSend;

namespace FileShare.Cli.Commands;

/// <summary>trust：查看 / 遗忘 / 清空 FileShare TLS 与 LocalSend 的 TOFU 信任指纹。</summary>
internal static class TrustCommand
{
    public static Task<int> RunAsync(CliContext ctx)
    {
        var action = ctx.Args.RequirePositional(0, "子命令（list | forget | clear）").ToLowerInvariant();
        var fingerprintPath = Path.Combine(ctx.DataDir, "crypto", "fingerprints.txt");
        var localSendTrustPath = Path.Combine(ctx.DataDir, "localsend-trusted.json");

        switch (action)
        {
            case "list":
                if (ctx.Args.HasOption("--protocol"))
                {
                    throw new CliUsageException("trust list 不支持 --protocol（总是同时列出两类信任记录）");
                }

                ctx.Args.EnsurePositionalCount(1, "fileshare trust list [--json]");
                return Task.FromResult(RunList(ctx, fingerprintPath, localSendTrustPath));

            case "forget":
                ctx.Args.EnsurePositionalCount(2, "fileshare trust forget <ID或端点> [--protocol all|fileshare|localsend] [--json]");
                return Task.FromResult(RunForget(ctx, fingerprintPath, localSendTrustPath));

            case "clear":
                ctx.Args.EnsurePositionalCount(1, "fileshare trust clear [--protocol all|fileshare|localsend] [--json]");
                return Task.FromResult(RunClear(ctx, fingerprintPath, localSendTrustPath));

            default:
                throw new CliUsageException($"未知子命令: {action}（可用: list | forget | clear）");
        }
    }

    private static int RunList(CliContext ctx, string fingerprintPath, string localSendTrustPath)
    {
        var fileShareEntries = new List<TrustEntryDto>();
        try
        {
            foreach (var (deviceId, fingerprint, notAfterUtc) in new FingerprintStore(fingerprintPath).GetTrustedDevices())
            {
                fileShareEntries.Add(new TrustEntryDto
                {
                    Id = deviceId,
                    Fingerprint = fingerprint,
                    NotAfterUtc = notAfterUtc == DateTime.MinValue ? null : notAfterUtc.ToString("O")
                });
            }
        }
        catch (Exception ex)
        {
            ctx.WriteError($"读取 FileShare 信任记录失败: {ex.Message}");
        }

        var localSendEntries = LoadLocalSendTrust(localSendTrustPath)
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => new TrustEntryDto { Id = pair.Key, Fingerprint = pair.Value })
            .ToList();

        var result = new TrustResult
        {
            Ok = true,
            DataDir = ctx.DataDir,
            FileShare = fileShareEntries,
            LocalSend = localSendEntries
        };

        ctx.WriteResult(result, CliJsonContext.Default.TrustResult, human =>
        {
            Console.WriteLine($"信任记录（数据目录 {human.DataDir}）:");
            Console.WriteLine($"FileShare TLS 指纹（{human.FileShare.Count} 条）:");
            if (human.FileShare.Count == 0)
            {
                Console.WriteLine("  （无）");
            }

            foreach (var entry in human.FileShare)
            {
                Console.WriteLine($"  - {entry.Id}  {entry.Fingerprint}  到期: {entry.NotAfterUtc ?? "未知"}");
            }

            Console.WriteLine($"LocalSend 对端指纹（{human.LocalSend.Count} 条）:");
            if (human.LocalSend.Count == 0)
            {
                Console.WriteLine("  （无）");
            }

            foreach (var entry in human.LocalSend)
            {
                Console.WriteLine($"  - {entry.Id}  {entry.Fingerprint}");
            }
        });
        return 0;
    }

    private static int RunForget(CliContext ctx, string fingerprintPath, string localSendTrustPath)
    {
        var id = ctx.Parsed.Positionals[1];
        var protocol = ctx.Args.GetChoice("--protocol", "all", "fileshare", "localsend") ?? "all";

        var fileShareChanged = false;
        if (protocol is "all" or "fileshare")
        {
            try
            {
                fileShareChanged = new FingerprintStore(fingerprintPath).Forget(id);
            }
            catch (Exception ex)
            {
                ctx.WriteError($"删除 FileShare 信任记录失败: {ex.Message}");
            }
        }

        var localSendChanged = false;
        if (protocol is "all" or "localsend")
        {
            var map = LoadLocalSendTrust(localSendTrustPath);
            var match = map.Keys.FirstOrDefault(key => string.Equals(key, id, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                map.Remove(match);
                SaveLocalSendTrust(localSendTrustPath, map);
                localSendChanged = true;
            }
        }

        var ok = fileShareChanged || localSendChanged;
        var result = new TrustMutationResult
        {
            Ok = ok,
            Protocol = protocol,
            FileShareChanged = fileShareChanged,
            LocalSendChanged = localSendChanged,
            Error = ok ? null : $"未找到信任记录: {id}"
        };

        ctx.WriteResult(result, CliJsonContext.Default.TrustMutationResult, human =>
        {
            if (human.Ok)
            {
                Console.WriteLine($"已删除信任记录: {id}（FileShare={human.FileShareChanged}, LocalSend={human.LocalSendChanged}）");
            }
            else
            {
                Console.WriteLine(human.Error);
            }
        });

        if (!ok)
        {
            ctx.WriteError(result.Error!);
        }

        return ok ? 0 : 1;
    }

    private static int RunClear(CliContext ctx, string fingerprintPath, string localSendTrustPath)
    {
        var protocol = ctx.Args.GetChoice("--protocol", "all", "fileshare", "localsend") ?? "all";
        var fileShareCleared = false;
        var localSendCleared = false;

        if (protocol is "all" or "fileshare")
        {
            new FingerprintStore(fingerprintPath).Clear();
            fileShareCleared = true;
        }

        if (protocol is "all" or "localsend")
        {
            LocalSendTrustStore.LoadOrCreate(localSendTrustPath).Clear();
            localSendCleared = true;
        }

        var result = new TrustMutationResult
        {
            Ok = true,
            Protocol = protocol,
            FileShareChanged = fileShareCleared,
            LocalSendChanged = localSendCleared
        };

        ctx.WriteResult(result, CliJsonContext.Default.TrustMutationResult, human =>
        {
            Console.WriteLine($"已清空信任记录（FileShare={human.FileShareChanged}, LocalSend={human.LocalSendChanged}）");
        });
        return 0;
    }

    private static Dictionary<string, string> LoadLocalSendTrust(string path)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path))
        {
            return result;
        }

        try
        {
            var map = JsonSerializer.Deserialize(File.ReadAllText(path), CliJsonContext.Default.StringMap);
            if (map is not null)
            {
                foreach (var pair in map)
                {
                    result[pair.Key] = pair.Value;
                }
            }
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        {
            // 损坏文件按空库处理
        }

        return result;
    }

    private static void SaveLocalSendTrust(string path, Dictionary<string, string> map)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var normalized = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in map)
        {
            normalized[pair.Key] = pair.Value;
        }

        File.WriteAllText(path, JsonSerializer.Serialize(normalized, CliJsonContext.Default.StringMap));
    }
}
