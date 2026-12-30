namespace FileShare.Presentation.Helpers;

/// <summary>
/// 官方内置主题模式（跟随系统 / 浅色 / 深色）的字符串规范化，与具体 UI 框架无关。
/// </summary>
public static class DesktopThemeModes
{
    public const string SystemMode = "System";
    public const string LightMode = "Light";
    public const string DarkMode = "Dark";

    public static string Normalize(string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode))
        {
            return SystemMode;
        }

        return mode.Trim().ToLowerInvariant() switch
        {
            "light" => LightMode,
            "dark" => DarkMode,
            _ => SystemMode
        };
    }
}