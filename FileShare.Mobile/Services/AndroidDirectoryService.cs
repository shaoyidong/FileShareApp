using FileShare.Core.Services;
using System.IO;

namespace FileShare.Mobile.Services;

#if ANDROID
using Environment = Android.OS.Environment;

/// <summary>
/// Android 保存目录解析。
/// <para>
/// Android 11+ 的 Scoped Storage 禁止普通应用直接写公共 Pictures/Movies/Downloads 等目录
/// （运行时 READ/WRITE_EXTERNAL_STORAGE 权限不再授予该能力）；只有获得「所有文件访问权限」
/// （<c>MANAGE_EXTERNAL_STORAGE</c>）才能直写公共目录。
/// 未获授权时回退到应用专属外部目录（<c>Android/data/&lt;包名&gt;/files/...</c>），该目录无需任何权限且始终可写。
/// </para>
/// </summary>
public class AndroidDirectoryService : IPlatformDirectoryService
{
    public string GetDownloadsDirectory() => GetDirectory(Environment.DirectoryDownloads, "Download");

    public string GetPicturesDirectory() => GetDirectory(Environment.DirectoryPictures, "Pictures");

    public string GetVideosDirectory() => GetDirectory(Environment.DirectoryMovies, "Movies");

    public string GetMusicDirectory() => GetDirectory(Environment.DirectoryMusic, "Music");

    public string GetDocumentsDirectory() => GetDirectory(Environment.DirectoryDocuments, "Documents");

    private static string GetDirectory(string? directoryType, string fallbackName)
    {
        if (CanUsePublicStorage() && !string.IsNullOrEmpty(directoryType))
        {
            var publicPath = Environment.GetExternalStoragePublicDirectory(directoryType)?.AbsolutePath;
            if (!string.IsNullOrWhiteSpace(publicPath))
            {
                return publicPath;
            }
        }

        var context = Android.App.Application.Context;
        var appExternalPath = directoryType is null ? null : context.GetExternalFilesDir(directoryType)?.AbsolutePath;
        if (!string.IsNullOrWhiteSpace(appExternalPath))
        {
            return appExternalPath;
        }

        var filesDir = context.FilesDir?.AbsolutePath;
        return !string.IsNullOrWhiteSpace(filesDir)
            ? Path.Combine(filesDir, fallbackName)
            : Path.Combine(Path.GetTempPath(), fallbackName);
    }

    /// <summary>
    /// 是否可直接写公共外部存储目录。Android 11+ 仅「所有文件访问权限」可用；
    /// 更低版本也保守回退到应用专属目录，避免依赖未申请的运行时存储权限。
    /// </summary>
    private static bool CanUsePublicStorage() => AllFilesAccessRequest.IsGranted();
}
#endif
