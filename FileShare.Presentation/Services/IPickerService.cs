using System.Collections.Generic;
using System.Threading.Tasks;

namespace FileShare.Presentation.Services;

/// <summary>
/// 文件 / 文件夹选择器抽象：返回本地路径，取消时返回空列表 / null。
/// 桌面端直接由系统文件对话框实现；移动端在此基础上再扩展图片 / 视频选择。
/// </summary>
public interface IPickerService
{
    /// <summary>打开文件选择对话框；取消时返回空列表。</summary>
    Task<IReadOnlyList<string>> OpenFilePickerAsync(string title, bool allowMultiple = true);

    /// <summary>打开文件夹选择对话框；取消时返回 null。</summary>
    Task<string?> OpenFolderPickerAsync(string title);
}