#if ANDROID
using Android.Content;
using Android.OS;
using FileShare.Mobile.Platforms.Android;

namespace FileShare.Mobile.Services;

public class AndroidFileTransferForegroundService : IFileTransferForegroundService
{
    private readonly Lock _sync = new();
    private static AndroidFileTransferForegroundService? _current;
    private bool _isServiceStarted;
    private bool _isForegroundStarted;
    private bool _stopPending;
    private int _generation;

    public AndroidFileTransferForegroundService()
    {
        _current = this;
    }

    /// <summary>
    /// 启动传输前台服务。多文件并发发送时会被发送批次和多个传输事件同时调用，
    /// 必须幂等且线程安全，避免重复 startForegroundService 引发的启动超时崩溃。
    /// </summary>
    public Task StartServiceAsync()
    {
        lock (_sync)
        {
            // 递增代数用于取消尚未执行的延迟停止，同时保证并发调用只真正启动一次
            _generation++;
            _stopPending = false;
            if (_isServiceStarted)
            {
                return Task.CompletedTask;
            }

            _isServiceStarted = true;
            _isForegroundStarted = false;
            var context = Android.App.Application.Context;
            var intent = new Intent(context, typeof(AndroidDataSyncForegroundService));
            if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
            {
#pragma warning disable CA1416 // 验证平台兼容性
                context.StartForegroundService(intent);
#pragma warning restore CA1416 // 验证平台兼容性
            }
            else
            {
                context.StartService(intent);
            }
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// 停止传输前台服务。服务尚未进入 OnStartCommand 调用 StartForeground 前只记录停止请求，
    /// 等 <see cref="NotifyForegroundStarted"/> 后再真正停止；否则系统会判定前台服务未及时启动而杀掉进程。
    /// </summary>
    public void StopService()
    {
        int? stopGeneration;
        lock (_sync)
        {
            if (!_isServiceStarted)
            {
                return;
            }

            if (!_isForegroundStarted)
            {
                _stopPending = true;
                return;
            }

            _isServiceStarted = false;
            _isForegroundStarted = false;
            _stopPending = false;
            stopGeneration = ++_generation;
        }

        ScheduleStop(stopGeneration.Value);
    }

    /// <summary>由前台服务在调用 StartForeground 后通知，此时允许安全停止或响应挂起的停止请求。</summary>
    internal static void NotifyForegroundStarted()
    {
        _current?.HandleForegroundStarted();
    }

    /// <summary>由前台服务在真正销毁时通知，避免后续发送误以为服务仍在运行。</summary>
    internal static void NotifyServiceDestroyed()
    {
        _current?.HandleServiceDestroyed();
    }

    private void HandleForegroundStarted()
    {
        int? stopGeneration;
        lock (_sync)
        {
            _isServiceStarted = true;
            _isForegroundStarted = true;
            if (!_stopPending)
            {
                return;
            }

            _stopPending = false;
            _isServiceStarted = false;
            _isForegroundStarted = false;
            stopGeneration = ++_generation;
        }

        ScheduleStop(stopGeneration.Value);
    }

    private void HandleServiceDestroyed()
    {
        lock (_sync)
        {
            _isServiceStarted = false;
            _isForegroundStarted = false;
            _stopPending = false;
        }
    }

    private void ScheduleStop(int generation)
    {
        var context = Android.App.Application.Context;
        var intent = new Intent(context, typeof(AndroidDataSyncForegroundService));
        MainThread.BeginInvokeOnMainThread(() =>
        {
            lock (_sync)
            {
                // 延迟期间若重新请求启动，代数已变化，取消本次停止
                if (generation != _generation)
                {
                    return;
                }

                context.StopService(intent);
            }
        });
    }
}
#endif