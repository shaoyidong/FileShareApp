using System;
using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using FileShare.Desktop.MewUI.ViewModels;
using FileShare.Desktop.MewUI.Views;
using Shyd.Prism.Localization;

namespace FileShare.Desktop.MewUI.Dialogs;

/// <summary>「收到文本消息」非模态窗口：不抢焦点，展示发送者、全文与复制按钮。</summary>
public sealed class MessageReceivedWindow : Window
{
    public MessageReceivedWindow(MessageReceivedViewModel vm)
    {
        ArgumentNullException.ThrowIfNull(vm);

        this.Title(Loc.Get("收到文本消息"));
        if (UiKit.WindowIcon is { } icon)
        {
            this.Icon(icon);
        }

        this.Resizable(440, 280, minWidth: 360, minHeight: 220)
            .StartCenterScreen()
            .ShowActivated(false)
            .Topmost(false);

        var copyHint = new TextBlock()
            .Bind(TextBlock.TextProperty, vm, x => x.CopyHintText, mode: BindingMode.OneWay)
            .Bind(UIElement.IsVisibleProperty, vm, x => x.IsCopyHintVisible, mode: BindingMode.OneWay)
            .FontSize(ThemeFontSize.Small)
            .CenterVertical();

        var footer = new StackPanel()
            .Horizontal()
            .Spacing(8)
            .DockBottom()
            .Margin(0, 10, 0, 0)
            .Children(
                UiKit.Command(Loc.Get("复制全文"), vm.CopyCommand),
                new Button().Content(Loc.Get("关闭")).OnClick(Close),
                copyHint);

        var body = new ScrollViewer()
            .AutoVerticalScroll()
            .NoHorizontalScroll()
            .Content(new TextBlock()
                .Bind(TextBlock.TextProperty, vm, x => x.Message, mode: BindingMode.OneWay)
                .TextWrapping(TextWrapping.Wrap));

        Content = new DockPanel()
            .Margin(18)
            .Children(
                new TextBlock()
                    .Bind(TextBlock.TextProperty, vm, x => x.SenderText, mode: BindingMode.OneWay)
                    .SemiBold()
                    .DockTop()
                    .Margin(0, 0, 0, 8),
                footer,
                body);
    }
}