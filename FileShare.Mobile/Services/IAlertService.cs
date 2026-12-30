using FileShare.Presentation.Services;

namespace FileShare.Mobile.Services
{
    /// <summary>
    /// 移动端提示能力：继承共享的消息框契约（单按钮提示 / 双按钮确认），
    /// 并扩展 Toast、Snackbar、操作面板与文本输入框。
    /// </summary>
    public interface IAlertService : IMessageBoxService
    {
        Task DisplayToastAsync(string message, double textSize = 14);

        Task DisplaySnackbarAsync(string message, Action? action = null,
        string actionButtonText = "OK",
        TimeSpan? duration = null);

        Task<string> DisplayActionSheetAsync(string title, string cancel, string? destruction, params string[] buttons);

        /// <summary>弹出文本输入框（取消时返回 null）。</summary>
        Task<string?> DisplayPromptAsync(
            string title,
            string message,
            string accept = "OK",
            string cancel = "取消",
            string? placeholder = null,
            int maxLength = -1,
            Keyboard? keyboard = null);
    }
}