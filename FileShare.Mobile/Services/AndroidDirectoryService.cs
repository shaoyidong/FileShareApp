using FileShare.Core.Services;
using System.IO;

namespace FileShare.Mobile.Services;

#if ANDROID
using Android.OS;
using Environment = Android.OS.Environment;

/// <summary>
/// Android 保存目录解析：不申请「所有文件访问权限」（<c>MANAGE_EXTERNAL_STORAGE</c>），
/// 与官方 LocalSend 权限策略对齐，统一返回应用专属外部目录作为暂存区；
/// 接收完成后由 <see cref="AndroidReceivedFileDatabaseService"/> 通过
/// <see cref="AndroidMediaStorePublisher"/> 发布到公共分类目录。
/// </summary>
public class AndroidDirectoryService : IPlatformDirectoryService
{
    public string GetDownloadsDirectory() => GetStagingDirectory(Environment.DirectoryDownloads, "Download");

    public string GetPicturesDirectory() => GetStagingDirectory(Environment.DirectoryPictures, "Pictures");

    public string GetVideosDirectory() => GetStagingDirectory(Environment.DirectoryMovies, "Movies");

    public string GetMusicDirectory() => GetStagingDirectory(Environment.DirectoryMusic, "Music");

    public string GetDocumentsDirectory() => GetStagingDirectory(Environment.DirectoryDocuments, "Documents");

    /// <summary>应用专属外部暂存目录；无需任何存储权限且始终可读写。</summary>
    private static string GetStagingDirectory(string? directoryType, string fallbackName)
    {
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
}
#endif