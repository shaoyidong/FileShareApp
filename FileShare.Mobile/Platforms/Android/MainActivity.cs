using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using AndroidX.Core.App;
using AndroidX.Core.Content;
using FileShare.Mobile.Services;
using System.Runtime.Versioning;

#pragma warning disable IDE0130 // 命名空间与文件夹结构不匹配
namespace FileShare.Mobile;
#pragma warning restore IDE0130 // 命名空间与文件夹结构不匹配

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTask, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
// 分享到 FileShare（ACTION_SEND / SEND_MULTIPLE）：分享面板直接出现 FileShare
[IntentFilter(
    new[] { Intent.ActionSend, Intent.ActionSendMultiple },
    Categories = new[] { Intent.CategoryDefault },
    DataMimeType = "*/*")]
// 打开方式（ACTION_VIEW）：文件管理器「打开方式」选择 FileShare，把文件作为待发送内容
[IntentFilter(
    new[] { Intent.ActionView },
    Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable },
    DataMimeType = "*/*",
    DataScheme = "content")]
[IntentFilter(
    new[] { Intent.ActionView },
    Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable },
    DataMimeType = "*/*",
    DataScheme = "file")]
public class MainActivity : MauiAppCompatActivity
{
    private IFileTransferForegroundService? _fileTransferService;
    private const int NOTIFICATION_PERMISSION_REQUEST_CODE = 100;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        // MAUI 默认采用 edge-to-edge，内容会延伸到状态栏/导航栏下方；
        // 部分设备上页面标题会被状态栏遮挡（例如历史页“历史”顶部被裁切）。
        // 这里关闭 edge-to-edge，让系统为状态栏和底部导航栏预留空间。
        AndroidX.Core.View.WindowCompat.SetDecorFitsSystemWindows(Window!, true);

        // 请求通知权限
#pragma warning disable CA1416 // 验证平台兼容性
        RequestNotificationPermission();
#pragma warning restore CA1416 // 验证平台兼容性

        // 初始化文件传输服务
        InitializeFileTransferService();

        // 冷启动来源若是系统「分享 / 打开方式」，把传入内容放入待发送队列
        ExternalShareIntentHandler.Handle(Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);

        // 应用已在运行时通过分享 / 打开方式再次进入（SingleTop），复用当前页面并更新待发送内容
        if (intent is not null)
        {
            Intent = intent;
        }

        ExternalShareIntentHandler.Handle(intent);
    }

    protected override void OnResume()
    {
        base.OnResume();
        // 从「所有文件访问权限」设置页返回时补齐等待信号（部分 ROM 只触发 Resume）
        AllFilesAccessRequest.HandleHostResume();
        // 应用恢复时确保服务运行
        //if (_fileTransferService != null)
        //{
        //    _fileTransferService.StartService();
        //}
    }

    protected override void OnPause()
    {     
        base.OnPause();
    }

    protected override void OnDestroy()
    {
        base.OnDestroy();        
        // 应用销毁时停止服务
        _fileTransferService?.StopService();
        
    }

    private void InitializeFileTransferService()
    {
        // 通过服务提供者获取服务实例
        _fileTransferService = IPlatformApplication.Current?.Services?
    .GetService<IFileTransferForegroundService>();
    }

    [SupportedOSPlatform("android33.0")]
    private void RequestNotificationPermission()
    {
        // Android 13 (API 33) 及以上需要请求通知权限
        if (Build.VERSION.SdkInt >= BuildVersionCodes.Tiramisu)
        {
            if (ContextCompat.CheckSelfPermission(this, Android.Manifest.Permission.PostNotifications) != Permission.Granted)
            {
                ActivityCompat.RequestPermissions(
                    this,
                    new[] { Android.Manifest.Permission.PostNotifications },
                    NOTIFICATION_PERMISSION_REQUEST_CODE
                );
            }
        }
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);

        if (requestCode == SafFolderPicker.RequestCode)
        {
            SafFolderPicker.HandleResult(resultCode, data);
        }
        else if (requestCode == AllFilesAccessRequest.RequestCode)
        {
            AllFilesAccessRequest.HandleResult();
        }
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
#if ANDROID23_0_OR_GREATER
#pragma warning disable CA1416 // 验证平台兼容性
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
#pragma warning restore CA1416 // 验证平台兼容性
#endif

        if (requestCode == NOTIFICATION_PERMISSION_REQUEST_CODE)
        {
            if (grantResults.Length > 0 && grantResults[0] == Permission.Granted)
            {
                // 通知权限已授予，确保服务运行
                /*if (_fileTransferService != null)
                {
                    _fileTransferService.StartService();
                }*/
            }
            else
            {
                // 通知权限被拒绝，可能需要向用户解释为什么需要这个权限
                // 但前台服务仍然会运行，只是不会显示通知
            }
        }
    }
}
