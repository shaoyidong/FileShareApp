using System;
using System.Threading.Tasks;
using Aprillz.MewUI;
using FileShare.Core.Models;
using FileShare.Desktop.MewUI.Dialogs;
using FileShare.Desktop.MewUI.ViewModels;
using FileShare.Presentation.Models;
using FileShare.Presentation.Services;

namespace FileShare.Desktop.MewUI.Services;

/// <summary>
/// 应用内弹窗服务（MewUI 实现）：直接创建并显示 FileShare 的弹窗窗口。
/// </summary>
/// <remarks>
/// 传输服务的事件（收到文件请求 / 文本消息）是在网络线程上抛出来的，而 MewUI 的窗口、
/// 控件树只能在 UI 线程创建与显示：后台线程里 <c>new Window()</c> 再显示会得到一个内容空白
/// 的窗口。因此所有弹窗的创建 + 显示都统一经 <see cref="RunOnUiAsync{T}"/> / <see cref="RunOnUi"/> 调度到 UI 线程。
/// </remarks>
public sealed class AppDialogService : IAppDialogService
{
    private readonly IAppHost _appHost;
    private readonly IClipboardService _clipboardService;
    private readonly IAboutContentService _aboutContentService;
    private readonly IShellService _shellService;
    private AboutWindow? _aboutWindow;

    public AppDialogService(
        IAppHost appHost,
        IClipboardService clipboardService,
        IAboutContentService aboutContentService,
        IShellService shellService)
    {
        _appHost = appHost ?? throw new ArgumentNullException(nameof(appHost));
        _clipboardService = clipboardService ?? throw new ArgumentNullException(nameof(clipboardService));
        _aboutContentService = aboutContentService ?? throw new ArgumentNullException(nameof(aboutContentService));
        _shellService = shellService ?? throw new ArgumentNullException(nameof(shellService));
    }

    private static IDispatcher? TryGetDispatcher()
    {
        try
        {
            return Application.Current?.Dispatcher;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static void RunOnUi(Action action)
    {
        var dispatcher = TryGetDispatcher();
        if (dispatcher is null || dispatcher.IsOnUIThread)
        {
            action();
            return;
        }

        dispatcher.BeginInvoke(action);
    }

    /// <summary>在 UI 线程上执行异步弹窗逻辑；已在 UI 线程则直接执行。</summary>
    private static Task<T> RunOnUiAsync<T>(Func<Task<T>> action)
    {
        var dispatcher = TryGetDispatcher();
        if (dispatcher is null || dispatcher.IsOnUIThread)
        {
            return action();
        }

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        dispatcher.BeginInvoke(async () =>
        {
            try
            {
                var result = await action().ConfigureAwait(true);
                tcs.TrySetResult(result);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }

    /// <inheritdoc />
    public void ShowReceivedMessage(string senderName, string message)
    {
        RunOnUi(() =>
        {
            var vm = new MessageReceivedViewModel(_clipboardService);
            vm.Initialize(senderName, message);
            var window = new MessageReceivedWindow(vm);
            window.Show(_appHost.MainWindow);
        });
    }

    /// <inheritdoc />
    public Task<string?> ShowSendTextAsync(string targetDeviceName)
    {
        return RunOnUiAsync(async () =>
        {
            var vm = new SendTextViewModel();
            vm.Initialize(targetDeviceName);

            var window = new SendTextDialog(vm);
            await window.ShowDialogAsync(_appHost.MainWindow);
            return window.Accepted ? vm.Text : null;
        });
    }

    /// <inheritdoc />
    public Task<ReceiveRequestResult?> ShowReceiveRequestAsync(
        FileTransferInfo transfer,
        string senderName,
        string? saveDirectory)
    {
        ArgumentNullException.ThrowIfNull(transfer);

        // 收到文件请求的回调来自网络线程：必须切到 UI 线程再创建/显示模态确认窗，
        // 否则窗口能显示出来但内容树是空白的。
        return RunOnUiAsync(async () =>
        {
            var vm = new ReceiveRequestViewModel();
            vm.Initialize(transfer, saveDirectory, senderName);

            var window = new ReceiveRequestDialog(vm);
            await window.ShowDialogAsync(_appHost.MainWindow);
            return vm.Choice;
        });
    }

    /// <inheritdoc />
    public void ShowAbout()
    {
        RunOnUi(() =>
        {
            if (_aboutWindow is not null)
            {
                _aboutWindow.Activate();
                return;
            }

            var vm = new AboutViewModel(_aboutContentService, _shellService);
            var window = new AboutWindow(vm);
            _aboutWindow = window;
            window.Closed += () =>
            {
                if (ReferenceEquals(_aboutWindow, window))
                {
                    _aboutWindow = null;
                }
            };

            _ = window.ShowDialogAsync(_appHost.MainWindow);
        });
    }
}
