namespace FileShare.Presentation.Helpers;

/// <summary>
/// 页面名称常量（对应桌面端主窗口的页面切换）。
/// </summary>
public static class NavigationPages
{
    /// <summary>主窗口承载页面切换的区域名（Avalonia 版 Region 导航使用）。</summary>
    public const string MainRegion = "MainRegion";

    /// <summary>主界面（设备 / 发送）。</summary>
    public const string Main = "Main";

    /// <summary>历史记录页。</summary>
    public const string History = "History";

    /// <summary>设置页。</summary>
    public const string Settings = "Settings";
}