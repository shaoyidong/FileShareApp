#if ANDROID
using Android.Content;
using Android.Provider;
using FileShare.Core.Common;
using Microsoft.Maui.Storage;
using System;
using System.IO;
using FileShare.Mobile.Platforms.Android;

#pragma warning disable IDE0130 // 命名空间与文件夹结构不匹配
namespace FileShare.Mobile.Services;
#pragma warning restore IDE0130 // 命名空间与文件夹结构不匹配

/// <summary>
/// 捕获系统 SAF 目录选择器（<c>ACTION_OPEN_DOCUMENT_TREE</c>）返回的 tree URI。
/// <para>
/// CommunityToolkit.Maui 的 <c>FolderPicker</c> 只暴露 <c>Folder.Path</c>，不暴露 SAF URI；
/// 移除「所有文件访问权限」后，Scoped Storage 下该物理路径可能不可枚举 / 不可读。
/// 这里在 <c>MainActivity.OnActivityResult</c> 中抓取 tree URI 并申请持久化读权限，
/// 当 <c>FolderPicker</c> 返回的路径不可读时，用它把目录树复制到应用缓存作为兜底。
/// </para>
/// </summary>
internal static class AndroidPickedFolderTree
{
    private static readonly Lock Gate = new();
    private static Android.Net.Uri? _treeUri;

    /// <summary>发起新的目录选择前清空上一次捕获的结果。</summary>
    public static void Reset()
    {
        lock (Gate)
        {
            _treeUri = null;
        }
    }

    /// <summary>由 <c>MainActivity.OnActivityResult</c> 调用（在 base 分发结果前）。</summary>
    public static void Capture(Intent? data)
    {
        var uri = data?.Data;
        if (uri is null || !OperatingSystem.IsAndroidVersionAtLeast(24))
        {
            return;
        }

        if (!DocumentsContract.IsTreeUri(uri))
        {
            return;
        }

        try
        {
            var grantedFlags = data!.Flags & (ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission);
            var readFlags = grantedFlags & ActivityFlags.GrantReadUriPermission;
            if (readFlags != 0)
            {
                Android.App.Application.Context.ContentResolver?.TakePersistableUriPermission(
                    uri,
                    (ActivityFlags)((int)readFlags));
            }
        }
        catch (Exception)
        {
            // 部分提供方不支持持久化授权；本次进程内仍可用临时读授权复制
        }

        lock (Gate)
        {
            _treeUri = uri;
        }

        Android.Util.Log.Info("FileShareFolder", $"Captured SAF tree URI: {uri}");
    }

    /// <summary>
    /// 把捕获到的 SAF 目录树递归复制到应用缓存目录；没有捕获结果或失败时返回 null。
    /// 缓存根目录保留原文件夹名，发送队列据此保留顶层目录结构。
    /// </summary>
    public static string? CopyCapturedTreeToCache(string? folderName = null)
    {
        Android.Net.Uri? treeUri;
        lock (Gate)
        {
            treeUri = _treeUri;
        }

        if (treeUri is null)
        {
            return null;
        }

        try
        {
            var context = Android.App.Application.Context;
            var safeFolderName = FileNameHelper.SanitizeFileName(
                string.IsNullOrWhiteSpace(folderName) ? "folder" : folderName);
            var cacheRoot = Path.Combine(
                FileSystem.CacheDirectory, "saf-folders", Guid.NewGuid().ToString("N"), safeFolderName);
            Directory.CreateDirectory(cacheRoot);

            var rootDocumentId = DocumentsContract.GetTreeDocumentId(treeUri) ?? string.Empty;
            CopyChildren(context, treeUri, rootDocumentId, cacheRoot);
            Android.Util.Log.Info("FileShareFolder", $"Copied SAF tree to cache: {cacheRoot}");
            return cacheRoot;
        }
        catch (Exception ex)
        {
            Android.Util.Log.Warn("FileShareFolder", $"Copy SAF tree failed: {ex}");
            return null;
        }
    }

    private const string PrimaryStorageRoot = "/storage/emulated/0";

    /// <summary>把 SAF 文档 ID（如 primary:Documents/目录/a.txt）还原为公共存储绝对路径。</summary>
    private static string? ResolveOriginalPublicPath(string? documentId)
    {
        if (string.IsNullOrWhiteSpace(documentId))
        {
            return null;
        }

        if (documentId.StartsWith("raw:", StringComparison.OrdinalIgnoreCase))
        {
            var rawPath = documentId[4..];
            return rawPath.StartsWith('/') ? rawPath : null;
        }

        var separator = documentId.IndexOf(':');
        if (separator <= 0 || separator == documentId.Length - 1)
        {
            return null;
        }

        var volume = documentId[..separator];
        var relative = documentId[(separator + 1)..].TrimStart('/');
        if (string.IsNullOrWhiteSpace(relative))
        {
            return null;
        }

        return string.Equals(volume, "primary", StringComparison.OrdinalIgnoreCase)
            ? $"{PrimaryStorageRoot}/{relative}"
            : $"/storage/{volume}/{relative}";
    }

    private static void CopyChildren(Context context, Android.Net.Uri treeUri, string parentDocumentId, string targetDirectory)
    {
        var childrenUri = DocumentsContract.BuildChildDocumentsUriUsingTree(treeUri, parentDocumentId);
        var resolver = context.ContentResolver;
        if (childrenUri is null || resolver is null)
        {
            return;
        }

        using var cursor = resolver.Query(
            childrenUri,
            new[]
            {
                DocumentsContract.Document.ColumnDocumentId,
                DocumentsContract.Document.ColumnDisplayName,
                DocumentsContract.Document.ColumnMimeType
            },
            null,
            null,
            null);

        if (cursor is null)
        {
            return;
        }

        while (cursor.MoveToNext())
        {
            var documentId = cursor.GetString(0);
            var displayName = cursor.GetString(1) ?? "file";
            var mimeType = cursor.GetString(2);
            if (string.IsNullOrEmpty(documentId))
            {
                continue;
            }

            var safeName = FileNameHelper.SanitizeFileName(displayName);
            var childUri = DocumentsContract.BuildDocumentUriUsingTree(treeUri, documentId);
            if (childUri is null)
            {
                continue;
            }

            if (string.Equals(mimeType, DocumentsContract.Document.MimeTypeDir, StringComparison.Ordinal))
            {
                var subDirectory = Path.Combine(targetDirectory, safeName);
                Directory.CreateDirectory(subDirectory);
                CopyChildren(context, treeUri, documentId, subDirectory);
                continue;
            }

            var destinationPath = Path.Combine(targetDirectory, safeName);
            try
            {
                using (var input = resolver.OpenInputStream(childUri))
                {
                    if (input is null)
                    {
                        continue;
                    }

                    using var output = File.Create(destinationPath);
                    input.CopyTo(output);
                }

                // 缓存副本保留原目录结构；把每个文件的原始 SAF 文档路径登记到缓存路径，
                // 发送历史即可显示原始公共目录而不是 cache/saf-folders/...。
                AndroidPickedFileOrigins.RememberPickedFile(destinationPath, ResolveOriginalPublicPath(documentId));
            }
            catch (Exception)
            {
                // 单个文件失败不影响其他文件
            }
        }
    }
}
#endif