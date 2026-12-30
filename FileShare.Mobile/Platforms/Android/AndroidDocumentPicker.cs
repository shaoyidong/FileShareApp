using Android.App;
using Android.Content;
using Android.Provider;
using AndroidUri = Android.Net.Uri;

namespace FileShare.Mobile.Platforms.Android;

/// <summary>
/// Android 文件选择器：直接以 StartActivityForResult 打开系统 DocumentsUI，
/// 这样 MainActivity.OnActivityResult 能拿到原始 content URI（MAUI FilePicker 经由
/// IntermediateActivity 中转后会丢失原始 URI）。选中文件复制到应用缓存后返回本地路径，
/// 同时由 <see cref="AndroidPickedFileOrigins"/> 记录原始公共目录供历史展示。
/// </summary>
internal static class AndroidDocumentPicker
{
    private const int RequestCode = 43127;
    private static TaskCompletionSource<IReadOnlyList<string>>? _pending;

    public static Task<IReadOnlyList<string>> PickAsync(Activity activity, bool allowMultiple)
    {
        if (_pending is not null)
        {
            throw new InvalidOperationException("文件选择器正在使用中");
        }

        var tcs = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending = tcs;

        AndroidPickedFileOrigins.Reset();

        try
        {
            var intent = new Intent(Intent.ActionOpenDocument);
            intent.AddCategory(Intent.CategoryOpenable);
            intent.SetType("*/*");
            intent.PutExtra(Intent.ExtraAllowMultiple, allowMultiple);
            activity.StartActivityForResult(intent, RequestCode);
        }
        catch
        {
            _pending = null;
            throw;
        }

        return tcs.Task;
    }

    /// <summary>由 MainActivity.OnActivityResult 调用；返回 true 表示该结果属于文件选择器。</summary>
    public static bool HandleActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        if (requestCode != RequestCode)
        {
            return false;
        }

        var tcs = _pending;
        _pending = null;
        if (tcs is null)
        {
            return true;
        }

        if (resultCode != Result.Ok || data is null)
        {
            tcs.TrySetResult(Array.Empty<string>());
            return true;
        }

        // 原始 URI 必须在主线程、在复制前同步捕获，保证历史记录能拿到公共目录
        AndroidPickedFileOrigins.Capture(data);

        var uris = CollectUris(data);
        if (uris.Count == 0)
        {
            tcs.TrySetResult(Array.Empty<string>());
            return true;
        }

        var resolver = global::Android.App.Application.Context.ContentResolver;
        var cacheRoot = global::Android.App.Application.Context.CacheDir?.AbsolutePath;
        if (resolver is null || string.IsNullOrWhiteSpace(cacheRoot))
        {
            tcs.TrySetResult(Array.Empty<string>());
            return true;
        }

        // 复制大文件不能占用主线程，否则会触发 ANR
        _ = Task.Run(() =>
        {
            try
            {
                var paths = CopyToCache(resolver, uris, cacheRoot);
                tcs.TrySetResult(paths);
            }
            catch (Exception ex)
            {
                global::Android.Util.Log.Warn("FileSharePicker", "复制选择文件失败: " + ex.Message);
                tcs.TrySetResult(Array.Empty<string>());
            }
        });

        return true;
    }

    private static List<AndroidUri> CollectUris(Intent data)
    {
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

        return uris.Distinct().ToList();
    }

    private static List<string> CopyToCache(ContentResolver resolver, List<AndroidUri> uris, string cacheRoot)
    {
        var batchDir = Path.Combine(cacheRoot, "picked", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(batchDir);

        var paths = new List<string>(uris.Count);
        foreach (var uri in uris)
        {
            try
            {
                var displayName = QueryDisplayName(resolver, uri) ?? uri.LastPathSegment;
                var safeName = SanitizeFileName(displayName);
                if (string.IsNullOrWhiteSpace(safeName))
                {
                    safeName = "file_" + Guid.NewGuid().ToString("N");
                }

                var destination = Path.Combine(batchDir, safeName);
                if (File.Exists(destination))
                {
                    destination = Path.Combine(batchDir, $"{Path.GetFileNameWithoutExtension(safeName)}_{Guid.NewGuid():N}{Path.GetExtension(safeName)}");
                }

                using var input = resolver.OpenInputStream(uri);
                if (input is null)
                {
                    continue;
                }

                using var output = File.Create(destination);
                input.CopyTo(output);
                paths.Add(destination);
            }
            catch (Exception ex)
            {
                global::Android.Util.Log.Warn("FileSharePicker", $"复制文件失败 ({uri}): {ex.Message}");
            }
        }

        return paths;
    }

    private static string? QueryDisplayName(ContentResolver resolver, AndroidUri uri)
    {
        try
        {
            using var cursor = resolver.Query(uri, new[] { IOpenableColumns.DisplayName }, null, null, null);
            if (cursor is null || !cursor.MoveToFirst())
            {
                return null;
            }

            var index = cursor.GetColumnIndex(IOpenableColumns.DisplayName);
            return index >= 0 ? cursor.GetString(index) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string SanitizeFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return string.Empty;
        }

        var invalid = Path.GetInvalidFileNameChars();
        var chars = fileName.Trim().Select(c => invalid.Contains(c) || c == '/' || c == '\\' ? '_' : c).ToArray();
        return new string(chars);
    }
}