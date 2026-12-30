using System;
using System.Linq;
using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using FileShare.Desktop.MewUI.ViewModels;
using FileShare.Presentation;
using Shyd.Prism.Localization;
using FileShare.Presentation.Models;

namespace FileShare.Desktop.MewUI.Views;

/// <summary>
/// 设置页（内容顺序与 Avalonia 版一致）：
/// 本机 / 接收与保存 / 安全与发现 / 并行传输 / 托盘 / LocalSend 互通 / 网页分享 / 外观 / 配置文件。
/// </summary>
public sealed class SettingsView : UserControl
{
    private readonly SettingsViewModel _vm;

    public SettingsView(SettingsViewModel vm)
    {
        _vm = vm ?? throw new ArgumentNullException(nameof(vm));
    }

    protected override Element? OnBuild()
    {
        var backButton = UiKit.IconButton(
            FluentUI.arrow_left_24_regular,
            () =>
            {
                if (_vm.BackCommand.CanExecute(null))
                {
                    _vm.BackCommand.Execute(null);
                }
            },
            Loc.Get("返回"),
            16);
        var saveButton = UiKit.AccentCommand(Loc.Get("保存"), _vm.SaveCommand);
        var aboutButton = UiKit.Command(Loc.Get("关于"), _vm.ShowAboutCommand);
        var closeButton = UiKit.Command(Loc.Get("关闭"), _vm.BackCommand);

        var statusText = new TextBlock()
            .Bind(TextBlock.TextProperty, _vm, x => x.StatusMessage, mode: BindingMode.OneWay)
            .FontSize(ThemeFontSize.Small)
            .CenterVertical()
            .TextTrimming(TextTrimming.CharacterEllipsis);

        var header = new Border()
            .Padding(8, 6)
            .WithTheme((theme, border) =>
            {
                border.Background(theme.Palette.ContainerBackground);
                border.BorderBrush(theme.Palette.ControlBorder);
                border.BorderThickness(new Thickness(0, 0, 0, theme.Metrics.ControlBorderThickness));
            })
            .Child(new StackPanel()
                .Horizontal()
                .Spacing(6)
                .VerticalAlignment(VerticalAlignment.Center)
                .Children(
                    backButton,
                    UiKit.Heading(Loc.Get("设置")).CenterVertical()));

        var footerActions = new StackPanel()
            .Horizontal()
            .Spacing(6)
            .Children(aboutButton, saveButton, closeButton);

        var footer = new Border()
            .Padding(14, 8)
            .WithTheme((theme, border) => border.Background(theme.Palette.ContainerBackground))
            .Child(new DockPanel()
                .Children(
                    footerActions.DockRight(),
                    statusText));

        var configPath = new TextBlock()
            .Bind(TextBlock.TextProperty, _vm, x => x.SettingsFilePath, mode: BindingMode.OneWay)
            .FontSize(ThemeFontSize.Small)
            .TextWrapping(TextWrapping.Wrap)
            .WithTheme((theme, tb) => tb.Foreground(theme.Palette.DisabledText));

        var configRow = new StackPanel()
            .Horizontal()
            .Spacing(2)
            .Margin(2, 0, 0, 0)
            .Children(UiKit.Caption(Loc.Get("配置文件：")), configPath);

        var content = new StackPanel()
            .Vertical()
            .Spacing(12)
            .Margin(14, 10, 14, 14)
            .Children(
                BuildBasicSection(),
                BuildReceiveSection(),
                BuildSecuritySection(),
                BuildPerformanceSection(),
                BuildTraySection(),
                BuildLocalSendSection(),
                BuildWebShareSection(),
                BuildAppearanceSection(),
                configRow);

        return new DockPanel()
            .Children(
                header.DockTop(),
                footer.DockBottom(),
                new ScrollViewer()
                    .AutoVerticalScroll()
                    .NoHorizontalScroll()
                    .Content(content));
    }

    // ---------------- 表单辅助 ----------------

    private static CheckBox Check(string text, bool initial, Action<bool> setter) =>
        new CheckBox()
            .Content(text)
            .IsChecked(initial)
            .OnCheckedChanged(setter);

    private Grid Row(string label, UIElement editor, string? hint = null) => UiKit.FormRow(label, editor, hint);

    /// <summary>左侧标签 + 右侧控件 + 控件右侧的说明文字（对齐 Avalonia 表单行）。</summary>
    private static Grid RowWithRightHint(string label, UIElement editor, string hint) =>
        new Grid()
            .Columns("150,Auto,*")
            .Spacing(8)
            .Children(
                UiKit.Caption(label).CenterVertical(),
                editor.Column(1),
                UiKit.Caption(hint).CenterVertical().Column(2));

    private StackPanel Section(string title, params UIElement[] rows) =>
        new StackPanel()
            .Vertical()
            .Spacing(10)
            .Children(UiKit.Heading(title))
            .Children(rows);

    private static Border Card(UIElement content) => UiKit.Card(content, padding: 16);

    // ---------------- 各分区 ----------------

    private Border BuildBasicSection()
    {
        var deviceName = new TextBox()
            .Bind(TextBox.TextProperty, _vm, x => x.DeviceName, mode: BindingMode.TwoWay)
            .Width(120)
            .HorizontalAlignment(HorizontalAlignment.Left);
        var port = new TextBox().Bind(TextBox.TextProperty, _vm, x => x.PortText, mode: BindingMode.TwoWay).Width(90);

        var typeOptions = _vm.DeviceTypeOptions;
        var selectedIndex = 0;
        for (var i = 0; i < typeOptions.Count; i++)
        {
            if (_vm.SelectedDeviceType is not null && typeOptions[i].Value == _vm.SelectedDeviceType!.Value)
            {
                selectedIndex = i;
                break;
            }
        }

        var typeCombo = new ComboBox()
            .Items(typeOptions, o => o.Text, o => o.Value)
            .SelectedIndex(selectedIndex)
            .OnSelectionChanged(value =>
            {
                if (value is DeviceTypeOption option)
                {
                    _vm.SelectedDeviceType = option;
                }
            })
            .Width(220)
            .HorizontalAlignment(HorizontalAlignment.Left);

        return Card(Section(
            Loc.Get("本机"),
            Row(Loc.Get("设备名称"), deviceName),
            Row(Loc.Get("设备类型"), typeCombo),
            RowWithRightHint(Loc.Get("传输端口"), port, Loc.Get("对端需能访问该 TCP 端口（默认 5330）"))));
    }

    private Border BuildReceiveSection()
    {
        var saveDir = new TextBox()
            .Bind(TextBox.TextProperty, _vm, x => x.SaveDirectory, mode: BindingMode.TwoWay)
            .Placeholder(Loc.Get("留空 = 按文件类型自动归类到图片 / 视频 / 音乐 / 文档 / 下载"));
        var dirRow = new Grid()
            .Columns("*,Auto,Auto")
            .Spacing(6)
            .Children(
                saveDir,
                UiKit.Command(Loc.Get("浏览..."), _vm.BrowseSaveDirectoryCommand).Column(1),
                UiKit.Command(Loc.Get("清除"), _vm.ClearSaveDirectoryCommand).Column(2));

        return Card(Section(
            Loc.Get("接收与保存"),
            Row(Loc.Get("保存目录"), dirRow),
            Check(Loc.Get("自动接收「收藏设备」发来的文件（Quick Save）"), _vm.AutoAcceptFromFavorites, v => _vm.AutoAcceptFromFavorites = v),
            Check(Loc.Get("同名文件直接覆盖（默认关闭：自动重命名为「xxx (1).ext」）"), _vm.OverwriteExisting, v => _vm.OverwriteExisting = v)));
    }

    private Border BuildSecuritySection()
    {
        var multicast = new StackPanel()
            .Horizontal()
            .Spacing(8)
            .Children(
                new TextBox().Bind(TextBox.TextProperty, _vm, x => x.MulticastAddress, mode: BindingMode.TwoWay).Width(150),
                UiKit.Caption(Loc.Get("端口")).CenterVertical(),
                new TextBox().Bind(TextBox.TextProperty, _vm, x => x.MulticastPortText, mode: BindingMode.TwoWay).Width(80),
                UiKit.Caption(Loc.Get("广播端口")).CenterVertical(),
                new TextBox().Bind(TextBox.TextProperty, _vm, x => x.BroadcastPortText, mode: BindingMode.TwoWay).Width(80));

        var whitelist = new TextBox()
            .Bind(TextBox.TextProperty, _vm, x => x.NetworkWhitelistText, mode: BindingMode.TwoWay)
            .Placeholder(Loc.Get("例如 192.168.1.0/24，多个用逗号分隔（留空=不限制）"));
        var blacklist = new TextBox()
            .Bind(TextBox.TextProperty, _vm, x => x.NetworkBlacklistText, mode: BindingMode.TwoWay)
            .Placeholder(Loc.Get("例如 172.17.0.0/16（VPN / 虚拟网卡）"));

        var trustedCount = new TextBlock()
            .Bind(TextBlock.TextProperty, _vm, x => x.TrustedDeviceCountText, mode: BindingMode.OneWay)
            .FontSize(ThemeFontSize.Small)
            .CenterVertical();
        var trustedActions = new StackPanel()
            .Horizontal()
            .Spacing(8)
            .Children(
                trustedCount,
                UiKit.Command(Loc.Get("刷新"), _vm.RefreshTrustedDevicesCommand),
                UiKit.Command(Loc.Get("清除全部信任记录"), _vm.ClearTrustedDevicesCommand));

        var hint = UiKit.Caption(Loc.Get("提示：广播被拦截或设备跨子网时，请用主页的「IP 直连」或「网段扫描」。"))
            .TextWrapping(TextWrapping.Wrap);

        return Card(Section(
            Loc.Get("安全与发现"),
            Check(Loc.Get("传输加密（启用 TLS，双方都开启时自动升级为加密通道）"), _vm.TlsEnabled, v => _vm.TlsEnabled = v),
            Check(Loc.Get("启用 mDNS 发现"), _vm.EnableMdns, v => _vm.EnableMdns = v),
            Check(Loc.Get("启用 UDP 组播发现"), _vm.EnableMulticast, v => _vm.EnableMulticast = v),
            Check(Loc.Get("启用 UDP 广播发现"), _vm.EnableBroadcast, v => _vm.EnableBroadcast = v),
            Row(Loc.Get("组播地址"), multicast),
            Row(Loc.Get("允许网段"), whitelist),
            Row(Loc.Get("排除网段"), blacklist),
            Row(Loc.Get("信任设备"), trustedActions),
            hint));
    }

    private Border BuildPerformanceSection() =>
        Card(Section(
            Loc.Get("并行传输"),
            RowWithRightHint(
                Loc.Get("并行传输数"),
                new TextBox().Bind(TextBox.TextProperty, _vm, x => x.ParallelTransfersText, mode: BindingMode.TwoWay).Width(60),
                Loc.Get("同时进行的文件传输数量，默认 1"))));

    private Border BuildTraySection() =>
        Card(Section(
            Loc.Get("托盘"),
            Check(Loc.Get("最小化时隐藏到系统托盘"), _vm.MinimizeToTray, v => _vm.MinimizeToTray = v),
            Check(Loc.Get("关闭窗口时隐藏到托盘（从托盘菜单退出）"), _vm.CloseToTray, v => _vm.CloseToTray = v),
            UiKit.Caption(Loc.Get("托盘不可用的桌面环境（部分 Linux）会自动退化为普通最小化。")).TextWrapping(TextWrapping.Wrap)));

    private Border BuildLocalSendSection()
    {
        var endpoint = new TextBlock()
            .Bind(TextBlock.TextProperty, _vm, x => x.LocalSendEndpointText, mode: BindingMode.OneWay)
            .WithTheme((theme, tb) => tb.Foreground(theme.Palette.Accent));

        return Card(Section(
            Loc.Get("LocalSend 互通"),
            Check(Loc.Get("启用 LocalSend 协议兼容"), _vm.LocalSendEnabled, v => _vm.LocalSendEnabled = v),
            Row(Loc.Get("端口"), new TextBox().Bind(TextBox.TextProperty, _vm, x => x.LocalSendPortText, mode: BindingMode.TwoWay).Width(90).HorizontalAlignment(HorizontalAlignment.Left)),
            Row(Loc.Get("PIN（可选）"), new TextBox().Bind(TextBox.TextProperty, _vm, x => x.LocalSendPinText, mode: BindingMode.TwoWay).Width(120).HorizontalAlignment(HorizontalAlignment.Left)),
            Row(Loc.Get("本机端点"), endpoint)));
    }

    private Border BuildWebShareSection()
    {
        var url = new TextBlock()
            .Bind(TextBlock.TextProperty, _vm, x => x.WebShareUrlText, mode: BindingMode.OneWay)
            .TextWrapping(TextWrapping.Wrap)
            .CenterVertical()
            .WithTheme((theme, tb) => tb.Foreground(theme.Palette.Accent));
        var pin = new TextBlock()
            .Bind(TextBlock.TextProperty, _vm, x => x.WebSharePinText, mode: BindingMode.OneWay)
            .Bold()
            .CenterVertical();

        var urlRow = new StackPanel()
            .Horizontal()
            .Spacing(8)
            .Children(url, UiKit.Command(Loc.Get("打开"), _vm.OpenWebShareCommand));
        var pinRow = new StackPanel()
            .Horizontal()
            .Spacing(8)
            .Children(pin, UiKit.Command(Loc.Get("重新生成"), _vm.RegenerateWebSharePinCommand));

        return Card(Section(
            Loc.Get("网页分享"),
            Check(Loc.Get("启用网页分享（无需安装 App，浏览器输入 PIN 即可上传）"), _vm.WebShareEnabled, v => _vm.WebShareEnabled = v),
            Row(Loc.Get("端口"), new TextBox().Bind(TextBox.TextProperty, _vm, x => x.WebSharePortText, mode: BindingMode.TwoWay).Width(90).HorizontalAlignment(HorizontalAlignment.Left)),
            Row(Loc.Get("访问地址"), urlRow),
            Row("PIN", pinRow)));
    }

    private Border BuildAppearanceSection()
    {
        var languageOptions = _vm.LanguageOptions;
        var selectedLanguageIndex = 0;
        for (var i = 0; i < languageOptions.Count; i++)
        {
            if (string.Equals(languageOptions[i].Code, _vm.SelectedLanguageCode, StringComparison.OrdinalIgnoreCase))
            {
                selectedLanguageIndex = i;
                break;
            }
        }

        var languageCombo = new ComboBox()
            .Items(languageOptions, o => o.Text, o => o.Code)
            .SelectedIndex(selectedLanguageIndex)
            .OnSelectionChanged(value =>
            {
                if (value is LanguageOption option)
                {
                    _vm.SelectedLanguageCode = option.Code;
                }
            })
            .Width(180);
        var languageRow = new StackPanel()
            .Horizontal()
            .Spacing(8)
            .Children(
                languageCombo,
                UiKit.Caption(Loc.Get("保存后立即生效")).CenterVertical(),
                UiKit.Command(Loc.Get("重载语言包"), _vm.ReloadLanguagesCommand));

        var options = _vm.ThemeModeOptions;
        var selectedIndex = 0;
        for (var i = 0; i < options.Count; i++)
        {
            if (string.Equals(options[i].Id, _vm.SelectedThemeMode, StringComparison.OrdinalIgnoreCase))
            {
                selectedIndex = i;
                break;
            }
        }

        var themeCombo = new ComboBox()
            .Items(options, o => o.Name, o => o.Id)
            .SelectedIndex(selectedIndex)
            .OnSelectionChanged(value =>
            {
                if (value is ThemeOption option)
                {
                    _vm.SelectedThemeMode = option.Id;
                }
            })
            .Width(200);
        var themeRow = new StackPanel()
            .Horizontal()
            .Spacing(8)
            .Children(
                themeCombo,
                UiKit.Caption(Loc.Get("保存后立即生效")).CenterVertical());

        var languagePackHint = UiKit.Caption(Loc.Get("语言包位于应用数据目录的 i18n 文件夹，可直接编辑 JSON 或新增文件来增加语言。"))
            .TextWrapping(TextWrapping.Wrap);

        return Card(Section(
            Loc.Get("外观"),
            Row(Loc.Get("界面语言"), languageRow),
            languagePackHint,
            Row(Loc.Get("界面主题"), themeRow)));
    }
}