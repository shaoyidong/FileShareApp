using Avalonia.Controls;

namespace FileShare.Desktop.Services;

/// <summary>
/// Avalonia 桌面端托盘契约：在共享 <see cref="FileShare.Presentation.Services.ITrayService"/>
/// 基础上只增加 Avalonia 专属的窗口绑定入口。
/// </summary>
public interface ITrayService : FileShare.Presentation.Services.ITrayService
{
    /// <summary>把托盘图标挂到窗口上（每个窗口只需调用一次）。</summary>
    void Attach(Window window);
}