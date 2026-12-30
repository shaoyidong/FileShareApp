namespace FileShare.Presentation.Helpers;

/// <summary>
/// 托盘运行环境探测：三端桌面实现共用同一套 Linux 无桌面面板判定，避免逻辑漂移。
/// </summary>
public static class TrayEnvironment
{
    /// <summary>
    /// Linux 上「创建出 TrayIcon 对象」不代表托盘真的可用：WSL、无桌面面板的极简环境里
    /// 图标对象可以创建成功，但 StatusNotifierWatcher 不存在，图标永远不会显示。
    /// 因此没有 <c>XDG_CURRENT_DESKTOP</c> 时保守视为托盘不可用，宁可关闭窗口时真正退出。
    /// </summary>
    public static bool IsTrayHostLikelyPresent()
    {
        if (!OperatingSystem.IsLinux())
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP"));
    }
}