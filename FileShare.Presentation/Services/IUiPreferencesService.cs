using FileShare.Presentation.Models;

namespace FileShare.Presentation.Services;

/// <summary>
/// 桌面端 UI 偏好存取。
/// </summary>
public interface IUiPreferencesService
{
    /// <summary>当前偏好。</summary>
    DesktopUiPreferences Current { get; }

    /// <summary>更新皮肤/主题 id 并立即保存（兼容旧配置保留）。</summary>
    void SetSkinId(string skinId);

    /// <summary>更新官方内置主题模式（System / Light / Dark）并立即保存。</summary>
    void SetThemeMode(string themeMode);

    /// <summary>按 BCP-47 code 更新语言并立即保存。</summary>
    void SetLanguage(string languageCode);

    /// <summary>更新托盘偏好并立即保存。</summary>
    void SetTrayPreferences(bool minimizeToTray, bool closeToTray);
}

