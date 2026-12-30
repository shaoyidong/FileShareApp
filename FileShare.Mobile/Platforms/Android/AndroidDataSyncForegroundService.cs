using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using AndroidX.Core.App;
using FileShare.Core.Models;
using FileShare.Mobile.Localization;
using FileShare.Mobile.Services;
using static Microsoft.Maui.ApplicationModel.Platform;
using Intent = Android.Content.Intent;

namespace FileShare.Mobile.Platforms.Android;

[Service(ForegroundServiceType = ForegroundService.TypeDataSync)]
public class AndroidDataSyncForegroundService : Service
{
    private const int NOTIFICATION_ID = 1001;
    private const string CHANNEL_ID = "FileTransferServiceChannel";
    private static readonly string CHANNEL_NAME = L.Get("文件传输服务");
    private static readonly string CHANNEL_DESCRIPTION = L.Get("用于在后台保持文件传输活跃");

    private IBinder? _binder;

    public override void OnCreate()
    {
        base.OnCreate();
        _binder = new LocalBinder(this);

#if ANDROID26_0_OR_GREATER
#pragma warning disable CA1416 // 验证平台兼容性
        CreateNotificationChannel();
#pragma warning restore CA1416 // 验证平台兼容性
#endif
    }

    public override IBinder OnBind(Intent? intent)
    {
        return _binder!;
    }

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        // 每次收到启动请求都必须调用 StartForeground；重复 startForegroundService 时跳过会触发
        // Android 的 ForegroundServiceDidNotStartInTimeException。
        var notification = CreateNotification(
            L.Get("文件传输服务"), L.Get("正在等待传输任务"));
        if (Build.VERSION.SdkInt >= BuildVersionCodes.Q)
        {
#pragma warning disable CA1416 // 验证平台兼容性
            StartForeground(NOTIFICATION_ID, notification, ForegroundService.TypeDataSync);
#pragma warning restore CA1416 // 验证平台兼容性
        }
        else
        {
            StartForeground(NOTIFICATION_ID, notification);
        }

        AndroidFileTransferForegroundService.NotifyForegroundStarted();
        return StartCommandResult.Sticky;
    }

    public override void OnDestroy()
    {
        base.OnDestroy();
        // 使用兼容 API 停止前台通知
        ServiceCompat.StopForeground(this, 1);
        AndroidFileTransferForegroundService.NotifyServiceDestroyed();
    }

    [System.Runtime.Versioning.SupportedOSPlatform("android26.0")]
    private void CreateNotificationChannel()
    {
#if ANDROID26_0_OR_GREATER
        // 这段代码只在目标框架为 Android 8.0+ 时编译
        if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
        {
            var channel = new NotificationChannel(
                CHANNEL_ID,
                CHANNEL_NAME,
                NotificationImportance.Default)
            {
                Description = CHANNEL_DESCRIPTION
            };

            // 设置通知渠道的其他属性
            channel.EnableLights(true);
            channel.EnableVibration(false);

            var notificationManager = GetSystemService(NotificationService) as NotificationManager;
            notificationManager?.CreateNotificationChannel(channel);
        }
#endif
    }

    private Notification CreateNotification(string title, string message)
    {
        Intent intent = new Intent(this, typeof(MainActivity));

        PendingIntent? pendingIntent;

#if ANDROID23_0_OR_GREATER // Android 6.0 (API 23) 及以上
#pragma warning disable CA1416 // 验证平台兼容性
        pendingIntent = PendingIntent.GetActivity(
            this,
            0,
            intent,
            PendingIntentFlags.Immutable
        );
#pragma warning restore CA1416 // 验证平台兼容性

#else
    pendingIntent = PendingIntent.GetActivity(
        this,
        0,
        intent,
        PendingIntentFlags.UpdateCurrent
    );
#endif

        // 使用NotificationCompat确保向后兼容
        var builder = new NotificationCompat.Builder(this, CHANNEL_ID)
            ?.SetContentTitle(title)
            ?.SetContentText(message)
            ?.SetSmallIcon(Resource.Mipmap.appicon)
            ?.SetContentIntent(pendingIntent)
            ?.SetOngoing(true)
            ?.SetPriority(NotificationCompat.PriorityDefault)
            ?.SetVisibility(NotificationCompat.VisibilityPublic)
            ?.SetAutoCancel(false);

        return builder?.Build() ?? throw new InvalidOperationException("创建前台服务通知失败");
    }

    private void UpdateNotification(FileTransferInfo info, string? defaultMessage = null)
    {
        string title = L.Get("文件传输服务");
        string message = defaultMessage ?? L.Get("正在传输文件...");

        if (info != null)
        {
            if (info.Status == TransferStatus.Completed)
            {
                message = L.F("{0} - 传输完成", info.FileName);
            }
            else if (info.Status == TransferStatus.Failed)
            {
                message = L.F("{0} - 传输失败", info.FileName);
            }
            else
            {
                message = $"{info.FileName} - {info.ProgressPercentage}%";
            }
        }

        var notification = CreateNotification(title, message);
        var notificationManager = GetSystemService(NotificationService) as NotificationManager;
        notificationManager?.Notify(NOTIFICATION_ID, notification);
    }

    public class LocalBinder : Binder
    {
        public AndroidDataSyncForegroundService Service { get; private set; }

        public LocalBinder(AndroidDataSyncForegroundService service)
        {
            Service = service;
        }
    }
}
