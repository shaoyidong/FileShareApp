using FileShare.Core.Common;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;

namespace FileShare.Core.Services;

// 接口定义已拆到 IAppSettingsService.cs。

/// <summary>
/// 基于 JSON 文件的设置服务实现。
/// <para>写入采用「临时文件 + 替换」的方式，避免断电/崩溃导致配置文件半写损坏。</para>
/// </summary>
public sealed class JsonAppSettingsService : IAppSettingsService
{
    private readonly Lock _gate = new();
    private readonly ILogger<JsonAppSettingsService> _logger;
    private AppSettings _current = new();

    public JsonAppSettingsService(string settingsFilePath, ILoggerFactory? loggerFactory = null)
    {
        if (string.IsNullOrWhiteSpace(settingsFilePath))
        {
            throw new ArgumentException("设置文件路径不能为空", nameof(settingsFilePath));
        }

        SettingsFilePath = settingsFilePath;
        _logger = loggerFactory?.CreateLogger<JsonAppSettingsService>() ?? NullLogger<JsonAppSettingsService>.Instance;
        Reload();
    }

    /// <inheritdoc />
    public string SettingsFilePath { get; }

    /// <inheritdoc />
    public AppSettings Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public bool Reload()
    {
        var needsMigration = false;
        bool result;
        lock (_gate)
        {
            try
            {
                if (!File.Exists(SettingsFilePath))
                {
                    _current = new AppSettings();
                    return false;
                }

                var json = File.ReadAllText(SettingsFilePath);
                var loaded = JsonSerializer.Deserialize(json, SourceGenerationContext.Default.AppSettings)
                             ?? new AppSettings();
                loaded.Normalize();

                // 旧默认端口迁移：5237 在 Windows 上常落入 WSL/Docker/Hyper-V 的 TCP 保留段，
                // Bind 会报 10013 导致服务起不来。旧配置自动换到新默认端口，避免用户被卡住。
                if (loaded.TransferPort == AppSettings.LegacyDefaultTransferPort)
                {
                    loaded.TransferPort = AppSettings.DefaultTransferPort;
                    needsMigration = true;
                }

                _current = loaded;
                _logger.LogInformation("已加载设置: {Path}", SettingsFilePath);
                result = true;
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // 文件缺失/损坏/无权限：回退默认设置，避免启动失败
                _logger.LogWarning(ex, "读取设置失败，使用默认设置: {Path}", SettingsFilePath);
                _current = new AppSettings();
                result = false;
            }
        }

        // Lock 不可重入，落盘必须在锁外做
        if (needsMigration)
        {
            _logger.LogInformation("传输端口已由旧默认 {Old} 迁移为 {New}", AppSettings.LegacyDefaultTransferPort, AppSettings.DefaultTransferPort);
            Save();
        }

        return result;
    }

    /// <inheritdoc />
    public void Update(Action<AppSettings> mutate)
    {
        ArgumentNullException.ThrowIfNull(mutate);

        lock (_gate)
        {
            mutate(_current);
            _current.Normalize();
        }

        Save();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public void Save()
    {
        AppSettings snapshot;
        lock (_gate)
        {
            snapshot = _current.Clone();
        }

        try
        {
            var directory = Path.GetDirectoryName(SettingsFilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var json = JsonSerializer.Serialize(snapshot, SourceGenerationContext.Default.AppSettings);
            var tempPath = SettingsFilePath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, SettingsFilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            _logger.LogError(ex, "保存设置失败: {Path}", SettingsFilePath);
        }
    }
}
