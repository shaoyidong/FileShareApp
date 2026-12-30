using System;
using System.Threading;
using System.Threading.Tasks;
using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using FileShare.Presentation.Helpers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FileShare.Desktop.MewUI.Services;

/// <summary>
/// 应用宿主抽象：主窗口引用、UI 线程上下文、应用到前台的入口。
/// 替代 Avalonia 版的 IClassicDesktopStyleApplicationLifetime。
/// </summary>
public interface IAppHost
{
    /// <summary>主窗口（应用启动后赋值）。</summary>
    Window? MainWindow { get; set; }

    /// <summary>UI 线程同步上下文（主窗口创建时捕获）。</summary>
    SynchronizationContext? UiContext { get; }

    /// <summary>主窗口是否处于后台（隐藏到托盘或最小化）。</summary>
    bool IsMainWindowBackground { get; }

    /// <summary>应用是否正在退出（关闭到托盘的例外判断）。</summary>
    bool IsExiting { get; set; }

    /// <summary>把主窗口唤到前台（通知点击、托盘恢复共用）。</summary>
    void ActivateMainWindow();

    /// <summary>隐藏主窗口到托盘（记录窗口已隐藏，之后可再次 Show）。</summary>
    void HideMainWindowToTray();

    /// <summary>退出应用（释放服务并结束消息循环）。</summary>
    void ExitApplication();

    /// <summary>把动作投递到 UI 线程（异步，不阻塞调用线程）。</summary>
    void Post(Action action);
}

/// <summary><see cref="IAppHost"/> 的 MewUI 实现。</summary>
/// <remarks>
/// 注意：MewUI 的 <see cref="Window.IsVisible"/> 继承自 <c>UIElement</c>，表示元素自身的可见性属性，
/// 调用 <see cref="Window.Hide"/> 隐藏窗口后它仍然是 true，<b>不能</b>用来判断窗口是否被藏到了托盘。
/// 这里用 <see cref="_hiddenToTray"/> 显式记录窗口的显示/隐藏状态，恢复时据此调用
/// <see cref="Window.Show(Window?)"/> 重新显示窗口。
/// </remarks>
public sealed class AppHost : IAppHost
{
    private readonly ILogger<AppHost> _logger;
    private readonly LateBoundUiSynchronizationContext _uiSynchronizationContext = new();
    private SynchronizationContext? _uiContext;
    private volatile bool _hiddenToTray;

    public AppHost(ILogger<AppHost>? logger = null)
    {
        _logger = logger ?? NullLogger<AppHost>.Instance;
    }

    /// <inheritdoc />
    public Window? MainWindow { get; set; }

    /// <inheritdoc />
    public SynchronizationContext? UiContext => _uiContext;

    /// <summary>
    /// 供 DI 使用的延迟绑定 UI 同步上下文：服务容器创建时即可注入，
    /// 待主窗口 Loaded 捕获真实 UI 上下文后由 <see cref="AttachMainWindow"/> 绑定。
    /// </summary>
    public SynchronizationContext UiSynchronizationContext => _uiSynchronizationContext;

    /// <summary>在主窗口创建 / Loaded 时调用：捕获 UI 线程上下文与主窗口引用。</summary>
    public void AttachMainWindow(Window window)
    {
        MainWindow = window;
        _hiddenToTray = false;
        var context = SynchronizationContext.Current;
        if (context is null)
        {
            try
            {
                // 主窗口工厂在 Run() 内部执行时 Application.Current 可能尚未就绪
                context = Application.Current?.Dispatcher as SynchronizationContext;
            }
            catch (InvalidOperationException)
            {
                // 等待 Loaded 时再捕获
            }
        }

        if (context is not null)
        {
            _uiContext = context;
            _uiSynchronizationContext.Bind(context);
        }
    }

    /// <summary>主窗口关闭后调用：解除引用，避免后续再尝试恢复已关闭的窗口。</summary>
    public void DetachMainWindow()
    {
        _hiddenToTray = false;
        MainWindow = null;
    }

    /// <inheritdoc />
    public bool IsMainWindowBackground
    {
        get
        {
            var window = MainWindow;
            return window is null || _hiddenToTray || window.WindowState == WindowState.Minimized;
        }
    }

    /// <inheritdoc />
    public bool IsExiting { get; set; }

    /// <inheritdoc />
    public void ActivateMainWindow()
    {
        RunOnUiThread(() =>
        {
            var window = MainWindow;
            if (window is null)
            {
                return;
            }

            try
            {
                // MewUI 窗口 Hide 之后 IsVisible 仍为 true，必须用自己记录的状态判断是否需要 Show
                if (_hiddenToTray)
                {
                    _hiddenToTray = false;
                    window.Show();
                }

                if (window.WindowState == WindowState.Minimized)
                {
                    window.WindowState = WindowState.Normal;
                }

                window.Activate();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "恢复主窗口失败");
            }
        });
    }

    /// <inheritdoc />
    public void HideMainWindowToTray()
    {
        RunOnUiThread(() =>
        {
            var window = MainWindow;
            if (window is null)
            {
                return;
            }

            try
            {
                _hiddenToTray = true;
                window.Hide();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "隐藏主窗口到托盘失败");
            }
        });
    }

    /// <inheritdoc />
    public void ExitApplication()
    {
        IsExiting = true;
        _logger.LogInformation("开始退出应用");

        // 兜底看门狗：正常情况下进程会在数百毫秒内退出；只有清理阶段真的卡死时才触发。
        // Windows 给足优雅停止传输的 3 秒等待时间；Linux 保持原有的 2 秒（MewUI X11 后端清理可能卡在 gsettings）。
        ExitWatchdog.Arm(ExitWatchdog.DefaultDelayMs);

        RunOnUiThread(() =>
        {
            try
            {
                Application.Shutdown();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "关闭应用消息循环失败");
            }
        });
    }

    /// <inheritdoc />
    public void Post(Action action)
    {
        var context = _uiContext;
        if (context is not null && SynchronizationContext.Current != context)
        {
            context.Post(_ => action(), null);
        }
        else
        {
            action();
        }
    }

    private void RunOnUiThread(Action action)
    {
        var context = _uiContext;
        if (context is not null && SynchronizationContext.Current != context)
        {
            context.Post(_ => action(), null);
        }
        else
        {
            action();
        }
    }
}