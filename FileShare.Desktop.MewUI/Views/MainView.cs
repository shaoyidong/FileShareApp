using System;
using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using FileShare.Core.Models;
using FileShare.Desktop.MewUI.ViewModels;
using FileShare.Presentation;
using Shyd.Prism.Localization;
using FileShare.Presentation.Models;
using FileShare.Presentation.ViewModels;

namespace FileShare.Desktop.MewUI.Views;

/// <summary>
/// 主界面（对齐原 Avalonia 版 MainView.axaml）：
/// 顶部工具栏（刷新图标 / IP 直连 / 网段扫描 / 设置与历史图标按钮）、
/// 左侧 300 宽的设备与发送面板、右侧传输任务面板、底部状态栏。
/// </summary>
public sealed class MainView : UserControl
{
    private readonly MainViewModel _vm;

    public MainView(MainViewModel vm)
    {
        _vm = vm ?? throw new ArgumentNullException(nameof(vm));
    }

    protected override Element? OnBuild()
    {
        var dl = _vm.DeviceList;
        var sender = _vm.Sender;
        var tl = _vm.TransferList;

        return new Grid()
            .Rows("Auto,*,Auto")
            .Children(
                BuildToolbar().Row(0),
                new Grid()
                    .Columns("300,*")
                    .Margin(8)
                    .Children(
                        BuildDevicePane(dl, sender).Column(0).Margin(0, 0, 8, 0),
                        BuildTransferPane(tl).Column(1))
                    .Row(1),
                BuildStatusBar().Row(2));
    }

    // ---------------- 顶部工具栏 ----------------

    private Border BuildToolbar()
    {
        var dl = _vm.DeviceList;

        var refresh = UiKit.IconButton(FluentUI.arrow_sync_24_regular, () => Invoke(dl.RefreshDevicesCommand), Loc.Get("重新广播并收集设备"), 16);
        var manualBox = new TextBox()
            .Width(170)
            .Placeholder("192.168.1.20:5330")
            .Bind(TextBox.TextProperty, dl, x => x.ManualAddress);
        var connect = UiKit.Command(Loc.Get("连接"), dl.ConnectByAddressCommand)
            .MinWidth(56)
            .Bind(UIElement.IsEnabledProperty, dl, x => x.IsNotConnecting, mode: BindingMode.OneWay);
        var cidrBox = new TextBox()
            .Width(140)
            .Placeholder("192.168.1.0/24")
            .Bind(TextBox.TextProperty, dl, x => x.SubnetCidr);
        var scan = UiKit.Command(Loc.Get("扫描"), dl.ScanSubnetCommand)
            .MinWidth(56)
            .Bind(UIElement.IsVisibleProperty, dl, x => x.IsNotSubnetScanning, mode: BindingMode.OneWay);
        var stop = UiKit.Command(Loc.Get("停止"), dl.CancelSubnetScanCommand)
            .MinWidth(56)
            .Bind(UIElement.IsVisibleProperty, dl, x => x.IsSubnetScanning, mode: BindingMode.OneWay);

        var leftGroup = new StackPanel()
            .Horizontal()
            .Spacing(6)
            .VerticalAlignment(VerticalAlignment.Center)
            .Children(
                refresh,
                Separator(),
                UiKit.Caption(Loc.Get("IP 直连")).CenterVertical(),
                manualBox,
                connect,
                Separator(),
                UiKit.Caption(Loc.Get("网段扫描")).CenterVertical(),
                cidrBox,
                scan,
                stop);

        var rightGroup = new StackPanel()
            .Horizontal()
            .Spacing(4)
            .VerticalAlignment(VerticalAlignment.Center)
            .Children(
                UiKit.IconButton(FluentUI.settings_24_regular, () => Invoke(_vm.ShowSettingsCommand), Loc.Get("设置（设备名 / 保存目录 / 皮肤）"), 16),
                UiKit.IconButton(FluentUI.history_24_regular, () => Invoke(_vm.ShowHistoryCommand), Loc.Get("传输历史"), 16));

        return new Border()
            .Padding(8, 6)
            .WithTheme((theme, border) =>
            {
                border.Background(theme.Palette.ContainerBackground);
                border.BorderBrush(theme.Palette.ControlBorder);
                border.BorderThickness(new Thickness(0, 0, 0, theme.Metrics.ControlBorderThickness));
            })
            .Child(new Grid()
                .Columns("Auto,*,Auto")
                .Children(leftGroup.Column(0), rightGroup.Column(2)));
    }

    private static Border Separator() => new Border()
        .Width(1)
        .Height(20)
        .Margin(2, 0)
        .CenterVertical()
        .WithTheme((theme, border) =>
        {
            border.Background(theme.Palette.ControlBorder);
        });

    // ---------------- 底部状态栏 ----------------

    private Border BuildStatusBar()
    {
        var status = new TextBlock()
            .Bind(TextBlock.TextProperty, _vm, x => x.StatusMessage, mode: BindingMode.OneWay)
            .TextTrimming(TextTrimming.CharacterEllipsis)
            .CenterVertical();

        var scanProgress = new ProgressBar()
            .Width(160)
            .Height(10)
            .Maximum(100)
            .CenterVertical()
            .Bind(RangeBase.ValueProperty, _vm.DeviceList, x => x.SubnetScanProgress, mode: BindingMode.OneWay)
            .Bind(UIElement.IsVisibleProperty, _vm.DeviceList, x => x.IsSubnetScanning, mode: BindingMode.OneWay);

        return new Border()
            .Padding(8, 3)
            .WithTheme((theme, border) =>
            {
                border.Background(theme.Palette.ContainerBackground);
                border.BorderBrush(theme.Palette.ControlBorder);
                border.BorderThickness(new Thickness(0, theme.Metrics.ControlBorderThickness, 0, 0));
            })
            .Child(new Grid()
                .Columns("*,Auto")
                .Children(status.Column(0), scanProgress.Column(1)));
    }

    // ---------------- 左侧：设备 + 发送 ----------------

    private Border BuildDevicePane(DeviceListViewModel dl, SendViewModel sender)
    {
        var countText = UiKit.Caption(string.Empty)
            .Bind(TextBlock.TextProperty, dl, x => x.DeviceCountText, mode: BindingMode.OneWay)
            .CenterVertical();

        var header = new Grid()
            .Columns("Auto,*,Auto")
            .Children(UiKit.Heading(Loc.Get("附近设备")).Column(0), countText.Column(2));

        var deviceList = new ListBox()
            // 默认 ListBox 是固定行高（约 30dip），自定义模板更高时相邻项会重叠；改用高度随内容的行布局
            .ItemsLayout(new RowsLayout())
            .WithTheme((theme, list) =>
            {
                list.Background(Color.FromArgb(0, 0, 0, 0));
                list.BorderThickness(0);
            })
            .ItemsSource(new ItemsView<DeviceItemViewModel>(dl.Devices, d => d.DeviceName, d => d.DeviceId))
            .ItemTemplate<DeviceItemViewModel>(
                build: context =>
                {
                    var glyph = UiKit.IconText(FluentUI.desktop_24_regular, 18, accent: true)
                        .Register(context, "Glyph")
                        .CenterVertical()
                        .Column(0)
                        .Margin(0, 0, 8, 0);
                    var name = new TextBlock()
                        .Register(context, "Name")
                        .Bold()
                        .TextTrimming(TextTrimming.CharacterEllipsis);
                    var meta = new TextBlock()
                        .Register(context, "Meta")
                        .FontSize(ThemeFontSize.Small)
                        .CenterVertical()
                        .WithTheme((theme, tb) => tb.Foreground(theme.Palette.DisabledText));
                    var badgeText = new TextBlock()
                        .Text("LocalSend")
                        .FontSize(10)
                        .Foreground(Color.FromArgb(255, 255, 255, 255));
                    var badge = new Border()
                        .Register(context, "Badge")
                        .Padding(4, 0)
                        .Background(Color.FromArgb(255, 0x1F, 0x6F, 0xEB))
                        .CornerRadius(3)
                        .CenterVertical()
                        .Child(badgeText);
                    var metaRow = new StackPanel()
                        .Horizontal()
                        .Spacing(6)
                        .Margin(0, 2, 0, 0)
                        .Children(meta, badge);

                    var starOn = new TextBlock().Text("★").FontSize(16)
                        .Register(context, "StarOn")
                        .WithTheme((theme, tb) => tb.Foreground(theme.Palette.Accent));
                    var starOff = new TextBlock().Text("☆").FontSize(16)
                        .Register(context, "StarOff")
                        .WithTheme((theme, tb) => tb.Foreground(theme.Palette.DisabledText));
                    var star = new Button()
                        .Register(context, "Star")
                        .Content(new Grid().Children(starOn, starOff))
                        .Background(Color.FromArgb(0, 0, 0, 0))
                        .BorderThickness(0)
                        .CenterVertical()
                        .Column(2)
                        .Margin(6, 0, 0, 0)
                        .ToolTip(Loc.Get("收藏（可自动接收其文件）"));
                    star.OnClick(() =>
                    {
                        if (star.Tag is DeviceItemViewModel item && dl.ToggleFavoriteCommand.CanExecute(item))
                        {
                            dl.ToggleFavoriteCommand.Execute(item);
                        }
                    });

                    return new Grid()
                        .Columns("Auto,*,Auto")
                        .Padding(6, 6)
                        .Children(
                            glyph,
                            new StackPanel().Vertical().Column(1).CenterVertical().Children(name, metaRow),
                            star);
                },
                bind: (_, item, _, context) =>
                {
                    context.Get<TextBlock>("Glyph").Text = item.DeviceTypeGlyph;
                    context.Get<TextBlock>("Name").Text = item.DeviceName;
                    context.Get<TextBlock>("Meta").Text = item.MetaText;
                    context.Get<Border>("Badge").IsVisible = item.IsLocalSend;

                    var star = context.Get<Button>("Star");
                    var starOn = context.Get<TextBlock>("StarOn");
                    var starOff = context.Get<TextBlock>("StarOff");
                    star.Tag = item;

                    void Refresh()
                    {
                        star.IsVisible = item.CanFavorite;
                        starOn.IsVisible = item.IsFavorite;
                        starOff.IsVisible = item.IsNotFavorite;
                    }

                    Refresh();
                    context.Subscribe(item, (_, _) => Refresh());
                })
            .OnSelectionChanged(value => dl.SelectedItem = value as DeviceItemViewModel);

        var sendFiles = UiKit.AccentCommand(Loc.Get("发送文件（可多选）"), sender.SendFilesCommand);
        BindDimmedEnabled(sendFiles, dl, nameof(DeviceListViewModel.IsDeviceSelected), () => dl.IsDeviceSelected);

        var sendFolder = UiKit.Command(Loc.Get("发送文件夹"), sender.SendFolderCommand)
            .ToolTip(Loc.Get("递归发送整个文件夹，并在对端保留目录结构"))
            .Bind(UIElement.IsEnabledProperty, dl, x => x.IsDeviceSelected, mode: BindingMode.OneWay);
        var sendText = UiKit.Command(Loc.Get("发送文本"), sender.SendTextCommand)
            .ToolTip(Loc.Get("将以文本消息发送，对端可直接复制全文"))
            .Bind(UIElement.IsEnabledProperty, dl, x => x.IsDeviceSelected, mode: BindingMode.OneWay);
        var sendClipboard = UiKit.Command(Loc.Get("发送剪贴板"), sender.SendClipboardCommand)
            .ToolTip(Loc.Get("发送系统剪贴板内容：优先文件，其次截图（转为 PNG），最后是文本消息"))
            .Bind(UIElement.IsEnabledProperty, dl, x => x.IsDeviceSelected, mode: BindingMode.OneWay);

        var summary = UiKit.Caption(string.Empty)
            .TextWrapping(TextWrapping.Wrap)
            .Bind(TextBlock.TextProperty, _vm, x => x.LocalDeviceSummary, mode: BindingMode.OneWay);
        var hint = UiKit.Caption(Loc.Get("提示：可以把文件或文件夹直接拖进窗口发送。"))
            .TextWrapping(TextWrapping.Wrap);

        var bottom = new StackPanel()
            .Vertical()
            .Spacing(6)
            .Margin(0, 8, 0, 0)
            .Children(
                sendFiles,
                new Grid().Columns("*,8,*").Children(sendFolder.Column(0), sendText.Column(2)),
                sendClipboard,
                summary,
                hint);

        return UiKit.Card(
            new Grid()
                .Rows("Auto,*,Auto")
                .Children(
                    header.Row(0),
                    deviceList.Row(1).Margin(0, 6, 0, 0),
                    bottom.Row(2)),
            padding: 8);
    }

    // ---------------- 右侧：传输任务 ----------------

    private static Border BuildTransferPane(TransferListViewModel tl)
    {
        // 传输任务列表
        var transferList = new ListBox()
            .ItemsLayout(new RowsLayout())
            .WithTheme((theme, list) =>
            {
                list.Background(Color.FromArgb(0, 0, 0, 0));
                list.BorderThickness(0);
            })
            .ItemsSource(new ItemsView<FileTransferViewModel>(tl.TransferTasks, t => t.FileName ?? t.MessagePreview, t => t.TransferId ?? (t.FileName ?? t.MessagePreview)))
            .ItemTemplate<FileTransferViewModel>(
                build: context =>
                {
                    // 行 0：方向 + 文件名 + 移除
                    var direction = new TextBlock()
                        .Register(context, "Direction")
                        .FontSize(11)
                        .CenterVertical();
                    var title = new TextBlock()
                        .Register(context, "Title")
                        .Bold()
                        .TextTrimming(TextTrimming.CharacterEllipsis)
                        .CenterVertical()
                        .Column(1)
                        .Margin(6, 0, 0, 0);
                    var remove = new Button()
                        .Register(context, "Remove")
                        .Content(UiKit.IconText(FluentUI.dismiss_24_regular, 12))
                        .Background(Color.FromArgb(0, 0, 0, 0))
                        .BorderThickness(0)
                        .Width(28)
                        .Height(26)
                        .CenterVertical()
                        .Column(2)
                        .ToolTip(Loc.Get("移除任务"));
                    remove.OnClick(() =>
                    {
                        if (remove.Tag is FileTransferViewModel item && tl.RemoveTransferCommand.CanExecute(item))
                        {
                            tl.RemoveTransferCommand.Execute(item);
                        }
                    });
                    var row0 = new Grid()
                        .Columns("Auto,*,Auto")
                        .Children(direction, title, remove);

                    // 行 1：状态 + 已传/总大小 + 速度（仅文件传输）
                    var status = new TextBlock()
                        .Register(context, "Status")
                        .FontSize(ThemeFontSize.Small)
                        .CenterVertical();
                    var transferred = UiKit.Caption(string.Empty).Register(context, "Transferred").CenterVertical();
                    var slash = UiKit.Caption("/").CenterVertical().Margin(2, 0);
                    var total = UiKit.Caption(string.Empty).Register(context, "Total").CenterVertical();
                    var speed = UiKit.Caption(string.Empty)
                        .Register(context, "Speed")
                        .CenterVertical()
                        .Margin(8, 0, 0, 0)
                        .WithTheme((theme, tb) => tb.Foreground(theme.Palette.Accent));
                    var sizeInfo = new StackPanel()
                        .Horizontal()
                        .Column(2)
                        .CenterVertical()
                        .Children(transferred, slash, total, speed);
                    var row1 = new Grid()
                        .Columns("Auto,*,Auto")
                        .Margin(0, 6, 0, 0)
                        .Children(status.Column(0), sizeInfo)
                        .Register(context, "Row1");

                    // 行 2：进度条 + 百分比（仅文件传输）
                    var progress = new ProgressBar()
                        .Register(context, "Progress")
                        .Maximum(100)
                        .Height(6)
                        .CenterVertical()
                        .Column(0);
                    var percent = UiKit.Caption("0.0%")
                        .Register(context, "Percent")
                        .Width(46)
                        .Margin(8, 0, 0, 0)
                        .CenterVertical()
                        .Column(1);
                    var row2 = new Grid()
                        .Columns("*,Auto")
                        .Margin(0, 6, 0, 0)
                        .Children(progress, percent)
                        .Register(context, "Row2");

                    // 行 3：重试 / 接受拒绝
                    var retry = new Button()
                        .Register(context, "Retry")
                        .Content(Loc.Get("重试"))
                        .MinWidth(64);
                    retry.OnClick(() =>
                    {
                        if (retry.Tag is FileTransferViewModel item && tl.RetryTransferCommand.CanExecute(item))
                        {
                            tl.RetryTransferCommand.Execute(item);
                        }
                    });
                    var retryRow = new StackPanel()
                        .Horizontal()
                        .Spacing(6)
                        .Margin(0, 8, 0, 0)
                        .Children(retry)
                        .Register(context, "RetryRow");

                    var accept = new Button()
                        .Register(context, "Accept")
                        .Content(Loc.Get("接受"))
                        .MinWidth(64)
                        .WithTheme((theme, button) =>
                        {
                            button.Background(theme.Palette.Accent);
                            button.Foreground(theme.Palette.AccentText);
                        });
                    accept.OnClick(() =>
                    {
                        if (accept.Tag is FileTransferViewModel item && tl.AcceptTransferCommand.CanExecute(item))
                        {
                            tl.AcceptTransferCommand.Execute(item);
                        }
                    });
                    var reject = new Button()
                        .Register(context, "Reject")
                        .Content(Loc.Get("拒绝"))
                        .MinWidth(64);
                    reject.OnClick(() =>
                    {
                        if (reject.Tag is FileTransferViewModel item && tl.RejectTransferCommand.CanExecute(item))
                        {
                            tl.RejectTransferCommand.Execute(item);
                        }
                    });
                    var acceptRow = new StackPanel()
                        .Horizontal()
                        .Spacing(6)
                        .Margin(0, 8, 0, 0)
                        .Children(accept, reject)
                        .Register(context, "AcceptRow");

                    // 行 4：文本消息气泡 + 复制
                    var message = new TextBlock()
                        .Register(context, "Message")
                        .TextTrimming(TextTrimming.CharacterEllipsis)
                        .TextWrapping(TextWrapping.NoWrap)
                        .CenterVertical();
                    var copy = new Button()
                        .Register(context, "Copy")
                        .Content(Loc.Get("复制"))
                        .MinWidth(56)
                        .Margin(8, 0, 0, 0)
                        .Column(1);
                    copy.OnClick(() =>
                    {
                        if (copy.Tag is FileTransferViewModel item && tl.CopyMessageCommand.CanExecute(item))
                        {
                            tl.CopyMessageCommand.Execute(item);
                        }
                    });
                    var messageBorder = new Border()
                        .Register(context, "MessageRow")
                        .Row(4)
                        .Margin(0, 6, 0, 0)
                        .Padding(8, 6)
                        .CornerRadius(3)
                        .WithTheme((theme, border) =>
                        {
                            border.Background(theme.Palette.ControlBackground);
                            border.BorderBrush(theme.Palette.ControlBorder);
                            border.BorderThickness(1);
                        })
                        .Child(new Grid().Columns("*,Auto").Children(message, copy));

                    var body = new Grid()
                        .Rows("Auto,Auto,Auto,Auto,Auto")
                        .Children(row0.Row(0), row1.Row(1), row2.Row(2), retryRow.Row(3), acceptRow.Row(3), messageBorder);

                    var card = new Border()
                        .Padding(8)
                        .Margin(0, 0, 0, 4)
                        .WithTheme((theme, border) =>
                        {
                            border.Background(theme.Palette.ContainerBackground);
                            border.BorderBrush(theme.Palette.ControlBorder);
                            border.BorderThickness(theme.Metrics.ControlBorderThickness);
                            border.CornerRadius(theme.Metrics.ControlCornerRadius);
                        })
                        .Child(body);
                    return card.Register(context, "Root");
                },
                bind: (_, item, _, context) =>
                {
                    var direction = context.Get<TextBlock>("Direction");
                    var title = context.Get<TextBlock>("Title");
                    var remove = context.Get<Button>("Remove");
                    var status = context.Get<TextBlock>("Status");
                    var transferred = context.Get<TextBlock>("Transferred");
                    var total = context.Get<TextBlock>("Total");
                    var speed = context.Get<TextBlock>("Speed");
                    var row1 = context.Get<Grid>("Row1");
                    var progress = context.Get<ProgressBar>("Progress");
                    var percent = context.Get<TextBlock>("Percent");
                    var row2 = context.Get<Grid>("Row2");
                    var retry = context.Get<Button>("Retry");
                    var retryRow = context.Get<StackPanel>("RetryRow");
                    var accept = context.Get<Button>("Accept");
                    var reject = context.Get<Button>("Reject");
                    var acceptRow = context.Get<StackPanel>("AcceptRow");
                    var message = context.Get<TextBlock>("Message");
                    var copy = context.Get<Button>("Copy");
                    var messageRow = context.Get<Border>("MessageRow");

                    remove.Tag = item;
                    retry.Tag = item;
                    accept.Tag = item;
                    reject.Tag = item;
                    copy.Tag = item;

                    void Refresh()
                    {
                        direction.Text = item.DirectionText;
                        direction.Foreground(DirectionColor(item.Direction));

                        title.Text = item.FileName ?? string.Empty;

                        var isFile = item.IsFileTransfer;
                        row1.IsVisible = isFile;
                        row2.IsVisible = isFile;

                        status.Text = item.StatusText;
                        status.Foreground(StatusColor(item.Status));
                        transferred.Text = item.FormattedTransferredSize;
                        total.Text = item.FormattedFileSize;
                        speed.Text = item.SpeedText;
                        speed.IsVisible = item.ShowSpeed;

                        progress.Value = item.ProgressPercentage;
                        percent.Text = $"{item.ProgressPercentage:F1}%";

                        retryRow.IsVisible = item.CanRetry;
                        acceptRow.IsVisible = item.ShowAcceptReject;

                        messageRow.IsVisible = item.IsMessage;
                        message.Text = item.MessagePreview;
                        message.ToolTip(item.MessageText ?? string.Empty);
                    }

                    Refresh();
                    context.Subscribe(item, (_, _) => Refresh());
                });

        var emptyState = UiKit.Caption(Loc.Get("暂无传输任务：选择左侧设备后点击「发送文件」"))
            .HorizontalAlignment(HorizontalAlignment.Center)
            .VerticalAlignment(VerticalAlignment.Center)
            .RowSpan(3)
            .Bind(UIElement.IsVisibleProperty, tl, x => x.HasNoTransferTasks, mode: BindingMode.OneWay);

        var rightBody = new Grid()
            .Rows("Auto,*,Auto")
            .Margin(0, 6, 0, 0)
            .Children(transferList.RowSpan(3), emptyState);

        return UiKit.Card(
            new Grid()
                .Rows("Auto,*")
                .Children(
                    UiKit.Heading(Loc.Get("传输任务")).Row(0),
                    rightBody.Row(1)),
            padding: 8);
    }

    // ---------------- 小工具 ----------------

    private static void BindDimmedEnabled(Button button, System.ComponentModel.INotifyPropertyChanged source, string propertyName, Func<bool> isEnabled)
    {
        void Apply()
        {
            var enabled = isEnabled();
            button.IsEnabled = enabled;
            button.Opacity = enabled ? 1.0 : 0.5;
        }

        Apply();
        source.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == propertyName)
            {
                Apply();
            }
        };
    }

    private static void Invoke(System.Windows.Input.ICommand command)
    {
        if (command.CanExecute(null))
        {
            command.Execute(null);
        }
    }

    /// <summary>与原版 StatusToColorConverter 对齐的状态文字颜色。</summary>
    private static Color StatusColor(TransferStatus status) => ToColor(TransferPalette.ForStatus(status));

    /// <summary>与原版 TransferDirectionToColorConverter 对齐的方向文字颜色。</summary>
    private static Color DirectionColor(TransferDirection direction) => ToColor(TransferPalette.ForDirection(direction));

    private static Color ToColor(RgbColor color) => Color.FromArgb(255, color.R, color.G, color.B);
}
