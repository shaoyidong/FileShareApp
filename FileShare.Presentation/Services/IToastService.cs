namespace FileShare.Presentation.Services;

/// <summary>
/// 应用内 Toast / 通知能力（桌面 Avalonia、MewUI 与移动端共用的最小通知契约）。
/// </summary>
public interface IToastService
{
    /// <summary>弹出一条通知；<paramref name="onClick"/> 为点击通知时执行的动作，<paramref name="hint"/> 为补充提示。</summary>
    void Show(string title, string message, Action? onClick = null, string? hint = null);
}