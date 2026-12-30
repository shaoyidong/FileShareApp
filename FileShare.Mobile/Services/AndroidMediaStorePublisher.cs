#if ANDROID
using Android.Content;
using Android.OS;
using Android.Provider;
using Android.Webkit;
using FileShare.Core.Common;
using System.IO;
using System.Runtime.Versioning;
using System.Text;

using Environment = Android.OS.Environment;
using OperationCanceledException = System.OperationCanceledException;

namespace FileShare.Mobile.Services;

/// <summary>
/// Android 专属的接收文件发布器：把应用专属暂存目录里已校验完成的文件，
/// 不申请存储权限，通过 MediaStore 写入公共分类目录（不建 FileShare 子目录）：
/// 图片 → <c>Pictures</c>，视频 → <c>Movies</c>，音频 → <c>Music</c>，
/// 文档 → <c>Documents</c>，其它 → <c>Download</c>。
/// </summary>
internal static class AndroidMediaStorePublisher
{
    private const string LogTag = "FileShareReceive";

    public static async Task<PublishedFile?> PublishAsync(
        string stagedFilePath,
        string? relativeDirectory,
        string fileName,
        CancellationToken cancellationToken = default)
    {
        // Android 10 以下没有 MediaStore 公共集合的无权限写入能力，继续留在应用专属目录。
        if (!OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            var directory = Path.GetDirectoryName(stagedFilePath) ?? string.Empty;
            return new PublishedFile(stagedFilePath, directory, Path.GetFileName(stagedFilePath));
        }

        try
        {
            return await PublishToMediaStoreAsync(stagedFilePath, relativeDirectory, fileName, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Android.Util.Log.Error(LogTag, $"Publish failed: {ex}");
            return null;
        }
    }

    /// <summary>
    /// 根据暂存目录相对分类根目录的路径，还原文件夹传输时的相对子目录；
    /// 普通单文件（暂存目录就是分类根目录）返回 <c>null</c>。
    /// </summary>
    public static string? ResolveRelativeDirectory(string? saveDirectory, IEnumerable<string> stagingRoots)
    {
        if (string.IsNullOrWhiteSpace(saveDirectory))
        {
            return null;
        }

        var normalizedSave = NormalizeDirectory(saveDirectory);
        foreach (var root in stagingRoots)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            var normalizedRoot = NormalizeDirectory(root);
            if (string.Equals(normalizedSave, normalizedRoot, StringComparison.Ordinal))
            {
                return null;
            }

            if (normalizedSave.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                return normalizedSave[(normalizedRoot.Length + 1)..].Replace('\\', '/');
            }
        }

        return null;
    }

    private static string NormalizeDirectory(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    [SupportedOSPlatform("android29.0")]
    private static async Task<PublishedFile?> PublishToMediaStoreAsync(
        string stagedFilePath,
        string? relativeDirectory,
        string fileName,
        CancellationToken cancellationToken)
    {
        var resolver = Android.App.Application.Context.ContentResolver;
        if (resolver is null)
        {
            return null;
        }

        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        var mimeType = MimeTypeMap.Singleton?.GetMimeTypeFromExtension(extension.TrimStart('.'));
        var primary = ResolvePrimaryDestination(extension, mimeType);
        var destinations = new List<(Android.Net.Uri Collection, string RootDirectory, string MimeType)>
        {
            primary
        };
        if (!string.Equals(primary.RootDirectory, Environment.DirectoryDownloads, StringComparison.Ordinal))
        {
            // 图片/视频/音频集合对 MIME 有要求，格式特殊被拒绝时退回 Download，避免接收失败
            destinations.Add((MediaStore.Downloads.ExternalContentUri!, Environment.DirectoryDownloads ?? "Download", mimeType ?? "application/octet-stream"));
        }

        Exception? lastError = null;
        foreach (var (collection, rootDirectory, mimeType2) in destinations)
        {
            try
            {
                var relativePath = BuildRelativePath(rootDirectory, relativeDirectory);
                var displayName = ResolveUniqueDisplayName(resolver, collection, relativePath, fileName);
                var uri = await InsertAndWriteAsync(resolver, collection, relativePath, displayName,
                    mimeType2, stagedFilePath, cancellationToken).ConfigureAwait(false);

                try
                {
                    if (File.Exists(stagedFilePath))
                    {
                        File.Delete(stagedFilePath);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Android.Util.Log.Warn(LogTag, $"Delete staged file failed: {ex.Message}");
                }

                var publicRoot = Environment.ExternalStorageDirectory?.AbsolutePath ?? "/storage/emulated/0";
                var publicDirectory = Path.Combine(publicRoot, relativePath.Replace('/', Path.DirectorySeparatorChar).TrimEnd(Path.DirectorySeparatorChar));
                Android.Util.Log.Info(LogTag, $"Published {fileName} -> {uri} ({relativePath}{displayName})");
                return new PublishedFile(uri.ToString()!, publicDirectory, displayName);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastError = ex;
                Android.Util.Log.Warn(LogTag, $"Insert into {collection} failed: {ex.Message}");
            }
        }

        if (lastError is not null)
        {
            Android.Util.Log.Error(LogTag, $"Publish failed: {lastError}");
        }

        return null;
    }

    [SupportedOSPlatform("android29.0")]
    private static (Android.Net.Uri Collection, string RootDirectory, string MimeType) ResolvePrimaryDestination(
        string extension,
        string? mimeType)
    {
        if (FileTypeHelper.IsImageFile(extension) && mimeType is not null && mimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            return (MediaStore.Images.Media.ExternalContentUri!, Environment.DirectoryPictures ?? "Pictures", mimeType);
        }

        if (FileTypeHelper.IsVideoFile(extension) && mimeType is not null && mimeType.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
        {
            return (MediaStore.Video.Media.ExternalContentUri!, Environment.DirectoryMovies ?? "Movies", mimeType);
        }

        if (FileTypeHelper.IsAudioFile(extension) && mimeType is not null && mimeType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
        {
            return (MediaStore.Audio.Media.ExternalContentUri!, Environment.DirectoryMusic ?? "Music", mimeType);
        }

        if (FileTypeHelper.IsDocumentFile(extension))
        {
            // MediaStore.Files 支持无存储权限写入公共 Documents 目录（文本、PDF、Office 文档等）
            return (MediaStore.Files.GetContentUri("external")!, Environment.DirectoryDocuments ?? "Documents", mimeType ?? "application/octet-stream");
        }

        return (MediaStore.Downloads.ExternalContentUri!, Environment.DirectoryDownloads ?? "Download", mimeType ?? "application/octet-stream");
    }

    private static string BuildRelativePath(string rootDirectory, string? relativeDirectory)
    {
        var builder = new StringBuilder(rootDirectory);
        builder.Append('/');

        if (!string.IsNullOrWhiteSpace(relativeDirectory))
        {
            foreach (var rawSegment in relativeDirectory.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                var segment = FileNameHelper.SanitizeFileName(rawSegment, "folder");
                if (string.IsNullOrWhiteSpace(segment) || segment is "." or "..")
                {
                    continue;
                }

                builder.Append(segment).Append('/');
            }
        }

        return builder.ToString();
    }

    [SupportedOSPlatform("android29.0")]
    private static string ResolveUniqueDisplayName(
        ContentResolver resolver,
        Android.Net.Uri collection,
        string relativePath,
        string fileName)
    {
        if (!IsDisplayNameTaken(resolver, collection, relativePath, fileName))
        {
            return fileName;
        }

        var extension = Path.GetExtension(fileName);
        var stem = Path.GetFileNameWithoutExtension(fileName);
        for (var index = 1; index < 10000; index++)
        {
            var candidate = $"{stem} ({index}){extension}";
            if (!IsDisplayNameTaken(resolver, collection, relativePath, candidate))
            {
                return candidate;
            }
        }

        return $"{stem} ({DateTime.Now:HHmmssfff}){extension}";
    }

    [SupportedOSPlatform("android29.0")]
    private static bool IsDisplayNameTaken(
        ContentResolver resolver,
        Android.Net.Uri collection,
        string relativePath,
        string displayName)
    {
        try
        {
            var selection = $"{MediaStore.IMediaColumns.RelativePath}=? AND {MediaStore.IMediaColumns.DisplayName}=?";
#pragma warning disable CA1861 // 不要将常量数组作为参数
            using var cursor = resolver.Query(
                collection,
                new[] { "_id" },
                selection,
                new[] { relativePath, displayName },
                null);
#pragma warning restore CA1861 // 不要将常量数组作为参数
            return cursor is not null && cursor.Count > 0;
        }
        catch (Exception ex)
        {
            // 查询失败不阻塞写入，交给 MediaStore 处理
            Android.Util.Log.Warn(LogTag, $"Query duplicate name failed: {ex.Message}");
            return false;
        }
    }

    [SupportedOSPlatform("android29.0")]
    private static async Task<Android.Net.Uri> InsertAndWriteAsync(
        ContentResolver resolver,
        Android.Net.Uri collection,
        string relativePath,
        string displayName,
        string mimeType,
        string stagedFilePath,
        CancellationToken cancellationToken)
    {
        var values = new ContentValues();
        values.Put(MediaStore.IMediaColumns.DisplayName, displayName);
        values.Put(MediaStore.IMediaColumns.MimeType, mimeType);
        values.Put(MediaStore.IMediaColumns.RelativePath, relativePath);
        values.Put(MediaStore.IMediaColumns.IsPending, 1);

        var uri = resolver.Insert(collection, values)
                  ?? throw new IOException($"MediaStore insert returned null: {collection}");
        try
        {
            using var output = resolver.OpenOutputStream(uri)
                               ?? throw new IOException($"OpenOutputStream returned null: {uri}");
            using var input = new FileStream(stagedFilePath, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.Read, 81920, useAsync: true);
            await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
            await output.FlushAsync(cancellationToken).ConfigureAwait(false);

            var doneValues = new ContentValues();
            doneValues.Put(MediaStore.IMediaColumns.IsPending, 0);
            resolver.Update(uri, doneValues, null, null);
            return uri;
        }
        catch
        {
            try
            {
                resolver.Delete(uri, null, null);
            }
            catch (Exception deleteEx)
            {
                Android.Util.Log.Warn(LogTag, $"Delete broken MediaStore entry failed: {deleteEx.Message}");
            }

            throw;
        }
    }
}

/// <summary>Android 发布后的最终位置信息。</summary>
internal sealed record PublishedFile(string FilePath, string SavePath, string FileName);
#endif