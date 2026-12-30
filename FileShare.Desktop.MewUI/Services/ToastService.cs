using System;
using System.Threading;
using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using FileShare.Presentation.Services;

namespace FileShare.Desktop.MewUI.Services;

/// <summary>
/// 独立置顶 Toast 通知（与原 Avalonia 版 AppToastWindow 一致）：
/// 无论主窗口是否可见 / 是否在后台，都弹出一个不抢焦点、不进任务栏的无边框小窗，
/// 固定在「屏幕工作区」右下角（自动避开任务栏），6 秒后自动关闭；点击卡片执行附带动作。
/// 注意：不再把卡片加到主窗口 OverlayLayer——那样只会出现在主窗口自身右下角，而不是屏幕右下角。
/// </summary>
public sealed class ToastService : IToastService
{
    private const double ToastWindowWidth = 360;
    private const double ToastMaxHeight = 240;
    private const double ScreenEdgeMarginDip = 16;
    private const int ToastSeconds = 6;

    private readonly IAppHost _appHost;

    public ToastService(IAppHost appHost)
    {
        _appHost = appHost;
    }

    public void Show(string title, string message, Action? onClick = null, string? hint = null)
    {
        _appHost.Post(() => ShowOnUiThread(title, message, onClick, hint));
    }

    private void ShowOnUiThread(string title, string message, Action? onClick, string? hint)
    {
        if (!Application.IsRunning)
        {
            return;
        }

        try
        {
            var card = BuildCard(title, message, hint);
            ShowToastWindow(card, onClick);
        }
        catch (Exception)
        {
            // Toast 只是锦上添花，失败不应影响主流程
        }
    }

    private static Border BuildCard(string title, string message, string? hint)
    {
        var titleText = new TextBlock()
            .Text(title)
            .Bold()
            .TextWrapping(TextWrapping.Wrap);

        var messageText = new TextBlock()
            .Text(message)
            .FontSize(12)
            .TextWrapping(TextWrapping.Wrap)
            .MaxHeight(80)
            .WithTheme((theme, tb) => tb.Foreground(theme.Palette.DisabledText));

        var body = new StackPanel()
            .Vertical()
            .Spacing(4)
            .Children(titleText, messageText);

        if (!string.IsNullOrEmpty(hint))
        {
            body.Children(new TextBlock()
                .Text(hint)
                .FontSize(12)
                .TextWrapping(TextWrapping.Wrap)
                .WithTheme((theme, tb) => tb.Foreground(theme.Palette.DisabledText)));
        }

        // 与原版一致的「左侧强调色竖条 + 主题化边框」通知卡片
        var accentBar = new Border()
            .Width(3)
            .Margin(0, 2, 8, 2)
            .WithTheme((theme, b) => b.Background(theme.Palette.Accent))
            .CenterVertical();

        var layout = new Grid()
            .Columns("Auto,*")
            .Children(accentBar, body.Column(1));

        return new Border()
            .Padding(12)
            .WithTheme((theme, border) =>
            {
                border.Background(theme.Palette.ContainerBackground);
                border.BorderBrush(theme.Palette.Accent);
                border.BorderThickness(theme.Metrics.ControlBorderThickness);
                border.CornerRadius(3);
            })
            .Child(layout);
    }

    /// <summary>弹出一个独立置顶小窗展示通知，并定位到屏幕工作区右下角。</summary>
    private void ShowToastWindow(Border card, Action? onClick)
    {
        var owner = _appHost.MainWindow;
        // 通知出现在主窗口所在的那块屏幕上（主窗口隐藏到托盘时仍保留上次位置）；取不到则按主屏 (0,0) 所在显示器。
        var anchorPx = GetOwnerAnchorPixels(owner);

        Window? toastWindow = null;
        var closed = false;

        card.OnMouseDown(args =>
        {
            args.Handled = true;
            try
            {
                if (!closed)
                {
                    toastWindow?.Close();
                }
            }
            catch (Exception)
            {
                // 已关闭则忽略
            }

            InvokeSafely(onClick);
        });

        toastWindow = new Window()
        {
            Title = "FileShare",
            Borderless = true,
            Topmost = true,
            ShowInTaskbar = false,
            ShowActivated = false,
            CanMinimize = false,
            CanMaximize = false,
            StartupLocation = WindowStartupLocation.Manual,
            // 固定宽度 360、高度随内容自适应（与原版 AppToastWindow Width=360 SizeToContent=Height 一致）
            WindowSize = WindowSize.FitContentHeight(ToastWindowWidth, ToastMaxHeight),
            Content = card
        };
        toastWindow.Closed += () => closed = true;

        toastWindow.Loaded += () =>
        {
            // 布局完成后才知道实际内容高度；按工作区（设备像素）右下角定位，自动避开任务栏。
            try
            {
                PositionToastAtWorkAreaCorner(toastWindow, anchorPx);
            }
            catch (Exception)
            {
                // 定位失败不致命
            }
        };

        toastWindow.Show();

        var timer = new Timer(_ =>
        {
            _appHost.Post(() =>
            {
                try
                {
                    if (!closed)
                    {
                        toastWindow.Close();
                    }
                }
                catch (Exception)
                {
                    // 已关闭则忽略
                }
            });
        }, null, TimeSpan.FromSeconds(ToastSeconds), Timeout.InfiniteTimeSpan);

        card.Tag = timer;
    }

    /// <summary>取主窗口中心附近一点（设备像素），用于查询它所在显示器的工作区。</summary>
    private static Point GetOwnerAnchorPixels(Window? owner)
    {
        if (owner is null || owner.Handle == 0)
        {
            return new Point(1, 1);
        }

        try
        {
            var position = owner.Position; // DIP
            var scale = owner.DpiScale > 0 ? owner.DpiScale : 1.0;
            var size = owner.ClientSize;
            var centerX = position.X + (size.Width > 0 ? size.Width / 2 : 100);
            var centerY = position.Y + (size.Height > 0 ? size.Height / 2 : 100);
            return new Point(centerX * scale, centerY * scale);
        }
        catch (Exception)
        {
            return new Point(1, 1);
        }
    }

    private static void PositionToastAtWorkAreaCorner(Window toastWindow, Point anchorPx)
    {
        var workArea = ScreenHelper.GetWorkAreaForPoint(anchorPx);
        if (workArea.Width <= 0 || workArea.Height <= 0)
        {
            // 平台无法上报工作区时退回主屏 (0,0) 查询一次
            workArea = ScreenHelper.GetWorkAreaForPoint(new Point(1, 1));
        }

        if (workArea.Width <= 0 || workArea.Height <= 0)
        {
            return;
        }

        var scale = toastWindow.DpiScale > 0 ? toastWindow.DpiScale : 1.0;
        var widthPx = (toastWindow.ClientSize.Width > 0 ? toastWindow.ClientSize.Width : ToastWindowWidth) * scale;
        var heightPx = (toastWindow.ClientSize.Height > 0 ? toastWindow.ClientSize.Height : 80) * scale;
        // WSLg 的 X11 根窗口不暴露 Windows 任务栏的 _NET_WORKAREA/struts，工作区等于整个屏幕；
        // 若直接贴底，Toast 会被 Windows 任务栏盖住。这里在 WSL 下额外让出底部 64 DIP（真实 Linux 桌面不受影响）。
        var bottomMarginDip = ScreenEdgeMarginDip + (IsWsl() ? 64 : 0);
        var marginPx = ScreenEdgeMarginDip * scale;
        var bottomMarginPx = bottomMarginDip * scale;

        var left = (int)Math.Round(workArea.Right - widthPx - marginPx);
        var top = (int)Math.Round(workArea.Bottom - heightPx - bottomMarginPx);
        left = Math.Max((int)Math.Round(workArea.Left), left);
        top = Math.Max((int)Math.Round(workArea.Top), top);

        toastWindow.MoveToScreenPixels(left, top);
    }

    private static bool IsWsl()
    {
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        try
        {
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WSL_DISTRO_NAME"))
                || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WSL_INTEROP")))
            {
                return true;
            }

            return File.Exists("/proc/version")
                && File.ReadAllText("/proc/version").Contains("Microsoft", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void InvokeSafely(Action? action)
    {
        try
        {
            action?.Invoke();
        }
        catch (Exception)
        {
            // 通知点击回调异常不影响主流程
        }
    }
}
