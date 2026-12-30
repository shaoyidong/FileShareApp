using CommunityToolkit.Maui.Storage;
using FileShare.Mobile.Localization;
using Microsoft.Maui.Media;
using Microsoft.Maui.Storage;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace FileShare.Mobile.Services;

/// <summary>
/// MAUI 选择器实现：文件 / 文件夹走系统文件选择器，照片 / 视频走 <see cref="MediaPicker"/> 网格。
/// </summary>
public class MauiPickerService : IMobilePickerService
{
    public async Task<IReadOnlyList<string>> OpenFilePickerAsync(string title, bool allowMultiple = true)
    {
#if ANDROID
        // 直接调用系统 DocumentsUI，绕过 MAUI FilePicker 的 IntermediateActivity：
        // 后者中转后原始 content URI 不会回到 MainActivity，无法还原 Documents/Download 等公共来源目录。
        var activity = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity;
        if (activity is null)
        {
            return Array.Empty<string>();
        }

        return await FileShare.Mobile.Platforms.Android.AndroidDocumentPicker
            .PickAsync(activity, allowMultiple)
            .ConfigureAwait(false);
#else
        var options = new PickOptions
        {
            PickerTitle = title
        };

        if (!allowMultiple)
        {
            var single = await FilePicker.Default.PickAsync(options).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(single?.FullPath)
                ? Array.Empty<string>()
                : new[] { single.FullPath };
        }

        var results = await FilePicker.Default.PickMultipleAsync(options).ConfigureAwait(false);
        return results?
            .Select(file => file.FullPath)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .ToList()
            ?? new List<string>();
#endif
    }

    public async Task<IReadOnlyList<string>> PickPhotosAsync()
    {
#if ANDROID
        AndroidPickedMediaFileNames.Reset();
        FileShare.Mobile.Platforms.Android.AndroidPickedFileOrigins.Reset();
#endif
        var files = await MediaPicker.Default.PickPhotosAsync(new MediaPickerOptions
        {
            Title = L.Get("选择要发送的照片（可多选）"),
            SelectionLimit = 0
        }).ConfigureAwait(false);
        return ToPaths(files, videos: false);
    }

    public async Task<IReadOnlyList<string>> PickVideosAsync()
    {
#if ANDROID
        AndroidPickedMediaFileNames.Reset();
        FileShare.Mobile.Platforms.Android.AndroidPickedFileOrigins.Reset();
#endif
        var files = await MediaPicker.Default.PickVideosAsync(new MediaPickerOptions
        {
            Title = L.Get("选择要发送的视频（可多选）"),
            SelectionLimit = 0
        }).ConfigureAwait(false);
        return ToPaths(files, videos: true);
    }

    private static IReadOnlyList<string> ToPaths(IEnumerable<FileResult>? files, bool videos)
    {
        if (files is null)
        {
            return Array.Empty<string>();
        }

        var paths = new List<string>();
        var index = 0;
        foreach (var file in files)
        {
            var path = file.FullPath;
#if ANDROID
            // MediaPicker 会把选中内容复制到缓存目录，缓存文件名取的是 Photo Picker
            // 的 _display_name；部分 ROM（如魅族）返回的是媒体 ID，需还原成相册里的真实文件名。
            if (!string.IsNullOrWhiteSpace(path))
            {
                var mediaId = Path.GetFileNameWithoutExtension(path);
                var originPath = FileShare.Mobile.Platforms.Android.AndroidMediaStorePathResolver.TryResolvePublicPathById(mediaId, videos);
                path = AndroidPickedMediaFileNames.NormalizePath(path, index, videos);
                if (!string.IsNullOrWhiteSpace(path))
                {
                    if (string.IsNullOrWhiteSpace(originPath))
                    {
                        // 缓存名不是媒体 ID 时退回按文件名 + 大小唯一匹配；多个同名文件无法判定时宁可不猜
                        try
                        {
                            var info = new FileInfo(path);
                            originPath = FileShare.Mobile.Platforms.Android.AndroidMediaStorePathResolver.TryResolvePublicPath(info.Name, info.Length);
                        }
                        catch (Exception)
                        {
                            originPath = null;
                        }
                    }

                    FileShare.Mobile.Platforms.Android.AndroidPickedFileOrigins.RememberPickedFile(path, originPath);
                }
            }
#endif
            index++;

            if (!string.IsNullOrWhiteSpace(path))
            {
                paths.Add(path);
            }
        }

        return paths;
    }

    public async Task<string?> OpenFolderPickerAsync(string title)
    {
#if WINDOWS
        return await PickFolderWindowsAsync().ConfigureAwait(false);
#elif ANDROID
        // 使用 CommunityToolkit.Maui 的 FolderPicker（底层为系统 SAF 目录选择器）。
        AndroidPickedFolderTree.Reset();
        FileShare.Mobile.Platforms.Android.AndroidPickedFileOrigins.Reset();
        var result = await FolderPicker.Default.PickAsync().ConfigureAwait(false);
        if (!result.IsSuccessful)
        {
            return null;
        }

        var path = result.Folder?.Path;
        Android.Util.Log.Info("FileShareFolder", $"FolderPicker result path={path}, name={result.Folder?.Name}");

        // 应用沙盒内目录可直接读写；公共目录在未申请「所有文件访问权限」时受 Scoped Storage 限制，
        // 即使 File.List() 能返回空结果也不代表可读取文件，因此统一走 SAF tree 拷贝兜底。
        if (!string.IsNullOrWhiteSpace(path) && IsInsideAppSandbox(path) && IsDirectoryReadable(path))
        {
            return path;
        }

        // 兜底：用 MainActivity 捕获的 SAF tree URI 把目录树复制到应用缓存再发送。
        var cached = AndroidPickedFolderTree.CopyCapturedTreeToCache(result.Folder?.Name);
        Android.Util.Log.Info("FileShareFolder", $"Fallback cache path={cached ?? "<null>"}");
        return cached ?? path;
#else
        // iOS 沙盒不支持目录选择
        return null;
#endif
    }

#if ANDROID
    private static bool IsInsideAppSandbox(string path)
    {
        try
        {
            var context = Android.App.Application.Context;
            var roots = new[]
            {
                context.FilesDir?.AbsolutePath,
                context.CacheDir?.AbsolutePath,
                context.GetExternalFilesDir(null)?.AbsolutePath,
                context.ExternalCacheDir?.AbsolutePath
            };

            var fullPath = Path.GetFullPath(path);
            foreach (var root in roots)
            {
                if (string.IsNullOrWhiteSpace(root))
                {
                    continue;
                }

                var normalizedRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)
                    + Path.DirectorySeparatorChar;
                if (fullPath.StartsWith(normalizedRoot, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }
        catch (Exception)
        {
            // 路径解析失败按沙盒外处理，走 SAF 拷贝兜底
        }

        return false;
    }

    private static bool IsDirectoryReadable(string path)
    {
        try
        {
            var directory = new Java.IO.File(path);
            if (!directory.Exists() || !directory.IsDirectory)
            {
                return false;
            }

            return directory.List() is not null;
        }
        catch (Exception)
        {
            return false;
        }
    }
#endif

#if WINDOWS
    private static async Task<string?> PickFolderWindowsAsync()
    {
        var picker = new Windows.Storage.Pickers.FolderPicker
        {
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary
        };

        // FolderPicker 需要至少一个过滤项，否则会抛异常
        picker.FileTypeFilter.Add("*");

        var window = Microsoft.Maui.Controls.Application.Current?.Windows?[0]?.Handler?.PlatformView
            as Microsoft.UI.Xaml.Window;

        if (window is not null)
        {
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
        }

        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }
#endif
}