namespace FileShare.Presentation.Services;

/// <summary>
/// 系统托盘公共契约：常驻图标 + 显示/隐藏主窗口/退出。各端框架专属能力
/// （例如 Avalonia 的窗口 Attach）由平台端接口扩展。
/// </summary>
public interface ITrayService : IDisposable
{
    /// <summary>托盘是否可用（图标创建成功且运行环境支持）。</summary>
    bool IsAvailable { get; }

    /// <summary>显示或隐藏托盘图标。</summary>
    void SetVisible(bool visible);

    /// <summary>从托盘恢复主窗口。</summary>
    void ShowMainWindow();

    /// <summary>隐藏主窗口到托盘。</summary>
    void HideMainWindow();

    /// <summary>是否正在退出（用于让主窗口正确响应关闭）。</summary>
    bool IsExiting { get; set; }

    /// <summary>退出应用。</summary>
    void Exit();
}