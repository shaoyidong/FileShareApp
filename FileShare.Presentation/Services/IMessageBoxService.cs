using System.Threading.Tasks;

namespace FileShare.Presentation.Services;

/// <summary>
/// 跨平台消息框图标类型；各端映射到各自平台的图标样式（不支持图标的平台忽略）。
/// </summary>
public enum MessageBoxIcon
{
    /// <summary>不显示图标。</summary>
    None = 0,

    /// <summary>信息提示。</summary>
    Information,

    /// <summary>警告。</summary>
    Warning,

    /// <summary>错误。</summary>
    Error,

    /// <summary>询问 / 确认。</summary>
    Question
}

/// <summary>
/// 消息框抽象：单按钮消息提示与双按钮确认框。
/// <para>
/// 参数参考经典 <c>MessageBox.Show(title, message, icon, buttons)</c> 的思路：
/// 标题、内容、图标与按钮文案统一由共享层描述，各端映射到自己的原生实现：
/// Avalonia 使用 MsBox，MewUI 使用 <c>MessageBox</c>，移动端使用 MAUI <c>DisplayAlert</c>。
/// </para>
/// </summary>
public interface IMessageBoxService
{
    /// <summary>
    /// 显示只有一个确认按钮的消息框（信息 / 警告 / 错误提示）。
    /// 只用于告知，不返回结果。
    /// </summary>
    /// <param name="title">标题。</param>
    /// <param name="message">消息内容。</param>
    /// <param name="icon">图标类型。</param>
    /// <param name="acceptText">确认按钮文案；为空时使用各端默认文案。</param>
    Task ShowMessageAsync(
        string title,
        string message,
        MessageBoxIcon icon = MessageBoxIcon.Information,
        string? acceptText = null);

    /// <summary>
    /// 显示带确认 / 取消两个按钮的确认框。
    /// </summary>
    /// <param name="title">标题。</param>
    /// <param name="message">消息内容。</param>
    /// <param name="icon">图标类型。</param>
    /// <param name="acceptText">确认按钮文案；为空时使用各端默认文案（移动端为「确定」）。</param>
    /// <param name="cancelText">取消按钮文案；为空时使用各端默认文案（移动端为「取消」）。</param>
    /// <returns>用户点击确认按钮返回 <c>true</c>，点击取消或关闭返回 <c>false</c>。</returns>
    Task<bool> ShowConfirmationAsync(
        string title,
        string message,
        MessageBoxIcon icon = MessageBoxIcon.Question,
        string? acceptText = null,
        string? cancelText = null);
}