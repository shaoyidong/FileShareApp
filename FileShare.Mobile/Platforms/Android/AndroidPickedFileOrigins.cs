using Android.Content;
using Android.Provider;
using System.Runtime.InteropServices;
using AndroidUri = Android.Net.Uri;

namespace FileShare.Mobile.Platforms.Android;

/// <summary>
/// 记录系统文件选择器返回的原始 content URI，并把 DocumentsUI 的文档 ID 还原为公共存储路径。
/// 发送仍需使用选择器复制到应用缓存的可读副本，这里只用于历史记录展示原始来源目录。
/// </summary>
internal static partial class AndroidPickedFileOrigins
{
    private const string PrimaryStorageRoot = "/storage/emulated/0";

    private sealed record OriginEntry(string DisplayName, long Size, string? PublicPath);

    private static readonly Lock Gate = new();
    private static IReadOnlyList<OriginEntry> _entries = Array.Empty<OriginEntry>();

    // 缓存副本绝对路径 -> 原始公共文件绝对路径。覆盖所有会复制到缓存的发送来源：
    // 文件选择器、照片/视频选择、SAF 文件夹备份、系统分享/打开方式。
    // 这里不清空（缓存路径每次选择都是唯一的），避免多次选择或待发送外部分享互相覆盖。
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> PublicPathByCachedFile =
        new(StringComparer.Ordinal);

    public static void Reset()
    {
        lock (Gate)
        {
            _entries = Array.Empty<OriginEntry>();
        }
    }

    /// <summary>登记某个缓存副本对应的原始公共文件路径，历史记录按精确缓存路径优先命中。</summary>
    public static void RememberPickedFile(string? cachedPath, string? originalPath)
    {
        if (string.IsNullOrWhiteSpace(cachedPath) || string.IsNullOrWhiteSpace(originalPath))
        {
            return;
        }

        PublicPathByCachedFile[cachedPath] = originalPath;
    }

    /// <summary>解析任意 content URI 对应的公共存储路径（无法判断时返回 null）。</summary>
    public static string? ResolvePublicPath(AndroidUri uri) => ResolveEntry(uri)?.PublicPath;

    /// <summary>在 MainActivity.OnActivityResult 中调用，捕获本次选择器返回的 URI。</summary>
    public static void Capture(Intent? data)
    {
        if (data is null)
        {
            return;
        }

        var uris = new List<AndroidUri>();
        var clipData = data.ClipData;
        if (clipData is not null)
        {
            for (var i = 0; i < clipData.ItemCount; i++)
            {
                var uri = clipData.GetItemAt(i)?.Uri;
                if (uri is not null)
                {
                    uris.Add(uri);
                }
            }
        }

        if (data.Data is not null)
        {
            uris.Add(data.Data);
        }

        var entries = new List<OriginEntry>();
        foreach (var uri in uris.Distinct())
        {
            if (IsTreeUri(uri))
            {
                continue;
            }

            var entry = ResolveEntry(uri);
            if (entry is not null)
            {
                entries.Add(entry);
            }
        }

        if (entries.Count == 0)
        {
            return;
        }

        lock (Gate)
        {
            _entries = entries;
        }
    }

    /// <summary>按缓存文件对应的显示名与大小，取回选择时的原始公共路径。</summary>
    public static string? ResolveOriginalPath(string? cachedPath, string fileName, long fileSize)
    {
        if (string.IsNullOrWhiteSpace(cachedPath) || string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        // 1) 精确命中：选择器/相册/文件夹/系统分享在产生缓存副本时登记的原始路径
        if (PublicPathByCachedFile.TryGetValue(cachedPath, out var remembered))
        {
            return remembered;
        }

        IReadOnlyList<OriginEntry> entries;
        lock (Gate)
        {
            entries = _entries;
        }

        var match = entries.FirstOrDefault(entry => entry.PublicPath is not null
            && string.Equals(entry.DisplayName, fileName, StringComparison.Ordinal)
            && (fileSize <= 0 || entry.Size <= 0 || entry.Size == fileSize));
        if (match?.PublicPath is { } matched)
        {
            return matched;
        }

        // 缓存文件名可能与显示名不同（例如同名文件自动加序号），退而用大小匹配
        if (fileSize > 0)
        {
            var candidates = entries.Where(entry => entry.PublicPath is not null
                && entry.Size == fileSize).ToList();
            if (candidates.Count == 1)
            {
                return candidates[0].PublicPath;
            }
        }

        return null;
    }

    private static bool IsTreeUri(AndroidUri uri) =>
        OperatingSystem.IsAndroidVersionAtLeast(24)
        && string.Equals(uri.Scheme, ContentResolver.SchemeContent, StringComparison.OrdinalIgnoreCase)
        && DocumentsContract.IsTreeUri(uri);

    private static OriginEntry? ResolveEntry(AndroidUri uri)
    {
        var resolver = global::Android.App.Application.Context.ContentResolver;
        if (resolver is null || !string.Equals(uri.Scheme, ContentResolver.SchemeContent, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var displayName = QueryString(resolver, uri, IOpenableColumns.DisplayName) ?? uri.LastPathSegment ?? string.Empty;
        var size = ParseLong(QueryString(resolver, uri, IOpenableColumns.Size));
        var publicPath = ResolvePublicPath(resolver, uri, displayName, size)
            ?? TryResolvePublicPathFromFileDescriptor(resolver, uri);
        return string.IsNullOrWhiteSpace(displayName) && publicPath is null
            ? null
            : new OriginEntry(displayName, size, publicPath);
    }

    private static string? ResolvePublicPath(ContentResolver resolver, AndroidUri uri, string displayName, long size)
    {
        var authority = uri.Authority ?? string.Empty;
        if (authority == "com.android.externalstorage.documents")
        {
            return ResolveExternalStorageDocument(uri);
        }

        if (authority == "com.android.providers.downloads.documents")
        {
            return ResolveDownloadsDocument(resolver, uri);
        }

        if (authority == "com.android.providers.media.documents")
        {
            return ResolveMediaDocument(resolver, uri);
        }

        if (size > 0 && !string.IsNullOrWhiteSpace(displayName))
        {
            return AndroidMediaStorePathResolver.TryResolvePublicPath(displayName, size);
        }

        return null;
    }

    private static string? ResolveExternalStorageDocument(AndroidUri uri)
    {
        try
        {
            var documentId = DocumentsContract.GetDocumentId(uri);
            if (string.IsNullOrWhiteSpace(documentId))
            {
                return null;
            }

            var separator = documentId.IndexOf(':');
            if (separator <= 0 || separator == documentId.Length - 1)
            {
                return null;
            }

            var volume = documentId[..separator];
            var relative = documentId[(separator + 1)..].TrimStart('/');
            if (string.Equals(volume, "primary", StringComparison.OrdinalIgnoreCase))
            {
                return $"{PrimaryStorageRoot}/{relative}";
            }

            return $"/storage/{volume}/{relative}";
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? ResolveDownloadsDocument(ContentResolver resolver, AndroidUri uri)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            return null;
        }

        try
        {
            var documentId = DocumentsContract.GetDocumentId(uri);
            if (documentId is null)
            {
                return null;
            }

            if (documentId.StartsWith("raw:", StringComparison.OrdinalIgnoreCase))
            {
                return AndroidUri.Decode(documentId[4..]);
            }

            var id = documentId.StartsWith("msf:", StringComparison.OrdinalIgnoreCase)
                ? documentId[4..]
                : documentId;
            // Android 13+ 无下载目录读取权限时 MediaStore 查询返回空；上层会再尝试文件描述符反查真实路径
            return QueryMediaStoreById(resolver, MediaStore.Downloads.ExternalContentUri!, id);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? ResolveMediaDocument(ContentResolver resolver, AndroidUri uri)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            return null;
        }

        try
        {
            var documentId = DocumentsContract.GetDocumentId(uri);
            if (documentId is null)
            {
                return null;
            }

            var separator = documentId.IndexOf(':');
            var id = separator >= 0 ? documentId[(separator + 1)..] : documentId;
            return QueryMediaStoreById(resolver, MediaStore.Files.GetContentUri("external")!, id);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// 通过已授权的 content URI 打开文件描述符，再从 /proc/self/fd 读取底层真实文件路径。
    /// 对 Android 13+ 无读取权限的下载目录（DownloadsProvider 的 msf: 文档）尤其有效，
    /// 由提供方在自己的权限下打开文件，应用进程拿到的 fd 仍指向 /storage/emulated/0/...。
    /// 云盘、压缩包等虚拟文档的 fd 不是普通文件路径时返回 null。
    /// </summary>
    private static string? TryResolvePublicPathFromFileDescriptor(ContentResolver resolver, AndroidUri uri)
    {
        try
        {
            using var descriptor = resolver.OpenFileDescriptor(uri, "r");
            if (descriptor is null)
            {
                return null;
            }

            var fd = descriptor.DetachFd();
            try
            {
                var path = ReadLinkFd(fd);
                if (string.IsNullOrWhiteSpace(path) || !path.StartsWith('/'))
                {
                    return null;
                }

                return NormalizePublicPath(path);
            }
            finally
            {
                var closeResult = close(fd);
                if (closeResult != 0)
                {
                   
                }
            }
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>把 fd 反查到的命名空间路径（/mnt/user/0/emulated/0/...）还原成公共存储路径。</summary>
    private static string NormalizePublicPath(string path)
    {
        const string userEmulatedPrefix = "/mnt/user/0/emulated/";
        if (path.StartsWith(userEmulatedPrefix, StringComparison.Ordinal))
        {
            return "/storage/emulated/" + path[userEmulatedPrefix.Length..];
        }

        const string runtimeEmulatedPrefix = "/mnt/runtime/default/emulated/";
        if (path.StartsWith(runtimeEmulatedPrefix, StringComparison.Ordinal))
        {
            return "/storage/emulated/" + path[runtimeEmulatedPrefix.Length..];
        }

        const string dataMediaPrefix = "/data/media/";
        if (path.StartsWith(dataMediaPrefix, StringComparison.Ordinal))
        {
            return "/storage/emulated/" + path[dataMediaPrefix.Length..];
        }

        return path;
    }

    private static string? ReadLinkFd(int fd)
    {
        var buffer = new byte[1024];
        nint length;
        unsafe
        {
            fixed (byte* bufferPointer = buffer)
            {
                length = readlink($"/proc/self/fd/{fd}", (nint)bufferPointer, (nuint)buffer.Length);
            }
        }

        if (length <= 0)
        {
            return null;
        }

        return System.Text.Encoding.UTF8.GetString(buffer, 0, (int)length);
    }

    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint readlink(string pathname, nint buffer, nuint bufferSize);

    [System.Runtime.InteropServices.LibraryImport("libc")]
    private static partial int close(int fd);

    private static string? QueryMediaStoreById(ContentResolver resolver, AndroidUri collection, string id)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            return null;
        }

        var projection = new[] { MediaStore.IMediaColumns.RelativePath!, MediaStore.IMediaColumns.DisplayName! };
        using var cursor = resolver.Query(collection, projection, "_id = ?", new[] { id }, null);
        if (cursor is null || !cursor.MoveToFirst())
        {
            return null;
        }

        var relativePath = cursor.GetString(0) ?? string.Empty;
        var displayName = cursor.GetString(1);
        if (string.IsNullOrWhiteSpace(displayName))
        {
            return null;
        }

        return $"{PrimaryStorageRoot}/{relativePath.TrimStart('/')}{displayName}";
    }

    private static string? QueryString(ContentResolver resolver, AndroidUri uri, string column)
    {
        try
        {
            using var cursor = resolver.Query(uri, new[] { column }, null, null, null);
            if (cursor is null || !cursor.MoveToFirst())
            {
                return null;
            }

            var index = cursor.GetColumnIndex(column);
            return index >= 0 ? cursor.GetString(index) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static long ParseLong(string? value) =>
        long.TryParse(value, out var parsed) ? parsed : 0;
}