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
    private const int MEDIA_PERMISSION_REQUEST_CODE = 101;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        // MAUI 默认采用 edge-to-edge，内容会延伸到状态栏/导航栏下方；
        // 部分设备上页面标题会被状态栏遮挡（例如历史页“历史”顶部被裁切）。
        // 这里关闭 edge-to-edge，让系统为状态栏和底部导航栏预留空间。
        AndroidX.Core.View.WindowCompat.SetDecorFitsSystemWindows(Window!, true);

        // 请求通知权限；若已经授予或系统低于 Android 13，则直接请求媒体读取权限
#pragma warning disable CA1416 // 验证平台兼容性
        if (!RequestNotificationPermission())
        {
            RequestMediaPermissions();
        }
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
    private bool RequestNotificationPermission()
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
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 与官方 LocalSend 对齐，运行时申请媒体读取权限：用于还原相册真实文件名（不依赖 Photo Picker
    /// 返回的脱敏媒体 ID），并让应用权限页展示与 LocalSend 相同的存储/媒体权限项。
    /// 不申请「所有文件访问权限」（MANAGE_EXTERNAL_STORAGE）。
    /// </summary>
    #pragma warning disable CA1416 // 已在方法内按 Build.VERSION.SdkInt 分支处理
    private void RequestMediaPermissions()
    {
        var permissions = new List<string>();
        if (Build.VERSION.SdkInt >= BuildVersionCodes.Tiramisu)
        {
            permissions.Add(Android.Manifest.Permission.ReadMediaImages);
            permissions.Add(Android.Manifest.Permission.ReadMediaVideo);
            if (Build.VERSION.SdkInt >= BuildVersionCodes.UpsideDownCake)
            {
                permissions.Add(Android.Manifest.Permission.ReadMediaVisualUserSelected);
            }
        }
        else
        {
            permissions.Add(Android.Manifest.Permission.ReadExternalStorage);
        }

        if (Build.VERSION.SdkInt >= BuildVersionCodes.Q)
        {
            permissions.Add(Android.Manifest.Permission.AccessMediaLocation);
        }

        var missing = permissions
            .Where(permission => ContextCompat.CheckSelfPermission(this, permission) != Permission.Granted)
            .ToArray();
        if (missing.Length > 0)
        {
            ActivityCompat.RequestPermissions(this, missing, MEDIA_PERMISSION_REQUEST_CODE);
        }
    }
#pragma warning restore CA1416 // 已在方法内按 Build.VERSION.SdkInt 分支处理

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        // 自定义系统文件选择器直接拿原始 content URI，自己负责解析与返回结果
        if (FileShare.Mobile.Platforms.Android.AndroidDocumentPicker.HandleActivityResult(requestCode, resultCode, data))
        {
            return;
        }

        // 在 base.OnActivityResult 把结果交给 AndroidX ActivityResult 之前先抓一份 URI：
        // 1) 供 MauiPickerService 还原 MediaPicker 缓存文件的真实文件名；
        // 2) 供 FolderPicker 兜底逻辑在物理路径不可读时用 SAF tree URI 复制目录到缓存。
        AndroidPickedMediaFileNames.Capture(data);
        AndroidPickedFolderTree.Capture(data);
        if (resultCode == Result.Ok)
        {
            FileShare.Mobile.Platforms.Android.AndroidPickedFileOrigins.Capture(data);
        }

        base.OnActivityResult(requestCode, resultCode, data);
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
            // 无论通知权限是否授予，都继续申请媒体读取权限
            RequestMediaPermissions();
        }
        else if (requestCode == MEDIA_PERMISSION_REQUEST_CODE)
        {
            Android.Util.Log.Info("FileSharePermission",
                "media permissions: " + string.Join(", ", permissions.Zip(grantResults, (p, r) => $"{p}={(r == Permission.Granted ? "granted" : "denied")}")));
        }
    }
}
