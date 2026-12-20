using FileShare.Core.Models;
using FileShare.Core.Services;

namespace FileShare.Cli;

/// <summary>本次命令使用的有效设置（磁盘设置 + 命令行临时覆盖，不写回 settings.json）。</summary>
internal sealed class EffectiveSettings
{
    public EffectiveSettings(AppSettings settings, IAppSettingsService service, string settingsFilePath)
    {
        Settings = settings;
        Service = service;
        SettingsFilePath = settingsFilePath;
    }

    public AppSettings Settings { get; }

    public IAppSettingsService Service { get; }

    public string SettingsFilePath { get; }
}

/// <summary>设置加载与内存覆盖服务。</summary>
internal static class CliSettings
{
    public static EffectiveSettings Load(CliContext ctx, Action<AppSettings>? applyOverrides = null)
    {
        var path = Path.Combine(ctx.DataDir, "settings.json");
        var real = new JsonAppSettingsService(path, ctx.LoggerFactory);
        var clone = real.Current.Clone();
        applyOverrides?.Invoke(clone);
        return new EffectiveSettings(clone, new OverlaySettingsService(clone, path), path);
    }

    public static bool TryParseBool(string text, out bool value)
    {
        switch (text.Trim().ToLowerInvariant())
        {
            case "true":
            case "1":
            case "yes":
            case "on":
                value = true;
                return true;
            case "false":
            case "0":
            case "no":
            case "off":
                value = false;
                return true;
            default:
                value = false;
                return false;
        }
    }

    public static bool TryParseDeviceType(string text, out DeviceType value)
    {
        switch (text.Trim().ToLowerInvariant())
        {
            case "desktop":
                value = DeviceType.Desktop;
                return true;
            case "mobile":
                value = DeviceType.Mobile;
                return true;
            case "tablet":
                value = DeviceType.Tablet;
                return true;
            default:
                value = DeviceType.Desktop;
                return false;
        }
    }

    public static bool TryParseConflictPolicy(string text, out FileNameConflictPolicy value)
    {
        switch (text.Trim().ToLowerInvariant())
        {
            case "rename":
                value = FileNameConflictPolicy.Rename;
                return true;
            case "overwrite":
                value = FileNameConflictPolicy.Overwrite;
                return true;
            default:
                value = FileNameConflictPolicy.Rename;
                return false;
        }
    }

    public static DeviceType ParseDeviceTypeOrDefault(string? text)
    {
        return text is not null && TryParseDeviceType(text, out var value) ? value : DeviceType.Desktop;
    }
}

/// <summary>只读内存设置服务：命令行覆盖不落盘，但保留 SettingsFilePath 供 LocalSend 身份文件定位。</summary>
internal sealed class OverlaySettingsService : IAppSettingsService
{
    private readonly AppSettings _current;

    public OverlaySettingsService(AppSettings current, string settingsFilePath)
    {
        _current = current;
        SettingsFilePath = settingsFilePath;
    }

    public AppSettings Current => _current;

    public string SettingsFilePath { get; }

    public event EventHandler? Changed
    {
        add
        {
            // 一次性命令不需要变更通知
        }
        remove
        {
            // 一次性命令不需要变更通知
        }
    }

    public void Update(Action<AppSettings> mutate)
    {
        mutate(_current);
    }

    public void Save()
    {
        // 覆盖设置仅用于本次运行，不写回磁盘
    }

    public bool Reload() => false;
}
