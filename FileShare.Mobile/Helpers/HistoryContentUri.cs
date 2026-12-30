using System;

namespace FileShare.Mobile.Helpers;

/// <summary>
/// 移动端历史记录的 content URI 判断：MediaStore 公共目录文件只存在于移动端，
/// 不放在共享的 <see cref="Presentation.ViewModels.HistoryItemViewModel"/> 中。
/// </summary>
internal static class HistoryContentUri
{
    public static bool IsContentUri(string? filePath) =>
        !string.IsNullOrWhiteSpace(filePath)
        && filePath.StartsWith("content://", StringComparison.OrdinalIgnoreCase);
}