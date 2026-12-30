using Android.Content;
using Android.Provider;
using FileShare.Core.Common;

namespace FileShare.Mobile.Platforms.Android;

/// <summary>
/// 把发送历史中「相册/媒体库选择后落到应用缓存」的文件反查回公共媒体库路径。
/// 仅用于历史文件信息展示，不影响实际发送与打开文件。
/// </summary>
internal static class AndroidMediaStorePathResolver
{
    private const string PrimaryStorageRoot = "/storage/emulated/0";

    /// <summary>
    /// 按媒体库 <c>_id</c>（MediaPicker 缓存文件名去掉扩展名）精确查询公共媒体路径。
    /// 即便多个目录存在同名同大小文件也能得到准确来源；无权限或无结果时返回 null。
    /// </summary>
    public static string? TryResolvePublicPathById(string? mediaId, bool videos)
    {
        if (string.IsNullOrWhiteSpace(mediaId) || !long.TryParse(mediaId, out _) || !OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            return null;
        }

        var collection = videos
            ? MediaStore.Video.Media.ExternalContentUri
            : MediaStore.Images.Media.ExternalContentUri;
        if (collection is null)
        {
            return null;
        }

        try
        {
            var context = global::Android.App.Application.Context;
            var projection = new[]
            {
                MediaStore.IMediaColumns.DisplayName!,
                MediaStore.IMediaColumns.RelativePath!
            };
            using var cursor = context.ContentResolver?.Query(
                collection,
                projection,
                "_id=?",
                new[] { mediaId },
                null);
            if (cursor is null || !cursor.MoveToFirst())
            {
                return null;
            }

            var displayName = cursor.GetString(0);
            var relativePath = cursor.GetString(1);
            if (string.IsNullOrEmpty(displayName) || string.IsNullOrEmpty(relativePath))
            {
                return null;
            }

            return $"{PrimaryStorageRoot}/{relativePath.Trim('/')}/{displayName}";
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// 按文件名（优先再加大小匹配）在 MediaStore 中查找公共路径。
    /// 找不到、无权限或异常时返回 null，由调用方回退到原路径。
    /// </summary>
    public static string? TryResolvePublicPath(string fileName, long fileSize)
    {
        if (string.IsNullOrWhiteSpace(fileName) || !OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            return null;
        }

        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        var collection = FileTypeHelper.IsVideoFile(extension)
            ? MediaStore.Video.Media.ExternalContentUri!
            : FileTypeHelper.IsImageFile(extension)
                ? MediaStore.Images.Media.ExternalContentUri!
                : MediaStore.Files.GetContentUri("external")!;

        try
        {
            var context = global::Android.App.Application.Context;
            var projection = new[]
            {
                MediaStore.IMediaColumns.DisplayName!,
                MediaStore.IMediaColumns.RelativePath!,
                MediaStore.IMediaColumns.Size!
            };
            using var cursor = context.ContentResolver?.Query(
                collection,
                projection,
                $"{MediaStore.IMediaColumns.DisplayName}=?",
                new[] { fileName },
                null);
            if (cursor is null)
            {
                return null;
            }

            string? exactMatch = null;
            while (cursor.MoveToNext())
            {
                var displayName = cursor.GetString(0);
                var relativePath = cursor.GetString(1);
                var size = cursor.GetLong(2);
                if (string.IsNullOrEmpty(displayName) || string.IsNullOrEmpty(relativePath) || size != fileSize)
                {
                    continue;
                }

                var publicPath = $"{PrimaryStorageRoot}/{relativePath.Trim('/')}/{displayName}";
                if (exactMatch is null)
                {
                    exactMatch = publicPath;
                }
                else if (!string.Equals(exactMatch, publicPath, StringComparison.Ordinal))
                {
                    // 同名同大小文件可能同时存在于 Documents、Download 等多个目录，无法判定原文件时宁可不猜
                    return null;
                }
            }

            return exactMatch;
        }
        catch (Exception)
        {
            return null;
        }
    }
}