namespace FileShare.Presentation.Abstractions;

/// <summary>
/// 桌面应用宿主的最小抽象：共享视图模型只需判断主窗口是否存在、是否处于后台 / 非激活，
/// 不依赖 Avalonia 或 MewUI 的窗口类型。
/// </summary>
public interface IDesktopAppHost
{
    /// <summary>主窗口是否已创建。</summary>
    bool HasMainWindow { get; }

    /// <summary>主窗口当前是否非激活（仅用于完成通知判断，与是否退到后台不同）。</summary>
    bool IsMainWindowInactive { get; }

    /// <summary>主窗口是否真正处于后台（隐藏到托盘或最小化）。</summary>
    bool IsMainWindowBackground { get; }

    /// <summary>把主窗口唤到前台（通知点击、托盘恢复共用）。</summary>
    void ActivateMainWindow();
}