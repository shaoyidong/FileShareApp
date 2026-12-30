using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using FileShare.Presentation.Services;
using MsBox.Avalonia;
using MsBox.Avalonia.Enums;

namespace FileShare.Desktop.Services;

/// <summary>
/// Avalonia 消息框实现：使用 MsBox.Avalonia。
/// 桌面端使用系统标准按钮文案（确认 / 取消、是 / 否），自定义按钮文案仅在移动端生效。
/// </summary>
public sealed class AvaloniaMessageBoxService : IMessageBoxService
{
    private readonly IClassicDesktopStyleApplicationLifetime _appLifetime;

    public AvaloniaMessageBoxService(IClassicDesktopStyleApplicationLifetime appLifetime)
    {
        _appLifetime = appLifetime;
    }

    /// <inheritdoc/>
    public async Task ShowMessageAsync(
        string title,
        string message,
        MessageBoxIcon icon = MessageBoxIcon.Information,
        string? acceptText = null)
    {
        var owner = _appLifetime.MainWindow;
        var box = MessageBoxManager.GetMessageBoxStandard(title, message, ButtonEnum.Ok, MapIcon(icon));
        if (owner == null)
        {
            await box.ShowWindowAsync();
        }
        else
        {
            await box.ShowWindowDialogAsync(owner);
        }
    }

    /// <inheritdoc/>
    public async Task<bool> ShowConfirmationAsync(
        string title,
        string message,
        MessageBoxIcon icon = MessageBoxIcon.Question,
        string? acceptText = null,
        string? cancelText = null)
    {
        var owner = _appLifetime.MainWindow;
        var box = MessageBoxManager.GetMessageBoxStandard(title, message, ButtonEnum.YesNo, MapIcon(icon));
        var result = owner == null ? await box.ShowWindowAsync() : await box.ShowWindowDialogAsync(owner);
        return result == ButtonResult.Yes;
    }

    private static Icon MapIcon(MessageBoxIcon icon) => icon switch
    {
        MessageBoxIcon.None => Icon.None,
        MessageBoxIcon.Warning => Icon.Warning,
        MessageBoxIcon.Error => Icon.Error,
        MessageBoxIcon.Question => Icon.Question,
        _ => Icon.Info
    };
}