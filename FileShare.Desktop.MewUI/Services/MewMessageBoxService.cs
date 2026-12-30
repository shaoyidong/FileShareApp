using System;
using System.Threading.Tasks;
using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using FileShare.Presentation.Services;

namespace FileShare.Desktop.MewUI.Services;

/// <summary>
/// MewUI 消息框实现：使用 MewUI 自带的 MessageBox。
/// 桌面端使用系统标准按钮文案，自定义按钮文案仅在移动端生效。
/// </summary>
public sealed class MewMessageBoxService : IMessageBoxService
{
    private readonly IAppHost _appHost;

    public MewMessageBoxService(IAppHost appHost)
    {
        _appHost = appHost;
    }

    public async Task ShowMessageAsync(
        string title,
        string message,
        MessageBoxIcon icon = MessageBoxIcon.Information,
        string? acceptText = null)
    {
        try
        {
            await MessageBox.NotifyAsync(message, MapIcon(icon), title, _appHost.MainWindow).ConfigureAwait(true);
        }
        catch (Exception)
        {
            // 提示框关闭 / 宿主退出时忽略异常
        }
    }

    public async Task<bool> ShowConfirmationAsync(
        string title,
        string message,
        MessageBoxIcon icon = MessageBoxIcon.Question,
        string? acceptText = null,
        string? cancelText = null)
    {
        try
        {
            return await MessageBox.AskYesNoAsync(message, MapIcon(icon), title, _appHost.MainWindow).ConfigureAwait(true);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static PromptIconKind MapIcon(MessageBoxIcon icon) => icon switch
    {
        MessageBoxIcon.None => PromptIconKind.None,
        MessageBoxIcon.Warning => PromptIconKind.Warning,
        MessageBoxIcon.Error => PromptIconKind.Error,
        MessageBoxIcon.Question => PromptIconKind.Question,
        _ => PromptIconKind.Info
    };
}