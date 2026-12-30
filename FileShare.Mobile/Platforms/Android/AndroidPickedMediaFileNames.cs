#if ANDROID
using Android.Content;
using Android.Provider;
using FileShare.Core.Common;
using System;
using System.Collections.Generic;
using System.IO;

#pragma warning disable IDE0130 // 命名空间与文件夹结构不匹配
namespace FileShare.Mobile.Services;
#pragma warning restore IDE0130 // 命名空间与文件夹结构不匹配

/// <summary>
/// 记录系统 Photo Picker 返回的原始 content URI，并把 <c>MediaPicker</c> 缓存的
/// 「媒体 ID 文件名」还原成手机相册里的真实文件名。
/// </summary>
internal static class AndroidPickedMediaFileNames
{
    private static readonly Lock Gate = new();
    private static List<Android.Net.Uri> _pickedUris = new();

    /// <summary>发起一次新的媒体选择前清空上一次的结果。</summary>
    public static void Reset()
    {
        lock (Gate)
        {
            _pickedUris = new List<Android.Net.Uri>();
        }
    }

    /// <summary>由 <c>MainActivity.OnActivityResult</c> 调用，捕获 Photo Picker 结果中的 URI。</summary>
    public static void Capture(Intent? data)
    {
        if (data is null)
        {
            return;
        }

        var uris = new List<Android.Net.Uri>();
        var clipData = data.ClipData;
        if (clipData is not null)
        {
            for (var i = 0; i < clipData.ItemCount; i++)
            {
                AddIfPickerUri(uris, clipData.GetItemAt(i)?.Uri);
            }
        }

        AddIfPickerUri(uris, data.Data);
        if (uris.Count > 0)
        {
            lock (Gate)
            {
                _pickedUris = uris;
            }
        }
    }

    /// <summary>
    /// 用选中 URI 对应的真实文件名重命名缓存文件；解析失败时保留原路径。
    /// </summary>
    public static string NormalizePath(string cachedPath, int index, bool videos)
    {
        var cachedName = Path.GetFileName(cachedPath);
        var displayName = ResolveDisplayNameFromCachedName(cachedPath, videos);

        if (string.IsNullOrWhiteSpace(displayName))
        {
            Android.Net.Uri? uri;
            lock (Gate)
            {
                uri = index >= 0 && index < _pickedUris.Count ? _pickedUris[index] : null;
            }

            if (uri is not null)
            {
                displayName = ResolveDisplayName(uri, videos);
            }
        }

        if (string.IsNullOrWhiteSpace(displayName))
        {
            return cachedPath;
        }

        return RenameSafely(cachedPath, cachedName, displayName);
    }

    /// <summary>
    /// MediaPicker 把选中媒体复制到缓存目录时，缓存文件名通常就是媒体库 <c>_id</c>
    /// （如 <c>1000053471.png</c>）。优先直接用这个 ID 查 MediaStore 的真实文件名，
    /// 不依赖 ActivityResult 捕获到的 URI 及其顺序；没有媒体读取权限时查询会失败并返回 null。
    /// </summary>
    private static string? ResolveDisplayNameFromCachedName(string cachedPath, bool videos)
    {
        var stem = Path.GetFileNameWithoutExtension(cachedPath);
        if (string.IsNullOrEmpty(stem) || !long.TryParse(stem, out _))
        {
            return null;
        }

        var name = QueryDisplayNameById(stem, videos);
        if (string.IsNullOrWhiteSpace(name) || IsMediaIdName(name, stem))
        {
            return null;
        }

        Android.Util.Log.Info("FileShareMedia", $"Restored media name by cached id {stem} -> {name}");
        return name;
    }

    private static string RenameSafely(string cachedPath, string cachedName, string displayName)
    {
        var safeName = FileNameHelper.SanitizeFileName(displayName, cachedName);
        if (string.IsNullOrWhiteSpace(safeName) ||
            string.Equals(safeName, cachedName, StringComparison.Ordinal))
        {
            return cachedPath;
        }

        try
        {
            var directory = Path.GetDirectoryName(cachedPath);
            if (string.IsNullOrEmpty(directory))
            {
                return cachedPath;
            }

            var targetPath = Path.Combine(directory, safeName);
            if (string.Equals(targetPath, cachedPath, StringComparison.Ordinal))
            {
                return cachedPath;
            }

            // 不覆盖缓存目录里已有的同名文件（可能是另一次选择的媒体）。
            if (File.Exists(targetPath))
            {
                var extension = Path.GetExtension(safeName);
                var stem = Path.GetFileNameWithoutExtension(safeName);
                var counter = 1;
                do
                {
                    targetPath = Path.Combine(directory, $"{stem} ({counter}){extension}");
                    counter++;
                }
                while (File.Exists(targetPath));
            }

            File.Move(cachedPath, targetPath);
            Android.Util.Log.Info("FileShareMedia", $"Renamed picked media {cachedName} -> {Path.GetFileName(targetPath)}");
            return targetPath;
        }
        catch (Exception ex)
        {
            // 重命名失败不影响发送，退回缓存路径
            Android.Util.Log.Warn("FileShareMedia", $"Rename picked media failed: {ex.Message}");
            return cachedPath;
        }
    }

    private static string? ResolveDisplayName(Android.Net.Uri pickerUri, bool videos)
    {
        var context = Android.App.Application.Context;
        var resolver = context.ContentResolver;
        if (resolver is null)
        {
            return null;
        }

        // Android 14+：先把 Photo Picker URI 映射回 MediaStore URI，再查 DISPLAY_NAME，
        // 这样不需要 READ_MEDIA_IMAGES / READ_MEDIA_VIDEO 权限。
        if (OperatingSystem.IsAndroidVersionAtLeast(34))
        {
            try
            {
                var mediaUri = MediaStore.GetMediaUri(context, pickerUri);
                var name = QueryDisplayName(resolver, mediaUri);
                if (IsUsableName(name, pickerUri))
                {
                    return name;
                }
            }
            catch (Exception)
            {
                // 部分 ROM 不支持映射，继续尝试其他方式
            }
        }

        var directName = QueryDisplayName(resolver, pickerUri);
        if (IsUsableName(directName, pickerUri))
        {
            return directName;
        }

        // 兜底：拥有媒体读取权限时，按媒体 ID 从 MediaStore 查询真实名称。
        var mediaId = pickerUri.LastPathSegment;
        if (string.IsNullOrEmpty(mediaId) || !long.TryParse(mediaId, out _))
        {
            return null;
        }

        var nameFromId = QueryDisplayNameById(mediaId, videos);
        if (!string.IsNullOrWhiteSpace(nameFromId) && !IsMediaIdName(nameFromId, mediaId))
        {
            Android.Util.Log.Info("FileShareMedia", $"Restored media name by picker uri id {mediaId} -> {nameFromId}");
            return nameFromId;
        }

        return null;
    }

    private static string? QueryDisplayNameById(string mediaId, bool videos)
    {
        var context = Android.App.Application.Context;
        var resolver = context.ContentResolver;
        if (resolver is null)
        {
            return null;
        }

        try
        {
            var collection = videos
                ? MediaStore.Video.Media.ExternalContentUri
                : MediaStore.Images.Media.ExternalContentUri;
            if (collection is null)
            {
                return null;
            }

            using var cursor = resolver.Query(
                collection,
                new[] { MediaStore.IMediaColumns.DisplayName },
                "_id=?",
                new[] { mediaId },
                null);
            if (cursor is not null && cursor.MoveToFirst())
            {
                var columnIndex = cursor.GetColumnIndex(MediaStore.IMediaColumns.DisplayName);
                return columnIndex >= 0 ? cursor.GetString(columnIndex) : null;
            }
        }
        catch (Exception ex)
        {
            // 没有媒体读取权限（READ_MEDIA_IMAGES / READ_MEDIA_VIDEO）时查询会失败或返回空
            Android.Util.Log.Warn("FileShareMedia", $"Query media name by id {mediaId} failed: {ex.Message}");
        }

        return null;
    }

    private static string? QueryDisplayName(ContentResolver resolver, Android.Net.Uri? uri)
    {
        if (uri is null)
        {
            return null;
        }

        try
        {
            using var cursor = resolver.Query(
                uri,
                new[] { MediaStore.IMediaColumns.DisplayName },
                null,
                null,
                null);
            if (cursor is null || !cursor.MoveToFirst())
            {
                return null;
            }

            var columnIndex = cursor.GetColumnIndex(MediaStore.IMediaColumns.DisplayName);
            return columnIndex >= 0 ? cursor.GetString(columnIndex) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool IsUsableName(string? name, Android.Net.Uri pickerUri)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        // 部分 ROM 的 Photo Picker 把 _display_name 脱敏成了媒体 ID（如 1000053217.png），
        // 这不是相册里的真实文件名，需要继续尝试 MediaStore 查询。        
        return !IsMediaIdName(name, pickerUri.LastPathSegment);
    }

    private static bool IsMediaIdName(string name, string? mediaId)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrEmpty(mediaId))
        {
            return false;
        }

        var stem = Path.GetFileNameWithoutExtension(name);
        return string.Equals(stem, mediaId, StringComparison.Ordinal);
    }

    private static void AddIfPickerUri(List<Android.Net.Uri> uris, Android.Net.Uri? uri)
    {
        if (uri is null || !IsPickerUri(uri))
        {
            return;
        }

        foreach (var existing in uris)
        {
            if (string.Equals(existing.ToString(), uri.ToString(), StringComparison.Ordinal))
            {
                return;
            }
        }

        uris.Add(uri);
    }

    private static bool IsPickerUri(Android.Net.Uri uri)
    {
        if (!string.Equals(uri.Scheme, "content", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var value = uri.ToString() ?? string.Empty;
        return value.Contains("/picker/", StringComparison.OrdinalIgnoreCase)
               || value.Contains("photopicker", StringComparison.OrdinalIgnoreCase);
    }
}
#endif