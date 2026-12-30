using System;
using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using FileShare.Desktop.MewUI.Helpers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Shyd.Prism.Localization;
using FileShare.Presentation.Services;
using FileShare.Presentation.Helpers;

namespace FileShare.Desktop.MewUI.Services;

/// <summary>
/// 系统托盘实现：常驻图标 + 右键菜单（显示主窗口 / 隐藏到托盘 / 退出）。
/// <para>
/// Windows 使用自带的 Win7 兼容 <see cref="Win32TrayIcon"/>（Shell_NotifyIconW），
/// 不使用 MewUI 0.23 的 <see cref="TrayIcon"/>：后者的 Win32 后端直接调用
/// <c>GetDpiForWindow</c> / <c>GetSystemMetricsForDpi</c>（Windows 10 1607+），
/// 在 Windows 7 上会抛 EntryPointNotFoundException。
/// Linux / macOS 仍使用 MewUI <see cref="TrayIcon"/>。
/// </para>
/// <para>
/// 运行时按操作系统选择托盘实现；NativeAOT 会按目标 RID 折叠 <see cref="OperatingSystem"/> 判断并裁剪不可达分支。
/// </para>
/// <para>
/// 托盘图标采用懒创建：<see cref="TrayIcon.IsSupported"/> 在 <c>Application.Run()</c> 之前恒为 false，
/// 所以不能在 DI 构造阶段（主窗口工厂里）就认定托盘可用；等主窗口 Loaded（消息循环已运行）或
/// 用户打开托盘开关时再创建。创建后常驻复用，只切换可见状态。
/// </para>
/// </summary>
public sealed class TrayService : ITrayService
{
    private readonly IAppHost _appHost;
    private readonly ILogger<TrayService> _logger;

private Win32TrayIcon? _win32Tray;
    private TrayIcon? _tray;
    private Command? _showCommand;
    private Command? _hideCommand;
    private Command? _exitCommand;

    private bool _wantVisible;
    private bool _createFailed;
    private bool _disposed;

    public TrayService(IAppHost appHost, ILogger<TrayService>? logger = null)
    {
        _appHost = appHost;
        _logger = logger ?? NullLogger<TrayService>.Instance;
    }

    private static bool IsTraySupportedNow()
    {
        try
        {
            // Run 之前恒为 false；Application 尚未初始化时也可能抛 InvalidOperationException
            if (OperatingSystem.IsWindows())
            {
                // 我们的 Win32 托盘不依赖 TrayIcon.IsSupported，只要求消息循环已启动
                return Application.IsRunning;
            }

            return Application.IsRunning && TrayIcon.IsSupported;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public bool IsAvailable
    {
        get
        {
            if (_disposed || _createFailed || !TrayEnvironment.IsTrayHostLikelyPresent())
            {
                return false;
            }

return _win32Tray is not null || _tray is not null || IsTraySupportedNow();
        }
    }

    /// <summary>在 UI 线程上按需创建托盘图标；平台不支持或创建失败返回 false。</summary>
    private bool EnsureTrayCreated()
    {
        if (_disposed || _createFailed || !TrayEnvironment.IsTrayHostLikelyPresent())
        {
            return false;
        }

if (_win32Tray is not null || _tray is not null)
        {
            return true;
        }

        if (!IsTraySupportedNow())
        {
            // 消息循环还没跑起来：留给主窗口 Loaded / 用户操作时再创建
            return false;
        }

        return OperatingSystem.IsWindows()
            ? EnsureWin32TrayCreated()
            : EnsureMewTrayCreated();
    }

    private bool EnsureWin32TrayCreated()
    {
        try
        {
            var win32Tray = new Win32TrayIcon(
                ShowMainWindow,
                HideMainWindow,
                Exit,
                Loc.Get("FileShare 局域网传输"));
            _win32Tray = win32Tray;

            if (_wantVisible && !win32Tray.SetVisible(true))
            {
                _win32Tray = null;
                win32Tray.Dispose();
                _createFailed = true;
                _logger.LogWarning("创建或显示 Win32 托盘图标失败，托盘功能不可用");
                return false;
            }

            _logger.LogInformation("托盘图标已创建（Win32，可见={Visible}）", _wantVisible);
            return true;
        }
        catch (Exception ex)
        {
            _createFailed = true;
            _logger.LogWarning(ex, "创建托盘图标失败，托盘功能不可用");
            return false;
        }
    }

    private bool EnsureMewTrayCreated()
    {
        try
        {
            var tray = new TrayIcon
            {
                ToolTipText = Loc.Get("FileShare 局域网传输"),
                IsVisible = false
            };

            // 图标取自程序集嵌入资源，不依赖输出目录里的 Assets\logo.ico
            if (AppIcon.WindowIcon is { } icon)
            {
                tray.Icon = icon;
            }

            _showCommand = new Command("tray.show", Loc.Get("显示主窗口"));
            _hideCommand = new Command("tray.hide", Loc.Get("隐藏到托盘"));
            _exitCommand = new Command("tray.exit", Loc.Get("退出"));
            tray.Commands.Register(_showCommand, ShowMainWindow);
            tray.Commands.Register(_hideCommand, HideMainWindow);
            tray.Commands.Register(_exitCommand, Exit);

            tray.ContextMenu = new ContextMenu()
                .Item(Loc.Get("显示主窗口"), _showCommand)
                .Item(Loc.Get("隐藏到托盘"), _hideCommand)
                .Separator()
                .Item(Loc.Get("退出"), _exitCommand);

            tray.Click += args =>
            {
                if (args.Button == MouseButton.Left)
                {
                    ShowMainWindow();
                }
            };
            tray.DoubleClick += _ => ShowMainWindow();

            _tray = tray;

            if (_wantVisible)
            {
                tray.IsVisible = true;
            }

            _logger.LogInformation("托盘图标已创建（可见={Visible}）", _wantVisible);
            return true;
        }
        catch (Exception ex)
        {
            _createFailed = true;
            _logger.LogWarning(ex, "创建托盘图标失败，托盘功能不可用");
            return false;
        }
    }

    /// <inheritdoc />
    public void SetVisible(bool visible)
    {
        if (_disposed)
        {
            return;
        }

        _wantVisible = visible;

        if (!visible)
        {
            if (_win32Tray is not null)
            {
                try
                {
                    _win32Tray.SetVisible(false);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "隐藏托盘图标失败");
                }
            }

            if (_tray is not null)
            {
                try
                {
                    _tray.IsVisible = false;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "隐藏托盘图标失败");
                }
            }

            return;
        }

        if (!EnsureTrayCreated())
        {
            return;
        }

        if (_win32Tray is not null)
        {
            try
            {
                if (!_win32Tray.SetVisible(true))
                {
                    _createFailed = true;
                    _logger.LogWarning("显示 Win32 托盘图标失败");
                }
            }
            catch (Exception ex)
            {
                _createFailed = true;
                _logger.LogWarning(ex, "显示托盘图标失败");
            }

            return;
        }

        if (_tray is null)
        {
            return;
        }

        try
        {
            _tray.IsVisible = true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "显示托盘图标失败");
        }
    }

    /// <inheritdoc />
    public void ShowMainWindow() => _appHost.ActivateMainWindow();

    /// <inheritdoc />
    public void HideMainWindow() => _appHost.HideMainWindowToTray();

    /// <inheritdoc />
    public bool IsExiting { get; set; }

    /// <inheritdoc />
    public void Exit()
    {
        IsExiting = true;
        _wantVisible = false;

        try
        {
            _win32Tray?.SetVisible(false);
            _tray?.IsVisible = false;
        }
        catch (Exception)
        {
            // 退出阶段忽略托盘图标隐藏异常
        }

        _appHost.ExitApplication();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _win32Tray?.Dispose();
            if (_tray is not null)
            {
                _tray.IsVisible = false;
                _tray.Dispose();
            }
        }
        catch (Exception)
        {
            // 进程退出阶段忽略释放异常
        }
        finally
        {
            _win32Tray = null;
            _tray = null;
        }
    }
}
