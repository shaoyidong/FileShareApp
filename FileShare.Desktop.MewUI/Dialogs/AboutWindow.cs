using System;
using System.Numerics;
using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using FileShare.Desktop.MewUI.ViewModels;
using FileShare.Desktop.MewUI.Views;
using FileShare.Presentation;
using Shyd.Prism.Localization;

namespace FileShare.Desktop.MewUI.Dialogs;

/// <summary>
/// 「关于」窗口（Qoder 风格的无边框浮动圆角卡片，与原 Avalonia 版 FileShare.Desktop 一致）：
/// 顶部关闭图标按钮、Logo / 名称 / 版本号 / 构建日期 / 署名 / 版权 / Made with、底部动态信息卡片（文案 + 二维码 + 链接）。
/// 动画：
/// 1) 鼠标在窗口内移动时，内容卡片朝鼠标所在角落轻微倾斜，像被「踩住」一角一样；指针离开 / 窗口失活后阻尼回正。
/// 2) Logo 持续自转（约 12 秒一圈），鼠标悬停在 Logo 上时缓动减速停住，移开后缓动恢复满速。
/// </summary>
public sealed partial class AboutWindow : Window
{
    private const string LogoResourceName = "FileShare.Desktop.MewUI.Assets.logo.png";

    /// <summary>最大倾斜角（度）。</summary>
    private const double MaxTiltDegrees = 1.5;

    /// <summary>Logo 自转速度（度/秒），约 12 秒一圈。</summary>
    private const double LogoRotationDegreesPerSecond = 30;

    /// <summary>悬停 / 移开时转速过渡的时间常数（秒）：越大越绵长，越小越跟手。</summary>
    private const double LogoRotationEaseSeconds = 0.35;

    /// <summary>动画帧间隔（约 60fps），倾斜复位与 Logo 自转共用。</summary>
    private static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(16);

    private readonly AboutViewModel _vm;
    private readonly TransformDecorator _tiltRoot = new() { Mode = TransformMode.Render };
    private readonly TransformDecorator _logoSpinner = new() { Mode = TransformMode.Render };

    private DispatcherTimer? _tiltResetTimer;
    private DispatcherTimer? _logoRotationTimer;
    private long _logoRotationLastTicks;
    private double _logoRotationSpeed = 1;
    private double _logoRotationAngle;

    // 当前倾斜量（-1..1，横向 / 纵向）：指针移动时直接跟随，离开后由阻尼计时器逐步归零
    private double _tiltX;
    private double _tiltY;

    // 最近一次指针在卡片坐标系里的位置，以及指针是否在窗口内（用于判断是否悬停在 Logo 上）
    private Point _pointer;
    private bool _pointerInside;

    public AboutWindow(AboutViewModel vm)
    {
        _vm = vm ?? throw new ArgumentNullException(nameof(vm));

        this.Title(Loc.Get("关于 FileShare"));
        if (UiKit.WindowIcon is { } icon)
        {
            this.Icon(icon);
        }

        // 与原版一致：无边框圆角浮动卡片（可见尺寸 336×536，相当于原版 400×600 透明窗口 Margin=32 的 TiltRoot）。
        // 注意：MewUI 0.23 的 Win32 Direct2D 后端在「逐像素透明窗口 + TransformDecorator(非单位矩阵)」组合下
        // 会丢失子树里的文字与描边（只剩图片与纯色填充），因此这里把窗口本身做成与卡片同尺寸的圆角窗口
        // （Win11 DWM 圆角 + 系统阴影），卡片铺满窗口，倾斜只作用于卡片内容，不再出现「大窗体里套小卡片被扭歪」。
        this.Borderless(true).AllowsTransparency(false).Fixed(336, 536).StartCenterOwner();
        this.WithTheme((theme, w) => w.Background(theme.Palette.WindowBackground));
        this.Loaded += () => TryEnableRoundedCorners();

        var assembly = typeof(AboutWindow).Assembly;
        const double LogoSize = 72;
        UIElement logo;
        if (assembly.GetManifestResourceInfo(LogoResourceName) is not null)
        {
            logo = new Image()
                .Source(ImageSource.FromResource(assembly, LogoResourceName))
                .Size(LogoSize, LogoSize)
                .HorizontalAlignment(HorizontalAlignment.Center);
            // Logo 用单独的 TransformDecorator 包裹：Render 模式的变换不参与布局，占位与交互都不变
            _logoSpinner.Width = LogoSize;
            _logoSpinner.Height = LogoSize;
        }
        else
        {
            logo = new TextBlock().Text("FileShare").FontSize(24).Bold().Center();
        }
        _logoSpinner.Child = logo;
        _logoSpinner.HorizontalAlignment = HorizontalAlignment.Center;
        ApplyLogoTransform();

        // ----- 产品标识：Logo / 名称 / 版本 / 构建日期 / 署名 / 版权 / Made with -----
        var identity = new StackPanel()
            .Vertical()
            .HorizontalAlignment(HorizontalAlignment.Center)
            .VerticalAlignment(VerticalAlignment.Center)
            .Children(
                _logoSpinner,
                new TextBlock().Text(vm.AppName).FontSize(22).Bold().CenterHorizontal().Margin(0, 10, 0, 0),
                UiKit.Caption(Loc.Get("局域网传输")).CenterHorizontal());

        var info = new Grid()
            .Columns("Auto,Auto")
            .Rows("Auto,Auto,Auto,Auto,Auto")
            .HorizontalAlignment(HorizontalAlignment.Center)
            .Margin(0, 14, 0, 0);
        info.Children(
            UiKit.Caption(Loc.Get("版本号")),
            ValueText(vm.Version).Column(1).Margin(10, 0, 0, 0),
            UiKit.Caption(Loc.Get("构建日期")).Row(1).Margin(0, 4, 0, 0),
            ValueText(vm.BuildDate).Row(1).Column(1).Margin(10, 4, 0, 0),
            new TextBlock()
                .TextAlignment(TextAlignment.Center).TextWrapping(TextWrapping.Wrap)
                .Bind(TextBlock.TextProperty, vm, x => x.Developer, mode: BindingMode.OneWay)
                .Row(2).ColumnSpan(2).HorizontalAlignment(HorizontalAlignment.Center).Margin(0, 4, 0, 0),
            new TextBlock()
                .TextAlignment(TextAlignment.Center).TextWrapping(TextWrapping.Wrap).FontSize(12)
                .WithTheme((theme, t) => t.Foreground(theme.Palette.DisabledText))
                .Bind(TextBlock.TextProperty, vm, x => x.Copyright, mode: BindingMode.OneWay)
                .Row(3).ColumnSpan(2).HorizontalAlignment(HorizontalAlignment.Center).Margin(0, 4, 0, 0),
            new TextBlock()
                .Text("Made with Aprillz.MewUI 0.23")
                .FontSize(12)
                .Row(4)
                .ColumnSpan(2)
                .CenterHorizontal()
                .Margin(0, 6, 0, 0)
                .WithTheme((theme, tb) => tb.Foreground(theme.Palette.DisabledText)));

        identity.Children(info);

        // ----- 动态信息区：内容来自 数据目录/about.json 或远程配置，发布后无需重新编译即可更换 -----
        var dynamicCard = BuildDynamicCard(vm);

        var cardGrid = new Grid()
            .Rows("Auto,*,Auto")
            .Margin(20, 12, 20, 16);
        cardGrid.Children(
            BuildCloseRow().Row(0),
            identity.Row(1),
            dynamicCard.Row(2));

        var card = new Border()
            .CornerRadius(12)
            .WithTheme((theme, border) =>
            {
                border.Background(theme.Palette.WindowBackground);
                border.BorderBrush(theme.Palette.ControlBorder);
                border.BorderThickness(theme.Metrics.ControlBorderThickness);
            })
            .Child(cardGrid);

        // 窗口本身与卡片同尺寸（DWM 负责圆角与系统阴影），TransformDecorator 直接作用在卡片上。
        _tiltRoot.Child = card;
        Content = _tiltRoot;

        // 鼠标在窗口内移动：按相对卡片的坐标换算倾斜量；鼠标在哪一角，哪一角就像被按住一样向后沉
        this.OnMouseMove(args => UpdateTilt(args.GetPosition(_tiltRoot)));
        // 指针离开窗口 / 窗口失活：阻尼回正
        this.OnMouseLeave(_ =>
        {
            _pointerInside = false;
            StartTiltReset();
        });
        this.OnDeactivated(() =>
        {
            _pointerInside = false;
            StartTiltReset();
        });

        _logoRotationLastTicks = Environment.TickCount64;
        _logoRotationTimer = new DispatcherTimer(FrameInterval);
        _logoRotationTimer.Tick += OnLogoTick;
        _logoRotationTimer.Start();

        Closed += () =>
        {
            _tiltResetTimer?.Stop();
            _logoRotationTimer?.Stop();
            _logoRotationTimer?.Dispose();
            _tiltResetTimer?.Dispose();
            _logoRotationTimer = null;
            _tiltResetTimer = null;
            // VM 持有关于内容服务的静态事件订阅，窗口关闭时退订，避免窗口被服务持有
            _vm.Dispose();
        };
    }

    // ---------------- 界面构建 ----------------

    private static TextBlock ValueText(string text) => new TextBlock().Text(text).SemiBold();

    
    private Grid BuildCloseRow()
    {
        var close = UiKit.IconButton(FluentUI.dismiss_24_regular, Close, Loc.Get("关闭"), 14)
            .Padding(2)
            .Column(1);
        var row = new Grid().Columns("*,Auto");
        row.Children(close);
        return row;
    }

    private static Border BuildDynamicCard(AboutViewModel vm)
    {
        var headline = new TextBlock()
            .TextAlignment(TextAlignment.Center)
            .TextWrapping(TextWrapping.Wrap)
            .Bold()
            .WithTheme((theme, tb) => tb.Foreground(theme.Palette.Accent))
            .Bind(TextBlock.TextProperty, vm, x => x.Headline, mode: BindingMode.OneWay)
            .Bind(UIElement.IsVisibleProperty, vm, x => x.HasHeadline, mode: BindingMode.OneWay);

        var subtitle = new TextBlock()
            .TextAlignment(TextAlignment.Center)
            .TextWrapping(TextWrapping.Wrap)
            .WithTheme((theme, tb) => tb.Foreground(theme.Palette.DisabledText))
            .Bind(TextBlock.TextProperty, vm, x => x.Subtitle, mode: BindingMode.OneWay)
            .Bind(UIElement.IsVisibleProperty, vm, x => x.HasSubtitle, mode: BindingMode.OneWay);

        var qr = new Image()
            .StretchMode(Stretch.Uniform)
            .Bind(Image.SourceProperty, vm, x => x.QrImage, mode: BindingMode.OneWay);
        var qrBox = new Border()
            .Width(150)
            .Height(150)
            .Background(Color.FromArgb(255, 255, 255, 255))
            .CornerRadius(6)
            .Padding(2)
            .Margin(0, 8, 0, 0)
            .HorizontalAlignment(HorizontalAlignment.Center)
            .Child(qr)
            .Bind(UIElement.IsVisibleProperty, vm, x => x.HasQrImage, mode: BindingMode.OneWay);

        var linkText = new TextBlock()
            .WithTheme((theme, tb) => tb.Foreground(theme.Palette.Accent))
            .Bind(TextBlock.TextProperty, vm, x => x.LinkText, mode: BindingMode.OneWay);
        var link = new Button()
            .Content(linkText)
            .Background(Color.FromArgb(0, 0, 0, 0))
            .BorderThickness(0)
            .Margin(0, 8, 0, 0)
            .HorizontalAlignment(HorizontalAlignment.Center)
            .ToolTip(Loc.Get("打开链接"))
            .OnClick(() =>
            {
                if (vm.OpenLinkCommand.CanExecute(null))
                {
                    vm.OpenLinkCommand.Execute(null);
                }
            })
            .Bind(UIElement.IsVisibleProperty, vm, x => x.HasLink, mode: BindingMode.OneWay);

        var stack = new StackPanel()
            .Vertical()
            .Spacing(3)
            .Children(headline, subtitle, qrBox, link);

        return UiKit.Card(stack, 12)
            .Padding(14, 8)
            .Margin(0, 10, 0, 0);
    }

    // ---------------- 倾斜与旋转动画 ----------------

    /// <summary>鼠标位置 → 倾斜量（-1 左/上 … +1 右/下）。</summary>
    private void UpdateTilt(Point point)
    {
        _pointer = point;
        _pointerInside = true;

        var bounds = _tiltRoot.Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        var nx = Math.Clamp(point.X / bounds.Width * 2 - 1, -1, 1);
        var ny = Math.Clamp(point.Y / bounds.Height * 2 - 1, -1, 1);

        _tiltResetTimer?.Stop();
        _tiltX = nx;
        _tiltY = ny;
        ApplyTiltTransform();
    }

    /// <summary>
    /// 把当前倾斜量应用到内容卡片。
    /// MewUI 只有 2D 仿射变换（无 Matrix4x4 透视），这里按原版 Rotate3DTransform(1.5°, PerspectiveDistance=600)
    /// 在卡片四角产生的实际像素位移量（约 2px）折算成极小的错切角：只让卡片看起来轻轻侧倾，
    /// 不再叠加旋转 / 缩放 / 平移，避免整张卡片连同文字像被扭成平行四边形。
    /// </summary>
    private void ApplyTiltTransform()
    {
        var nx = _tiltX;
        var ny = _tiltY;
        if (Math.Abs(nx) < 0.0001 && Math.Abs(ny) < 0.0001)
        {
            _tiltRoot.Transform = Matrix3x2.Identity;
            return;
        }

        // 原版透视：卡片半宽 168、半高 268、PerspectiveDistance=600、最大角 1.5°，
        // 远/近边相对缩放约 ±0.74% → 角点位移约 2px、对边斜率约 0.68°，约为 1.5° 的 0.45 倍。
        const double PerspectiveFactor = 0.45;
        var tiltRad = MaxTiltDegrees * Math.PI / 180.0 * PerspectiveFactor;
        var skewX = (float)(ny * tiltRad);
        var skewY = (float)(nx * tiltRad);

        _tiltRoot.Transform = Matrix3x2.CreateSkew(skewX, skewY);
    }

    /// <summary>指针离开后用阻尼步进把倾斜量归零。</summary>
    private void StartTiltReset()
    {
        if (_tiltX == 0 && _tiltY == 0)
        {
            return;
        }

        if (_tiltResetTimer is null)
        {
            _tiltResetTimer = new DispatcherTimer(FrameInterval);
            _tiltResetTimer.Tick += OnTiltResetTick;
        }

        _tiltResetTimer.Start();
    }

    private void OnTiltResetTick()
    {
        if (Math.Abs(_tiltX) < 0.015 && Math.Abs(_tiltY) < 0.015)
        {
            _tiltX = 0;
            _tiltY = 0;
            ApplyTiltTransform();
            _tiltResetTimer?.Stop();
            return;
        }

        _tiltX *= 0.8;
        _tiltY *= 0.8;
        ApplyTiltTransform();
    }

    /// <summary>
    /// 按真实经过时间推进 Logo 角度；转速用指数缓动逼近目标（悬停 0 / 常态 1），
    /// 与帧率无关，掉帧也不会抖；角度取模 360，长时间运行不会有浮点精度漂移。
    /// </summary>
    private void OnLogoTick()
    {
        var now = Environment.TickCount64;
        var elapsed = (now - _logoRotationLastTicks) / 1000.0;
        _logoRotationLastTicks = now;

        // 窗口从后台恢复 / 调试暂停后跳过的巨大步进不参与推进，避免图标瞬移
        if (elapsed <= 0 || elapsed > 0.25)
        {
            return;
        }

        // 是否悬停在 Logo 上：用窗口鼠标移动事件记录的位置与 Logo 中心（换算到卡片坐标）比较。
        // 不依赖 MouseEnter/IsMouseOver：Image 被子级包裹时这些状态在 TransformDecorator 下不可靠。
        var hovered = false;
        if (_pointerInside && _logoSpinner.Bounds.Width > 0)
        {
            var center = _logoSpinner.TranslatePoint(
                new Point(_logoSpinner.Bounds.Width / 2, _logoSpinner.Bounds.Height / 2), _tiltRoot);
            var dx = _pointer.X - center.X;
            var dy = _pointer.Y - center.Y;
            hovered = dx * dx + dy * dy <= 40 * 40;
        }
        var target = hovered ? 0.0 : 1.0;
        var ease = 1.0 - Math.Exp(-elapsed / LogoRotationEaseSeconds);
        _logoRotationSpeed += (target - _logoRotationSpeed) * ease;

        // 足够接近目标就吸附：悬停时真正停住，移开后回到满速
        if (Math.Abs(_logoRotationSpeed - target) < 0.001)
        {
            _logoRotationSpeed = target;
        }

        if (_logoRotationSpeed <= 0)
        {
            return;
        }

        _logoRotationAngle =
            (_logoRotationAngle + LogoRotationDegreesPerSecond * _logoRotationSpeed * elapsed) % 360.0;
        ApplyLogoTransform();
    }

    private void ApplyLogoTransform()
    {
        _logoSpinner.Transform = Matrix3x2.CreateRotation((float)(_logoRotationAngle * Math.PI / 180.0));
    }

    // ---------------- Win11 圆角窗口 ----------------

    /// <summary>在不透明无边框窗口上启用 Windows 11 的 DWM 圆角（旧系统上静默跳过）。</summary>
    private void TryEnableRoundedCorners()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            var hwnd = FindOwnWindow(Title ?? string.Empty);
            if (hwnd == 0)
            {
                return;
            }

            const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
            const int DWMWCP_ROUND = 2;
            var preference = DWMWCP_ROUND;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref preference, sizeof(int));
        }
        catch (Exception)
        {
            // 旧系统 / 无 DWM：保持直角即可
        }
    }

    private static nint FindOwnWindow(string title)
    {
        nint found = 0;
        var pid = (uint)Environment.ProcessId;
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var windowPid);
            if (windowPid != pid)
            {
                return true;
            }

            var buffer = new System.Text.StringBuilder(256);
            _ = GetWindowText(h, buffer, buffer.Capacity);
            if (buffer.ToString() == title)
            {
                found = h;
                return false;
            }

            return true;
        }, 0);
        return found;
    }

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool EnumWindows(EnumWindowsProc callback, nint lParam);

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int GetWindowText(nint hwnd, System.Text.StringBuilder buffer, int maxCount);

    [System.Runtime.InteropServices.LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
}