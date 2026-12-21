using System.Globalization;
using FileShare.Core.Models;
using FileShare.Core.Services;

namespace FileShare.Cli.Commands;

/// <summary>settings：读取或修改 settings.json。</summary>
internal static class SettingsCommand
{
    private const string ValidKeys =
        "deviceName, deviceType, transferPort, tlsEnabled, autoAcceptFromFavorites, saveDirectory, favoriteDeviceIds, " +
        "conflictPolicy, enableMdns, enableMulticast, enableBroadcast, multicastAddress, multicastPort, broadcastPort, " +
        "parallelTransfers, uploadLimitKBps, webShareEnabled, webSharePort, webSharePin, networkWhitelist, networkBlacklist, " +
        "localSendEnabled, localSendPort, localSendPin";

    public static Task<int> RunAsync(CliContext ctx)
    {
        var action = ctx.Args.RequirePositional(0, "子命令（get | set）");
        var settingsPath = Path.Combine(ctx.DataDir, "settings.json");
        var service = new JsonAppSettingsService(settingsPath, ctx.LoggerFactory);

        switch (action.ToLowerInvariant())
        {
            case "get":
                ctx.Args.EnsurePositionalCount(1, "fileshare settings get [--json]");
                WriteResult(ctx, service.Current, settingsPath, "当前设置");
                return Task.FromResult(0);

            case "set":
                ApplySet(ctx, service, settingsPath);
                WriteResult(ctx, service.Current, settingsPath, "设置已保存");
                return Task.FromResult(0);

            default:
                throw new CliUsageException($"未知子命令: {action}（可用: get | set）");
        }
    }

    private static void ApplySet(CliContext ctx, JsonAppSettingsService service, string settingsPath)
    {
        var positionals = ctx.Parsed.Positionals;
        var pairCount = positionals.Count - 1;
        if (pairCount <= 0 || pairCount % 2 != 0)
        {
            throw new CliUsageException("用法: fileshare settings set <键> <值> [<键> <值> ...]");
        }

        var mutations = new List<Action<AppSettings>>();
        for (var i = 1; i < positionals.Count; i += 2)
        {
            var key = positionals[i];
            var value = positionals[i + 1];
            mutations.Add(ParseMutation(key, value));
        }

        service.Update(settings =>
        {
            foreach (var mutation in mutations)
            {
                mutation(settings);
            }
        });
    }

    private static Action<AppSettings> ParseMutation(string key, string value)
    {
        var normalized = NormalizeKey(key);
        var trimmed = value.Trim();

        switch (normalized)
        {
            case "devicename":
                if (string.IsNullOrWhiteSpace(trimmed) || trimmed.Length > 64)
                {
                    throw new CliUsageException("deviceName 不能为空且长度不能超过 64");
                }

                return s => s.DeviceName = trimmed;

            case "devicetype":
                if (!CliSettings.TryParseDeviceType(trimmed, out var deviceType))
                {
                    throw new CliUsageException("deviceType 只能是 desktop | mobile | tablet");
                }

                return s => s.DeviceType = deviceType;

            case "transferport":
                return s => s.TransferPort = ParseInt(key, trimmed, 1024, 65535);

            case "tlsenabled":
                return s => s.TlsEnabled = ParseBool(key, trimmed);

            case "autoacceptfromfavorites":
                return s => s.AutoAcceptFromFavorites = ParseBool(key, trimmed);

            case "savedirectory":
                return s => s.SaveDirectory = trimmed.Length == 0 ? null : trimmed;

            case "favoritedeviceids":
                return s => s.FavoriteDeviceIds = trimmed.Length == 0
                    ? new List<string>()
                    : trimmed.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Distinct()
                        .ToList();

            case "conflictpolicy":
                if (!CliSettings.TryParseConflictPolicy(trimmed, out var policy))
                {
                    throw new CliUsageException("conflictPolicy 只能是 rename | overwrite");
                }

                return s => s.ConflictPolicy = policy;

            case "enablemdns":
                return s => s.EnableMdns = ParseBool(key, trimmed);

            case "enablemulticast":
                return s => s.EnableMulticast = ParseBool(key, trimmed);

            case "enablebroadcast":
                return s => s.EnableBroadcast = ParseBool(key, trimmed);

            case "multicastaddress":
                return s => s.MulticastAddress = trimmed;

            case "multicastport":
                return s => s.MulticastPort = ParseInt(key, trimmed, 1024, 65535);

            case "broadcastport":
                return s => s.BroadcastPort = ParseInt(key, trimmed, 1024, 65535);

            case "paralleltransfers":
                return s => s.ParallelTransfers = ParseInt(key, trimmed, 1, 4);

            case "uploadlimitkbps":
                return s => s.UploadLimitKBps = ParseInt(key, trimmed, 0, 1_000_000);

            case "webshareenabled":
                return s => s.WebShareEnabled = ParseBool(key, trimmed);

            case "webshareport":
                return s => s.WebSharePort = ParseInt(key, trimmed, 1024, 65535);

            case "websharepin":
                return s => s.WebSharePin = trimmed;

            case "networkwhitelist":
                return s => s.NetworkWhitelist = trimmed;

            case "networkblacklist":
                return s => s.NetworkBlacklist = trimmed;

            case "localsendenabled":
                return s => s.LocalSendEnabled = ParseBool(key, trimmed);

            case "localsendport":
                return s => s.LocalSendPort = ParseInt(key, trimmed, 1024, 65535);

            case "localsendpin":
                return s => s.LocalSendPin = trimmed;

            default:
                throw new CliUsageException($"未知设置键: {key}。可用键: {ValidKeys}");
        }
    }

    private static string NormalizeKey(string key)
    {
        var chars = key.Trim().ToLowerInvariant().Where(ch => ch != '-' && ch != '_');
        return new string(chars.ToArray());
    }

    private static bool ParseBool(string key, string value)
    {
        if (!CliSettings.TryParseBool(value, out var result))
        {
            throw new CliUsageException($"{key} 需要布尔值（true/false/on/off/1/0），实际为: {value}");
        }

        return result;
    }

    private static int ParseInt(string key, string value, int min, int max)
    {
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) ||
            result < min || result > max)
        {
            throw new CliUsageException($"{key} 需要 {min}~{max} 之间的整数，实际为: {value}");
        }

        return result;
    }

    private static void WriteResult(CliContext ctx, AppSettings settings, string settingsPath, string title)
    {
        var result = new SettingsResult
        {
            Ok = true,
            DataDir = ctx.DataDir,
            SettingsPath = settingsPath,
            Settings = SettingsDto.FromSettings(settings)
        };

        ctx.WriteResult(result, CliJsonContext.Default.SettingsResult, value =>
        {
            Console.WriteLine($"{title}: {value.SettingsPath}");
            var s = value.Settings;
            Console.WriteLine($"  deviceName             = {s.DeviceName}");
            Console.WriteLine($"  deviceType             = {s.DeviceType}");
            Console.WriteLine($"  transferPort           = {s.TransferPort}");
            Console.WriteLine($"  tlsEnabled             = {s.TlsEnabled}");
            Console.WriteLine($"  autoAcceptFromFavorites= {s.AutoAcceptFromFavorites}");
            Console.WriteLine($"  saveDirectory          = {s.SaveDirectory ?? "<按文件类型自动归类>"}");
            Console.WriteLine($"  favoriteDeviceIds      = [{string.Join(", ", s.FavoriteDeviceIds)}]");
            Console.WriteLine($"  conflictPolicy         = {s.ConflictPolicy}");
            Console.WriteLine($"  discovery              = mdns:{s.EnableMdns} multicast:{s.EnableMulticast} broadcast:{s.EnableBroadcast} ({s.MulticastAddress}:{s.MulticastPort}, broadcast:{s.BroadcastPort})");
            Console.WriteLine($"  parallelTransfers      = {s.ParallelTransfers}");
            Console.WriteLine($"  uploadLimitKBps        = {s.UploadLimitKBps}");
            Console.WriteLine($"  webShare               = {s.WebShareEnabled} (port {s.WebSharePort})");
            Console.WriteLine($"  networkWhitelist       = {(s.NetworkWhitelist.Length == 0 ? "<空>" : s.NetworkWhitelist)}");
            Console.WriteLine($"  networkBlacklist       = {(s.NetworkBlacklist.Length == 0 ? "<空>" : s.NetworkBlacklist)}");
            Console.WriteLine($"  localSendEnabled       = {s.LocalSendEnabled} (port {s.LocalSendPort})");
        });
    }
}
