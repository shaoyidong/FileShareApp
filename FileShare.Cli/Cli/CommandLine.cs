using System.Globalization;
using System.Text;

namespace FileShare.Cli;

/// <summary>命令行参数错误（退出码 2）。</summary>
internal sealed class CliUsageException : Exception
{
    public CliUsageException(string message) : base(message)
    {
    }
}

/// <summary>解析后的命令行：命令名、位置参数、值选项与布尔选项。</summary>
internal sealed class ParsedCommandLine
{
    public string Command { get; set; } = string.Empty;

    public List<string> Positionals { get; } = new();

    public Dictionary<string, List<string>> Values { get; } = new(StringComparer.Ordinal);

    public HashSet<string> Flags { get; } = new(StringComparer.Ordinal);

    public bool Help { get; set; }

    public bool Version => Flags.Contains("--version");

    public bool Json => Flags.Contains("--json");

    public string? GetValue(string name)
    {
        return Values.TryGetValue(name, out var list) && list.Count > 0 ? list[^1] : null;
    }

    public IReadOnlyList<string> GetValues(string name)
    {
        return Values.TryGetValue(name, out var list) ? list : Array.Empty<string>();
    }

    public bool HasFlag(string name) => Flags.Contains(name);

    public bool HasAnyOption(string name) => Values.ContainsKey(name) || Flags.Contains(name);
}

/// <summary>命令的静态描述（用于帮助与选项白名单校验）。</summary>
internal sealed record CommandDefinition(
    string Name,
    string Summary,
    string Usage,
    string[] OptionLines,
    string[] Examples,
    string[] AllowedOptions)
{
    public string[] AllowedFlags { get; init; } = Array.Empty<string>();
}

/// <summary>命令目录：选项分类、命令定义与帮助文本。</summary>
internal static class CommandCatalog
{
    public const string Version = "1.0.0";

    /// <summary>需要参数值的选项（其余已知选项均为布尔开关）。</summary>
    public static readonly HashSet<string> ValueOptions = new(StringComparer.Ordinal)
    {
        "--data-dir",
        "--log-level",
        "--port",
        "--localsend-port",
        "--duration",
        "--protocol",
        "--name",
        "--cidr",
        "--timeout",
        "--file",
        "--folder",
        "--text",
        "--text-file",
        "--parallel",
        "--save-dir",
        "--max",
        "--ready-file",
        "--localsend-pin",
        "--limit",
        "--before-id",
        "--direction"
    };

    /// <summary>布尔开关（不消费后续参数）。</summary>
    public static readonly HashSet<string> FlagOptions = new(StringComparer.Ordinal)
    {
        "--json",
        "--verbose",
        "--help",
        "--version",
        "--tls",
        "--no-tls",
        "--localsend",
        "--no-localsend",
        "--no-discovery",
        "--reject",
        "--progress",
        "--once",
        "--keep"
    };

    public static readonly HashSet<string> RepeatableOptions = new(StringComparer.Ordinal)
    {
        "--file",
        "--folder"
    };

    /// <summary>所有命令都允许的选项。</summary>
    public static readonly HashSet<string> GlobalOptions = new(StringComparer.Ordinal)
    {
        "--data-dir",
        "--json",
        "--verbose",
        "--log-level",
        "--help",
        "--version"
    };

    public static readonly IReadOnlyDictionary<string, CommandDefinition> Commands = BuildCommands();

    private static Dictionary<string, CommandDefinition> BuildCommands()
    {
#pragma warning disable CA1861 // 不要将常量数组作为参数
        var list = new[]
        {
            new CommandDefinition(
                "doctor",
                "检查运行环境、数据目录、端口、数据库与 TLS 是否就绪",
                "fileshare doctor [--port <端口>] [--localsend-port <端口>] [--json]",
                new[]
                {
                    "  --port <端口>            覆盖要检查的文件传输端口（默认取设置）",
                    "  --localsend-port <端口>  覆盖要检查的 LocalSend 端口（默认取设置）"
                },
                new[]
                {
                    "fileshare doctor --json",
                    "fileshare doctor --data-dir D:\\tmp\\fs --port 5440 --json"
                },
                new[] { "--port", "--localsend-port" }),

            new CommandDefinition(
                "discover",
                "发现局域网内的 FileShare 设备与 LocalSend 设备",
                "fileshare discover [--duration <秒>] [--protocol all|fileshare|localsend] [--cidr <网段>] [--name <名称>] [--port <端口>] [--tls|--no-tls] [--localsend-port <端口>] [--json]",
                new[]
                {
                    "  --duration <秒>          发现等待时间（默认 3）",
                    "  --protocol <值>          all | fileshare | localsend（默认 all）",
                    "  --cidr <网段>            额外执行网段扫描（如 192.168.1.0/24，仅 FileShare 协议）",
                    "  --name <名称>            本次公告使用的设备名（不写回设置）",
                    "  --port <端口>            FileShare 本机端口（默认取设置）",
                    "  --tls / --no-tls         公告是否声明支持 TLS（默认取设置）",
                    "  --localsend-port <端口>  本次 LocalSend 监听端口（默认取设置）"
                },
                new[]
                {
                    "fileshare discover --duration 3 --json",
                    "fileshare discover --protocol fileshare --duration 5"
                },
                new[] { "--duration", "--protocol", "--cidr", "--name", "--port", "--localsend-port" })
            {
                AllowedFlags = new[] { "--tls", "--no-tls" }
            },

            new CommandDefinition(
                "probe",
                "探测指定地址上的 FileShare / LocalSend 服务",
                "fileshare probe <地址> [--protocol all|fileshare|localsend] [--timeout <秒>] [--json]",
                new[]
                {
                    "  --protocol <值>  all | fileshare | localsend（默认 all）",
                    "  --timeout <秒>   探测超时（默认 10）"
                },
                new[]
                {
                    "fileshare probe 192.168.1.50 --json",
                    "fileshare probe 192.168.1.50:53317 --protocol localsend --json"
                },
                new[] { "--protocol", "--timeout" }),

            new CommandDefinition(
                "send",
                "向目标设备发送文件、文件夹或文本消息",
                "fileshare send <目标地址> (--file <路径>... | --folder <目录>... | --text <文本> | --text-file <文件>) [--protocol fileshare|localsend] [--tls|--no-tls] [--name <名称>] [--port <端口>] [--parallel <1-4>] [--timeout <秒>] [--json]",
                new[]
                {
                    "  --file <路径>       要发送的文件，可重复",
                    "  --folder <目录>     要发送的文件夹（递归保留目录结构），可重复",
                    "  --text <文本>       发送一条文本消息",
                    "  --text-file <文件>  从 UTF-8 文件读取文本消息（- 表示标准输入）",
                    "  --protocol <值>     fileshare | localsend（默认 fileshare）",
                    "  --tls / --no-tls    启用 / 关闭本次 FileShare 发送的 TLS（默认取设置；LocalSend 自动协商 HTTPS/HTTP）",
                    "  --name <名称>       本次使用的设备名（不写回设置）",
                    "  --port <端口>       本机 FileShare 监听端口（默认 0=临时端口）",
                    "  --parallel <1-4>    多文件并发数（默认取设置）",
                    "  --timeout <秒>      整体超时（默认 60）"
                },
                new[]
                {
                    "fileshare send 127.0.0.1:5440 --file .\\a.txt --json",
                    "fileshare send 192.168.1.50 --folder .\\photos --tls --json",
                    "fileshare send 192.168.1.50 --text \"hello\" --json",
                    "fileshare send 192.168.1.50:53317 --protocol localsend --file .\\a.txt --json"
                },
                new[] { "--file", "--folder", "--text", "--text-file", "--protocol", "--name", "--port", "--parallel", "--timeout" })
            {
                AllowedFlags = new[] { "--tls", "--no-tls" }
            },

            new CommandDefinition(
                "receive",
                "启动无界面接收端（可选同时开启 LocalSend 互通），输出事件流",
                "fileshare receive [--port <端口>] [--save-dir <目录>] [--tls|--no-tls] [--localsend|--no-localsend] [--localsend-port <端口>] [--localsend-pin <PIN>] [--no-discovery] [--reject] [--once | --max <数量>] [--timeout <秒>] [--ready-file <文件>] [--progress] [--json]",
                new[]
                {
                    "  --port <端口>                FileShare 监听端口（默认取设置）",
                    "  --save-dir <目录>            接收文件保存目录（不写回设置；默认按文件类型归类或跟随设置）",
                    "  --tls / --no-tls             是否启用 FileShare TLS（默认取设置）",
                    "  --localsend / --no-localsend 是否同时启动 LocalSend 互通（默认取设置）",
                    "  --localsend-port <端口>      本次 LocalSend 监听端口（默认取设置）",
                    "  --localsend-pin <PIN>        本次 LocalSend 接收 PIN（不写回设置）",
                    "  --no-discovery               关闭 FileShare 自动发现（仅监听端口，适合本机回环测试）",
                    "  --reject                     自动拒绝所有文件接收请求（文本消息仍按协议接收）",
                    "  --once                       收到 1 项（文件或文本消息）后自动退出",
                    "  --max <数量>                 收到指定数量后自动退出",
                    "  --timeout <秒>               最长运行时间（0=不限；有 --once/--max 时默认 60，否则默认 0）",
                    "  --ready-file <文件>          就绪后写入包含端口信息的 JSON 文件（便于脚本等待）",
                    "  --progress                   输出传输进度事件（transfer_progress / localsend_progress）",
                    "  NDJSON 事件名: ready / request / transfer_completed / message_received /",
                    "    fingerprint_first_use / fingerprint_mismatch / localsend_request /",
                    "    localsend_progress / localsend_transfer / localsend_file_received /",
                    "    localsend_message / localsend_peer / localsend_peer_lost / stopped / error"
                },
                new[]
                {
                    "fileshare receive --port 5440 --tls --no-localsend --no-discovery --save-dir .\\recv --once --timeout 30 --json",
                    "fileshare receive --port 5440 --localsend --localsend-port 53317 --once --timeout 60 --json",
                    "fileshare receive --port 5440 --reject --timeout 10 --json"
                },
                new[] { "--port", "--save-dir", "--timeout", "--max", "--ready-file", "--localsend-port", "--localsend-pin" })
            {
                AllowedFlags = new[] { "--tls", "--no-tls", "--localsend", "--no-localsend", "--no-discovery", "--reject", "--progress", "--once" }
            },

            new CommandDefinition(
                "history",
                "查看或清空当前数据目录下的传输历史",
                "fileshare history list [--limit <数量>] [--before-id <ID>] [--direction send|receive] [--json]\n      fileshare history clear [--json]",
                new[]
                {
                    "  --limit <数量>     每页条数（默认 20，最大 500）",
                    "  --before-id <ID>   分页游标：只取 Id 小于该值的记录",
                    "  --direction <值>   all | send | receive（默认 all）"
                },
                new[]
                {
                    "fileshare history list --json",
                    "fileshare history list --direction receive --limit 5 --json",
                    "fileshare history clear --json"
                },
                new[] { "--limit", "--before-id", "--direction" }),

            new CommandDefinition(
                "settings",
                "读取或修改设置（settings.json）",
                "fileshare settings get [--json]\n      fileshare settings set <键> <值> [<键> <值> ...] [--json]",
                new[]
                {
                    "可用键（不区分大小写，支持 camelCase / kebab-case）:",
                    "  deviceName, deviceType(desktop|mobile|tablet), transferPort, tlsEnabled,",
                    "  autoAcceptFromFavorites, saveDirectory, favoriteDeviceIds(逗号分隔), conflictPolicy(rename|overwrite),",
                    "  enableMdns, enableMulticast, enableBroadcast, multicastAddress, multicastPort, broadcastPort,",
                    "  parallelTransfers(1-4), uploadLimitKBps, webShareEnabled, webSharePort, webSharePin,",
                    "  networkWhitelist, networkBlacklist, localSendEnabled, localSendPort, localSendPin"
                },
                new[]
                {
                    "fileshare settings get --json",
                    "fileshare settings set deviceName AI-Test transferPort 5440 tlsEnabled false",
                    "fileshare settings set saveDirectory /tmp/recv localSendEnabled true"
                },
                Array.Empty<string>()),

            new CommandDefinition(
                "trust",
                "查看 / 遗忘 / 清空 TLS 与 LocalSend 信任指纹",
                "fileshare trust list [--json]\n      fileshare trust forget <ID或端点> [--protocol all|fileshare|localsend] [--json]\n      fileshare trust clear [--protocol all|fileshare|localsend] [--json]",
                new[]
                {
                    "  --protocol <值>  all | fileshare | localsend"
                },
                new[]
                {
                    "fileshare trust list --json",
                    "fileshare trust forget <deviceId> --json",
                    "fileshare trust clear --json"
                },
                new[] { "--protocol" }),

            new CommandDefinition(
                "smoke",
                "一键端到端自检（明文 / 文件夹 / TLS / 文本 / LocalSend 回路）",
                "fileshare smoke [--keep] [--json]",
                new[]
                {
                    "  --keep  保留临时数据目录以便排查（路径见输出中的 dataDir）",
                    "  自检步骤：FileShare 明文文件、文件夹、TLS 双向认证、文本消息、LocalSend 本机回环（文件 + 文本）"
                },
                new[]
                {
                    "fileshare smoke --json",
                    "fileshare smoke --keep"
                },
                Array.Empty<string>())
            {
                AllowedFlags = new[] { "--keep" }
            }
        };
#pragma warning restore CA1861 // 不要将常量数组作为参数

        return list.ToDictionary(item => item.Name, StringComparer.Ordinal);
    }

    public static ParsedCommandLine Parse(string[] args)
    {
        var result = new ParsedCommandLine();
        var positionalsOnly = false;

        for (var i = 0; i < args.Length; i++)
        {
            var token = args[i];

            if (positionalsOnly)
            {
                AddPositional(result, token);
                continue;
            }

            if (token == "--")
            {
                positionalsOnly = true;
                continue;
            }

            if (token is "-h" or "--help")
            {
                result.Help = true;
                continue;
            }

            if (token.StartsWith("--", StringComparison.Ordinal))
            {
                var name = token;
                string? inlineValue = null;
                var eq = token.IndexOf('=');
                if (eq > 0)
                {
                    name = token[..eq];
                    inlineValue = token[(eq + 1)..];
                }

                if (FlagOptions.Contains(name))
                {
                    if (inlineValue is not null)
                    {
                        throw new CliUsageException($"选项 {name} 不接受参数值");
                    }

                    result.Flags.Add(name);
                    continue;
                }

                if (ValueOptions.Contains(name))
                {
                    string value;
                    if (inlineValue is not null)
                    {
                        value = inlineValue;
                    }
                    else
                    {
                        if (i + 1 >= args.Length)
                        {
                            throw new CliUsageException($"选项 {name} 缺少参数值");
                        }

                        value = args[++i];
                    }

                    if (!result.Values.TryGetValue(name, out var list))
                    {
                        list = new List<string>();
                        result.Values[name] = list;
                    }
                    else if (!RepeatableOptions.Contains(name))
                    {
                        throw new CliUsageException($"选项 {name} 不能重复指定");
                    }

                    list.Add(value);
                    continue;
                }

                throw new CliUsageException($"未知选项: {name}");
            }

            if (token.StartsWith('-') && token.Length > 1)
            {
                throw new CliUsageException($"未知选项: {token}");
            }

            if (string.IsNullOrEmpty(result.Command))
            {
                result.Command = token;
            }
            else
            {
                result.Positionals.Add(token);
            }
        }

        return result;
    }

    private static void AddPositional(ParsedCommandLine result, string token)
    {
        if (string.IsNullOrEmpty(result.Command))
        {
            result.Command = token;
        }
        else
        {
            result.Positionals.Add(token);
        }
    }

    /// <summary>校验某命令是否使用了不属于它的选项。</summary>
    public static void ValidateOptions(ParsedCommandLine parsed, CommandDefinition definition)
    {
        var allowed = new HashSet<string>(GlobalOptions, StringComparer.Ordinal);
        foreach (var option in definition.AllowedOptions)
        {
            allowed.Add(option);
        }

        foreach (var flag in definition.AllowedFlags)
        {
            allowed.Add(flag);
        }

        foreach (var name in parsed.Values.Keys)
        {
            if (!allowed.Contains(name))
            {
                throw new CliUsageException($"选项 {name} 不适用于命令 {definition.Name}");
            }
        }

        foreach (var name in parsed.Flags)
        {
            if (!allowed.Contains(name))
            {
                throw new CliUsageException($"选项 {name} 不适用于命令 {definition.Name}");
            }
        }
    }

    public static string RenderRootHelp()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"fileshare {Version} — FileShare 命令行工具（面向 AI 智能体与自动化测试）");
        sb.AppendLine();
        sb.AppendLine("用法:");
        sb.AppendLine("  fileshare <命令> [选项]");
        sb.AppendLine();
        sb.AppendLine("命令:");
        sb.AppendLine("  help       显示帮助（fileshare help [命令]）");
        foreach (var command in Commands.Values)
        {
            sb.AppendLine($"  {command.Name,-10} {command.Summary}");
        }

        sb.AppendLine();
        AppendGlobalOptions(sb);
        sb.AppendLine();
        sb.AppendLine("退出码: 0 成功 | 1 失败 | 2 参数错误 | 3 超时 | 4 未找到目标");
        sb.AppendLine();
        sb.AppendLine("常用示例:");
        sb.AppendLine("  fileshare doctor --json");
        sb.AppendLine("  fileshare smoke --json");
        sb.AppendLine("  fileshare receive --port 5440 --tls --no-localsend --no-discovery --save-dir ./recv --once --timeout 30 --json");
        sb.AppendLine("  fileshare send 127.0.0.1:5440 --file ./a.txt --tls --json");
        sb.AppendLine("  fileshare receive --port 5440 --localsend --localsend-port 53317 --max 2 --timeout 60 --json");
        sb.AppendLine("  fileshare send 127.0.0.1:53317 --protocol localsend --file ./a.txt --json");
        sb.AppendLine("  fileshare settings set deviceName AI-Test transferPort 5440 tlsEnabled false");
        sb.AppendLine();
        sb.AppendLine("使用 'fileshare <命令> --help' 查看单个命令的选项说明。");
        return sb.ToString();
    }

    public static string RenderCommandHelp(CommandDefinition definition)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"fileshare {definition.Name} — {definition.Summary}");
        sb.AppendLine();
        sb.AppendLine("用法:");
        foreach (var line in definition.Usage.Split('\n'))
        {
            sb.AppendLine($"  {line.Trim()}");
        }

        sb.AppendLine();
        sb.AppendLine("选项:");
        foreach (var line in definition.OptionLines)
        {
            sb.AppendLine(line);
        }

        sb.AppendLine();
        AppendGlobalOptions(sb);

        if (definition.Examples.Length > 0)
        {
            sb.AppendLine();
            sb.AppendLine("示例:");
            foreach (var example in definition.Examples)
            {
                sb.AppendLine($"  {example}");
            }
        }

        return sb.ToString();
    }

    private static void AppendGlobalOptions(StringBuilder sb)
    {
        sb.AppendLine("全局选项:");
        sb.AppendLine("  --data-dir <目录>   隔离的数据目录（覆盖 FILESHARE_DATA_DIR；默认 %APPDATA%\\FileShare.Cli）");
        sb.AppendLine("  --json              以 JSON（一次性命令）或 NDJSON（长驻命令）输出到 stdout");
        sb.AppendLine("  --verbose           在 stderr 输出详细日志；--log-level <debug|info|warn|error|off> 精确控制");
        sb.AppendLine("  -h, --help          显示帮助（可配合命令：fileshare send --help）");
        sb.AppendLine("  --version           显示版本");
    }
}

/// <summary>强类型读取命令选项，统一做范围校验与报错。</summary>
internal sealed class CommandArgs
{
    private readonly ParsedCommandLine _parsed;

    public CommandArgs(ParsedCommandLine parsed)
    {
        _parsed = parsed;
    }

    public ParsedCommandLine Parsed => _parsed;

    public string? GetString(string option)
    {
        var value = _parsed.GetValue(option);
        return value?.Trim();
    }

    public IReadOnlyList<string> GetStrings(string option) => _parsed.GetValues(option);

    public bool HasFlag(string option) => _parsed.HasFlag(option);

    public bool HasOption(string option) => _parsed.HasAnyOption(option);

    public int? GetInt(string option, int min, int max)
    {
        var text = _parsed.GetValue(option);
        if (text is null)
        {
            return null;
        }

        if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ||
            value < min || value > max)
        {
            throw new CliUsageException($"选项 {option} 需要 {min}~{max} 之间的整数，实际为: {text}");
        }

        return value;
    }

    public double? GetDouble(string option, double min, double max)
    {
        var text = _parsed.GetValue(option);
        if (text is null)
        {
            return null;
        }

        if (!double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
            double.IsNaN(value) || double.IsInfinity(value) || value < min || value > max)
        {
            throw new CliUsageException($"选项 {option} 需要 {min}~{max} 之间的数字，实际为: {text}");
        }

        return value;
    }

    public string? GetChoice(string option, params string[] choices)
    {
        var value = _parsed.GetValue(option);
        if (value is null)
        {
            return null;
        }

        var normalized = value.Trim().ToLowerInvariant();
        foreach (var choice in choices)
        {
            if (string.Equals(choice, normalized, StringComparison.Ordinal))
            {
                return normalized;
            }
        }

        throw new CliUsageException($"选项 {option} 只能是 {string.Join(" | ", choices)}，实际为: {value}");
    }

    /// <summary>解析 --xxx / --no-xxx 开关对，两个同时出现时报错。</summary>
    public bool? GetToggle(string onFlag, string offFlag)
    {
        var on = _parsed.HasFlag(onFlag);
        var off = _parsed.HasFlag(offFlag);
        if (on && off)
        {
            throw new CliUsageException($"选项 {onFlag} 与 {offFlag} 不能同时使用");
        }

        if (on)
        {
            return true;
        }

        if (off)
        {
            return false;
        }

        return null;
    }

    public string RequirePositional(int index, string name)
    {
        if (index >= _parsed.Positionals.Count)
        {
            throw new CliUsageException($"缺少参数: {name}");
        }

        var value = _parsed.Positionals[index];
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new CliUsageException($"参数 {name} 不能为空");
        }

        return value;
    }

    public void EnsurePositionalCount(int expected, string usageHint)
    {
        if (_parsed.Positionals.Count != expected)
        {
            throw new CliUsageException($"参数个数不正确。用法: {usageHint}");
        }
    }
}
