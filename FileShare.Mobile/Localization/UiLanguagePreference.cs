using System.Text.Json;

namespace FileShare.Mobile.Localization;

/// <summary>
/// 界面语言偏好。语言只影响 UI，属于移动端本地偏好，
/// 不放进 Core 的 AppSettings（与桌面端 DesktopUiPreferences 的分层一致）。
/// </summary>
public static class UiLanguagePreference
{
    private const string PreferenceKey = "ui.language";
    private const string DefaultLanguageCode = "zh-CN";

    /// <summary>读取界面语言代码；旧版本把语言存在 settings.json 里，首次读取时迁移一次。</summary>
    public static string Get()
    {
        var code = Preferences.Default.Get(PreferenceKey, string.Empty);
        if (!string.IsNullOrWhiteSpace(code))
        {
            return code;
        }

        code = ReadLegacyLanguageCode() ?? DefaultLanguageCode;
        Preferences.Default.Set(PreferenceKey, code);
        return code;
    }

    /// <summary>保存界面语言代码。</summary>
    public static void Set(string languageCode) => Preferences.Default.Set(PreferenceKey, languageCode);

    /// <summary>兼容旧配置：从已废弃的 settings.json 中读出 LanguageCode 字段。</summary>
    private static string? ReadLegacyLanguageCode()
    {
        try
        {
            var path = Path.Combine(FileSystem.AppDataDirectory, "settings.json");
            if (!File.Exists(path))
            {
                return null;
            }

            using var document = JsonDocument.Parse(File.ReadAllText(path));
            return document.RootElement.TryGetProperty("LanguageCode", out var value)
                   && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
