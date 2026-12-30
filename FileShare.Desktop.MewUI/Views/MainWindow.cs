using System;
using System.Collections.Generic;
using System.ComponentModel;
using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using Aprillz.MewUI.Platform;
using FileShare.Core.Services;
using FileShare.Desktop.MewUI.Helpers;
using FileShare.Desktop.MewUI.Services;
using FileShare.Desktop.MewUI.ViewModels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Shyd.Prism.Localization;
using FileShare.Presentation.Services;
using FileShare.Presentation.Helpers;

namespace FileShare.Desktop.MewUI.Views;

/// <summary>
/// 主窗口：承载主界面 / 历史 / 设置三页切换、标题栏绑定、关闭到托盘 / 最小化到托盘。
/// </summary>
public sealed class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly IAppHost _appHost;
    private readonly IUiPreferencesService _preferences;
    private readonly ITrayService _trayService;
    private readonly IFileShareServiceManager _serviceManager;
    private readonly ILogger<MainWindow> _logger;
    private readonly Border _pageHost = new();
    private bool _allowClose;
    private bool _rebuildScheduled;
    private bool _closed;

    public MainWindow(
        MainViewModel vm,
        IAppHost appHost,
        IUiPreferencesService preferences,
        ITrayService trayService,
        IFileShareServiceManager serviceManager,
        ILogger<MainWindow>? logger = null)
    {
        _vm = vm ?? throw new ArgumentNullException(nameof(vm));
        _appHost = appHost ?? throw new ArgumentNullException(nameof(appHost));
        _preferences = preferences ?? throw new ArgumentNullException(nameof(preferences));
        _trayService = trayService ?? throw new ArgumentNullException(nameof(trayService));
        _serviceManager = serviceManager ?? throw new ArgumentNullException(nameof(serviceManager));
        _logger = logger ?? NullLogger<MainWindow>.Instance;

        this.Title(vm.WindowTitle);
        if (UiKit.WindowIcon is { } icon)
        {
            this.Icon(icon);
        }

        this.Resizable(1080, 700, minWidth: 940, minHeight: 580);
        this.StartCenterScreen();
        Content = _pageHost;

        // 拖拽发送：与原版 MainView.axaml.cs 一致，接受从资源管理器拖入的文件 / 文件夹
        this.AllowDrop(true);
        this.OnDragOver(args =>
        {
            if (args.Data.TryGetData(DataFormats.StorageItems, out IReadOnlyList<string>? paths) && paths is { Count: > 0 })
            {
                args.Effect = DragDropEffects.Copy;
                args.Accepted = true;
            }
        });
        this.OnDrop(args =>
        {
            if (args.Data.TryGetData(DataFormats.StorageItems, out IReadOnlyList<string>? paths) && paths is { Count: > 0 })
            {
                _logger.LogInformation("拖拽发送: 接收 {Count} 个文件/文件夹", paths!.Count);
                args.Effect = DragDropEffects.Copy;
                args.Accepted = true;
                var dropped = paths.ToArray();
                _ = _vm.HandleDroppedPathsAsync(dropped).ContinueWith(
                    t => _logger.LogError(t.Exception, "[Drop] 处理拖入文件失败"),
                    System.Threading.Tasks.TaskContinuationOptions.OnlyOnFaulted);
            }
        });

        _vm.PropertyChanged += OnViewModelPropertyChanged;
        _vm.ViewsRefreshRequested += ScheduleRebuildPage;
        this.Loaded += OnLoaded;
        this.Closing += OnClosing;
        this.Closed += OnClosed;
        this.WindowStateChanged += OnWindowStateChanged;

        RebuildPage();
    }

    private void OnLoaded()
    {
        // 在 UI 线程运行后再捕获同步上下文与主窗口引用
        (_appHost as AppHost)?.AttachMainWindow(this);

        // 与桌面版一致：启用了「最小化到托盘 / 关闭到托盘」时，程序一启动就在托盘显示图标
        // （此时消息循环已运行，托盘图标才能真正创建出来）
        var prefs = _preferences.Current;
        _trayService.SetVisible(prefs.MinimizeToTray || prefs.CloseToTray);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.CurrentPage))
        {
            ScheduleRebuildPage();
        }
        else if (e.PropertyName == nameof(MainViewModel.WindowTitle))
        {
            Title = _vm.WindowTitle;
        }
    }

    /// <summary>
    /// 把页面重建推迟到当前 UI 事件处理结束后执行。
    /// MewUI 0.23 的 VisualTree 使用静态共享遍历栈（不可重入）：按钮点击 / 下拉框选择 / 语言切换事件
    /// 仍在遍历或修改视觉树时，如果同步替换 PageHost.Child，会破坏遍历栈并抛出 ArgumentOutOfRangeException，
    /// 表现为切换语言保存后主窗口空白。这里用 Dispatcher.BeginInvoke 异步排队并合并多次请求。
    /// </summary>
    private void ScheduleRebuildPage()
    {
        if (_closed || _rebuildScheduled)
        {
            return;
        }

        _rebuildScheduled = true;
        void Run()
        {
            _rebuildScheduled = false;
            if (!_closed)
            {
                RebuildPage();
            }
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            RebuildPage();
            _rebuildScheduled = false;
            return;
        }

        dispatcher.BeginInvoke(Run);
    }

    private void RebuildPage()
    {
        try
        {
            UIElement content = _vm.CurrentPage switch
            {
                NavigationPages.History when _vm.History is { } history => new HistoryView(history),
                NavigationPages.Settings when _vm.Settings is { } settings => new SettingsView(settings),
                _ => new MainView(_vm)
            };

            _pageHost.Child = content;
            _logger.LogInformation("页面已重建: {Page} (语言 {Language})", _vm.CurrentPage, Loc.LanguageCode);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "重建页面失败: {Page}", _vm.CurrentPage);
        }
    }

    private void OnClosing(ClosingEventArgs e)
    {
        if (_allowClose || _appHost.IsExiting || _trayService.IsExiting)
        {
            return;
        }

        var prefs = _preferences.Current;
        if (prefs.CloseToTray)
        {
            // 先尝试确保托盘图标真的创建出来，再决定是否拦截关闭；
            // 如果托盘创建失败还取消关闭，窗口会消失且没有任何入口可以恢复。
            _trayService.SetVisible(true);
            if (_trayService.IsAvailable)
            {
                e.Cancel = true;
                _appHost.HideMainWindowToTray();
                return;
            }

            _logger.LogWarning("托盘不可用，关闭窗口将直接退出应用");
        }

        _allowClose = true;
        _appHost.IsExiting = true;
    }

    private void OnWindowStateChanged(WindowState state)
    {
        if (state != WindowState.Minimized || _appHost.IsExiting || _trayService.IsExiting)
        {
            return;
        }

        if (_preferences.Current.MinimizeToTray)
        {
            _trayService.SetVisible(true);
            if (_trayService.IsAvailable)
            {
                _appHost.HideMainWindowToTray();
            }
            else
            {
                _logger.LogWarning("托盘不可用，最小化时保持任务栏窗口");
            }
        }
    }

    private void OnClosed()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        _logger.LogInformation("主窗口已关闭，开始停止后台服务");
        ExitWatchdog.Arm(ExitWatchdog.DefaultDelayMs);

        _vm.PropertyChanged -= OnViewModelPropertyChanged;
        _vm.ViewsRefreshRequested -= ScheduleRebuildPage;

        (_appHost as AppHost)?.DetachMainWindow();

        try
        {
            var stopTask = _serviceManager.StopServicesAsync();
            _ = stopTask.ContinueWith(
                t =>
                {
                    if (t.IsFaulted)
                    {
                        _logger.LogWarning(t.Exception, "停止后台服务失败");
                    }
                    else
                    {
                        _logger.LogInformation("后台服务已停止");
                    }
                },
                System.Threading.CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "停止服务失败");
        }

        try
        {
            _trayService.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "释放托盘失败");
        }

        Application.Shutdown();
    }
}
