#if ANDROID
using Android.App;
using Android.Content;
using Android.Provider;
using Microsoft.Maui.ApplicationModel;

#pragma warning disable IDE0130 // 命名空间与文件夹结构不匹配
namespace FileShare.Mobile.Services;
#pragma warning restore IDE0130 // 命名空间与文件夹结构不匹配

/// <summary>
/// Android 11+「所有文件访问权限」（<c>MANAGE_EXTERNAL_STORAGE</c>）的检查与申请。
/// <para>
/// 该权限属于特殊应用访问权限，系统不提供运行时弹窗，只能跳转到「所有文件访问权限」
/// 设置页由用户手动打开开关。这里通过 <c>ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION</c>
/// 直接定位到本应用条目；用户返回后重新读取
/// <see cref="Android.OS.Environment.IsExternalStorageManager"/> 作为真实结果。
/// </para>
/// </summary>
internal static class AllFilesAccessRequest
{
    /// <summary>与 <c>MainActivity.OnActivityResult</c> 约定好的请求码。</summary>
    public const int RequestCode = 0x5AF2;

    private static TaskCompletionSource<bool>? _pending;

    /// <summary>当前是否已获得所有文件访问权限（仅 Android 11+ 有意义）。</summary>
    public static bool IsGranted()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            return false;
        }

        return Android.OS.Environment.IsExternalStorageManager;
    }

    /// <summary>
    /// 打开系统「所有文件访问权限」页面并等待用户返回。
    /// 返回值以返回时的真实权限状态为准，而不是用户是否点了开关。
    /// </summary>
    public static Task<bool> RequestAsync()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            return Task.FromResult(false);
        }

        if (IsGranted())
        {
            return Task.FromResult(true);
        }

        var activity = Platform.CurrentActivity;
        if (activity is null)
        {
            return Task.FromResult(false);
        }

        if (_pending is not null)
        {
            return _pending.Task;
        }

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending = tcs;

        if (!TryStartSettings(activity))
        {
            Complete();
        }

        return tcs.Task;
    }

    private static bool TryStartSettings(Activity activity)
    {
#pragma warning disable CA1416 // 仅在 RequestAsync 的 API 30 守卫之后调用
        var packageUri = Android.Net.Uri.Parse("package:" + activity.PackageName);

        // 优先直达本应用条目；部分定制系统没有该入口时退回总列表，再退回应用详情页
        var intents = new[]
        {
            new Intent(Settings.ActionManageAppAllFilesAccessPermission, packageUri),
            new Intent(Settings.ActionManageAllFilesAccessPermission),
            new Intent(Settings.ActionApplicationDetailsSettings, packageUri)
        };

        foreach (var intent in intents)
        {
            try
            {
                activity.StartActivityForResult(intent, RequestCode);
                return true;
            }
            catch (ActivityNotFoundException)
            {
                // 当前 ROM 不支持该入口，尝试下一个
            }
            catch (Java.Lang.SecurityException)
            {
                // 入口被系统策略限制，尝试下一个
            }
        }

        return false;
#pragma warning restore CA1416
    }

    /// <summary>由 <c>MainActivity.OnActivityResult</c> 转发。</summary>
    public static void HandleResult() => Complete();

    /// <summary>
    /// 由 <c>MainActivity.OnResume</c> 兜底调用：部分 ROM 从设置页返回只触发 Resume，
    /// 或以非 result 方式关闭页面，这里补齐完成信号。
    /// </summary>
    public static void HandleHostResume() => Complete();

    private static void Complete()
    {
        var pending = _pending;
        if (pending is null)
        {
            return;
        }

        _pending = null;
        pending.TrySetResult(IsGranted());
    }
}
#endif
