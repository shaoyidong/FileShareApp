namespace FileShare.Mobile.Helpers;

/// <summary>
/// 主题偏好（跟随系统 / 浅色 / 深色），保存在本地首选项中。
/// </summary>
public static class ThemeHelper
{
    private const string ThemePreferenceKey = "app_theme";

    public static AppTheme Current
    {
        get => (AppTheme)Preferences.Default.Get(ThemePreferenceKey, (int)AppTheme.Unspecified);
        set
        {
            Preferences.Default.Set(ThemePreferenceKey, (int)value);
            Apply();
        }
    }

    public static void Apply()
    {
        if (Application.Current is { } app)
        {
            app.UserAppTheme = Current;
        }
    }

    public static string GetDisplayName(AppTheme theme) => theme switch
    {
        AppTheme.Light => "浅色",
        AppTheme.Dark => "深色",
        _ => "跟随系统"
    };
}
