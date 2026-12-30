#if ANDROID
using Android.Content;
using Android.Provider;
using FileShare.Core.Common;
using FileShare.Mobile.Platforms.Android;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Storage;
using Serilog;

#pragma warning disable IDE0130 // 命名空间与文件夹结构不匹配
namespace FileShare.Mobile.Services;
#pragma warning restore IDE0130 // 命名空间与文件夹结构不匹配

/// <summary>
/// 处理系统「分享」（ACTION_SEND / ACTION_SEND_MULTIPLE）与「打开方式」（ACTION_VIEW）传入的文件 / 文本：
/// 把 content:// 内容拷贝到应用缓存，解析出可读的本地路径后放入
/// <see cref="ExternalShareCoordinator"/>，首页据此展示「待发送」卡片，用户点设备即可发送。
/// </summary>
internal static class ExternalShareIntentHandler
{
    public static void Handle(Intent? intent)
    {
        if (intent is null)
        {
            return;
        }

        var action = intent.Action;
        if (action != Intent.ActionSend && action != Intent.ActionSendMultiple && action != Intent.ActionView)
        {
            return;
        }

        var uris = ExtractUris(intent, action);
        var text = action == Intent.ActionSend ? intent.GetStringExtra(Intent.ExtraText) : null;
        if (uris.Count == 0 && string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        // 消费掉原始 Action / Data / Extras，避免 Activity 重建（配置变更、进程恢复）时重复入队
        intent.SetAction(Intent.ActionMain);
        intent.SetData(null);
        intent.RemoveExtra(Intent.ExtraStream);
        intent.RemoveExtra(Intent.ExtraText);

        if (IPlatformApplication.Current?.Services?.GetService(typeof(ExternalShareCoordinator)) is not ExternalShareCoordinator coordinator)
        {
            return;
        }

        // 拷贝大文件可能耗时，放到后台线程；完成后切回主线程更新待发送队列
        _ = Task.Run(() =>
        {
            var pending = PreparePayload(uris, text);
            if (pending is null)
            {
                return;
            }

            MainThread.BeginInvokeOnMainThread(() => coordinator.Set(pending));
        });
    }

    private static List<Android.Net.Uri> ExtractUris(Intent intent, string? action)
    {
        var uris = new List<Android.Net.Uri>();

        if (action == Intent.ActionView)
        {
            var data = intent.Data;
            if (data is not null && IsSupportedScheme(data.Scheme))
            {
                uris.Add(data);
            }

            return uris;
        }

        if (action == Intent.ActionSend)
        {
#pragma warning disable CA1422 // GetParcelableExtra(string) 在 API 33 标记弃用，但需兼容 Android 5.0+
            if (intent.GetParcelableExtra(Intent.ExtraStream) is Android.Net.Uri single)
            {
                uris.Add(single);
            }
#pragma warning restore CA1422
        }
        else if (action == Intent.ActionSendMultiple)
        {
#pragma warning disable CA1422 // GetParcelableArrayListExtra(string) 在 API 33 标记弃用，但需兼容 Android 5.0+
            var list = intent.GetParcelableArrayListExtra(Intent.ExtraStream);
#pragma warning restore CA1422
            if (list is not null)
            {
                foreach (var item in list)
                {
                    if (item is Android.Net.Uri uri)
                    {
                        uris.Add(uri);
                    }
                }
            }
        }

        // 部分文件管理器用 ClipData 传递多个 Uri 而不设置 EXTRA_STREAM
        if (uris.Count == 0 && intent.ClipData is { ItemCount: > 0 } clip)
        {
            for (var i = 0; i < clip.ItemCount; i++)
            {
                var uri = clip.GetItemAt(i)?.Uri;
                if (uri is not null)
                {
                    uris.Add(uri);
                }
            }
        }

        return uris;
    }

    private static bool IsSupportedScheme(string? scheme) =>
        string.Equals(scheme, ContentResolver.SchemeContent, StringComparison.OrdinalIgnoreCase)
        || string.Equals(scheme, "file", StringComparison.OrdinalIgnoreCase);

    private static PendingShare? PreparePayload(List<Android.Net.Uri> uris, string? text)
    {
        var files = new List<PendingShareFile>();
        string? cacheRoot = null;

        if (uris.Count > 0)
        {
            cacheRoot = Path.Combine(FileSystem.CacheDirectory, "incoming", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(cacheRoot);
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var resolver = Android.App.Application.Context.ContentResolver;

            foreach (var uri in uris)
            {
                try
                {
                    var displayName = GetDisplayName(resolver, uri);
                    var localPath = ResolveReadablePath(resolver, uri, displayName, cacheRoot, usedNames);
                    if (localPath is null)
                    {
                        continue;
                    }

                    var displayedSize = new FileInfo(localPath).Length;
                    // content:// 分享源已被复制到 cache/incoming/<guid>/；登记原 URI 的公共路径供发送历史展示
                    AndroidPickedFileOrigins.RememberPickedFile(localPath, AndroidPickedFileOrigins.ResolvePublicPath(uri));
                    files.Add(new PendingShareFile(localPath, displayName, displayedSize));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Java.IO.IOException
                                           or Java.Lang.SecurityException or Java.Lang.IllegalArgumentException
                                           or InvalidOperationException or NotSupportedException)
                {
                    Log.Warning(ex, "读取外部分享文件失败: {Uri}", uri);
                }
            }
        }

        if (files.Count > 0)
        {
            return new PendingShare { Files = files, TempDirectory = cacheRoot };
        }

        DeleteDirectoryQuietly(cacheRoot);

        return string.IsNullOrWhiteSpace(text) ? null : new PendingShare { Text = text };
    }

    private static string? ResolveReadablePath(
        ContentResolver? resolver,
        Android.Net.Uri uri,
        string displayName,
        string cacheRoot,
        HashSet<string> usedNames)
    {
        // file:// 且本机可直接访问：直接使用原路径，避免大文件多拷贝一份
        if (string.Equals(uri.Scheme, "file", StringComparison.OrdinalIgnoreCase))
        {
            var local = uri.Path;
            if (!string.IsNullOrEmpty(local) && File.Exists(local))
            {
                return local;
            }
        }

        if (resolver is null)
        {
            return null;
        }

        var uniqueName = MakeUniqueName(displayName, usedNames);
        var targetPath = Path.Combine(cacheRoot, uniqueName);
        var input = resolver.OpenInputStream(uri);
        if (input is null)
        {
            return null;
        }

        using (input)
        using (var output = File.Create(targetPath))
        {
            input.CopyTo(output);
        }

        return targetPath;
    }

    private static string GetDisplayName(ContentResolver? resolver, Android.Net.Uri uri)
    {
        if (string.Equals(uri.Scheme, "file", StringComparison.OrdinalIgnoreCase))
        {
            return NormalizeName(Path.GetFileName(uri.Path));
        }

        string? name = null;
        if (resolver is not null)
        {
            try
            {
                using var cursor = resolver.Query(uri, new[] { MediaStore.IMediaColumns.DisplayName }, null, null, null);
                if (cursor is not null && cursor.MoveToFirst())
                {
                    var index = cursor.GetColumnIndex(MediaStore.IMediaColumns.DisplayName);
                    if (index >= 0)
                    {
                        name = cursor.GetString(index);
                    }
                }
            }
            catch (Exception ex) when (ex is Java.Lang.SecurityException or Java.Lang.IllegalArgumentException
                                           or Java.Lang.UnsupportedOperationException or InvalidOperationException)
            {
                // 某些内容提供方不支持查询显示名，退回 URI 最后一段
            }
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            name = uri.LastPathSegment;
        }

        return NormalizeName(name);
    }

    private static string NormalizeName(string? name)
    {
        var leaf = string.IsNullOrWhiteSpace(name) ? null : Path.GetFileName(name);
        if (string.IsNullOrWhiteSpace(leaf))
        {
            leaf = "shared_file";
        }

        return FileNameHelper.SanitizeFileName(leaf);
    }

    private static string MakeUniqueName(string displayName, HashSet<string> usedNames)
    {
        if (usedNames.Add(displayName))
        {
            return displayName;
        }

        var baseName = Path.GetFileNameWithoutExtension(displayName);
        var extension = Path.GetExtension(displayName);
        var index = 1;
        string candidate;
        do
        {
            candidate = $"{baseName}_{index++}{extension}";
        }
        while (!usedNames.Add(candidate));

        return candidate;
    }

    private static void DeleteDirectoryQuietly(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 空缓存目录清理失败可忽略
        }
    }
}
#endif
