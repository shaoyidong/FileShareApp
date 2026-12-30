using System;
using System.Threading.Tasks;
using FileShare.Presentation.Services;
using Microsoft.Maui.ApplicationModel.DataTransfer;

namespace FileShare.Mobile.Services;

/// <summary>
/// MAUI 系统剪贴板服务：移动端只读取文本内容（文件 / 图片由发送入口单独处理）。
/// </summary>
public sealed class MauiClipboardService : IClipboardService
{
    public async Task<bool> SetTextAsync(string text)
    {
        try
        {
            await Clipboard.Default.SetTextAsync(text).ConfigureAwait(false);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public async Task<ClipboardContent?> ReadAsync()
    {
        try
        {
            var text = await Clipboard.Default.GetTextAsync().ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(text)
                ? ClipboardContent.Empty
                : new ClipboardContent(ClipboardContentKind.Text, Array.Empty<string>(), text, null);
        }
        catch (Exception)
        {
            return null;
        }
    }
}