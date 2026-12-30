using System;
using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using FileShare.Desktop.MewUI.ViewModels;
using FileShare.Desktop.MewUI.Views;
using Shyd.Prism.Localization;

namespace FileShare.Desktop.MewUI.Dialogs;

/// <summary>「接收文件请求」模态确认框：展示发送者/文件/大小/保存目录，可勾选以后自动接收。</summary>
public sealed class ReceiveRequestDialog : Window
{
    private readonly ReceiveRequestViewModel _vm;

    public ReceiveRequestDialog(ReceiveRequestViewModel vm)
    {
        _vm = vm ?? throw new ArgumentNullException(nameof(vm));

        this.Title(Loc.Get("接收文件请求"));
        if (UiKit.WindowIcon is { } icon)
        {
            this.Icon(icon);
        }

        this.Resizable(480, 320, minWidth: 400, minHeight: 260).StartCenterOwner();

        var alwaysAccept = new CheckBox()
            .Content(Loc.Get("以后自动接收来自该设备的文件（加入收藏）"))
            .Bind(ToggleBase.IsCheckedProperty, vm, x => x.AlwaysAccept);

        var rejectButton = new Button()
            .Content(Loc.Get("拒绝"))
            .OnClick(() =>
            {
                vm.Decline();
                Close();
            });

        var acceptButton = new Button()
            .Content(Loc.Get("接收"))
            .OnClick(() =>
            {
                vm.Accept();
                Close();
            });

        var buttons = new StackPanel()
            .Horizontal()
            .Spacing(8)
            .HorizontalAlignment(HorizontalAlignment.Right)
            .Children(rejectButton, acceptButton);

        Content = new StackPanel()
            .Vertical()
            .Spacing(8)
            .Margin(18)
            .Children(
                new TextBlock().Bind(TextBlock.TextProperty, vm, x => x.SenderText, mode: BindingMode.OneWay).FontSize(15).SemiBold(),
                new TextBlock().Bind(TextBlock.TextProperty, vm, x => x.FileText, mode: BindingMode.OneWay).TextWrapping(TextWrapping.Wrap).Margin(0, 6, 0, 0),
                new TextBlock().Bind(TextBlock.TextProperty, vm, x => x.SizeText, mode: BindingMode.OneWay),
                new TextBlock()
                    .Bind(TextBlock.TextProperty, vm, x => x.DirectoryText, mode: BindingMode.OneWay)
                    .FontSize(ThemeFontSize.Small)
                    .WithTheme((theme, tb) => tb.Foreground(theme.Palette.DisabledText))
                    .TextWrapping(TextWrapping.Wrap),
                alwaysAccept.Margin(0, 8, 0, 4),
                buttons.Margin(0, 10, 0, 0));
    }
}