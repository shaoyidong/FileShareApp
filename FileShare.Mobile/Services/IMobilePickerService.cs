using System.Collections.Generic;
using System.Threading.Tasks;
using FileShare.Presentation.Services;

namespace FileShare.Mobile.Services;

/// <summary>
/// 移动端选择器：在公共 <see cref="IPickerService"/> 基础上扩展相册照片 / 视频选择网格。
/// </summary>
public interface IMobilePickerService : IPickerService
{
    /// <summary>打开系统相册多选网格选择照片；取消时返回空列表。</summary>
    Task<IReadOnlyList<string>> PickPhotosAsync();

    /// <summary>打开系统相册多选网格选择视频；取消时返回空列表。</summary>
    Task<IReadOnlyList<string>> PickVideosAsync();
}