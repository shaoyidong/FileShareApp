using System;

namespace FileShare.Desktop.MewUI.Services;

/// <summary>
/// 主窗口页面导航（主界面 / 历史 / 设置）：单窗口内切换当前页面。
/// </summary>
public interface INavigationService
{
    /// <summary>当前激活的页面（<see cref="NavigationPages"/> 常量）。</summary>
    string CurrentPage { get; }

    /// <summary>是否停留在设置页。</summary>
    bool IsSettingsActive { get; }

    /// <summary>回到主界面。</summary>
    void ShowMain();

    /// <summary>打开历史记录页。</summary>
    void ShowHistory();

    /// <summary>打开设置页。</summary>
    void ShowSettings();

    /// <summary>通知视图重建（语言切换后重新求值界面文案）。</summary>
    void RefreshViews();
}