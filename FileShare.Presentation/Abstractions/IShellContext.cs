namespace FileShare.Presentation.Abstractions;

/// <summary>
/// 主界面外壳能力：子视图模型借此更新状态栏文本、激活主窗口。
/// 状态栏能力来自共享的 <see cref="IShellStatusContext"/>（与移动端一致）。
/// </summary>
public interface IShellContext : IShellStatusContext
{
    /// <summary>把主窗口唤到前台（通知卡片点击、托盘恢复共用）。</summary>
    void ActivateMainWindow();
}