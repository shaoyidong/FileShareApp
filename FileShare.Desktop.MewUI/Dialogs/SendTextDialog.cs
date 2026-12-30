using System;
using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using FileShare.Desktop.MewUI.ViewModels;
using FileShare.Desktop.MewUI.Views;
using Shyd.Prism.Localization;

namespace FileShare.Desktop.MewUI.Dialogs;

/// <summary>「发送文本」模态弹窗：编辑文本后确认发送；取消/关闭返回 Cancel。</summary>
public sealed class SendTextDialog : Window
{
    private readonly SendTextViewModel _vm;

    /// <summary>用户是否点了发送。</summary>
    public bool Accepted { get; private set; }

    public SendTextDialog(SendTextViewModel vm)
    {
        _vm = vm ?? throw new ArgumentNullException(nameof(vm));

        this.Title(Loc.Get("发送文本"));
        if (UiKit.WindowIcon is { } icon)
        {
            this.Icon(icon);
        }

        this.Resizable(480, 340, minWidth: 380, minHeight: 260).StartCenterOwner();

        var editor = new MultiLineTextBox()
            .Row(1)
            .Wrap(true)
            .Bind(MultiLineTextBox.TextProperty, vm, x => x.Text);

        var sendButton = new Button()
            .Content(Loc.Get("发送"))
            .OnClick(() =>
            {
                if (string.IsNullOrWhiteSpace(vm.Text))
                {
                    return;
                }

                Accepted = true;
                Close();
            });

        var buttons = new StackPanel()
            .Horizontal()
            .Spacing(8)
            .HorizontalAlignment(HorizontalAlignment.Right)
            .Row(2)
            .Children(
                new Button().Content(Loc.Get("取消")).OnClick(Close),
                sendButton);

        Content = new Grid()
            .Rows("Auto,*,Auto")
            .Spacing(10)
            .Margin(18)
            .Children(
                new TextBlock()
                    .Bind(TextBlock.TextProperty, vm, x => x.TargetText, mode: BindingMode.OneWay)
                    .SemiBold(),
                editor,
                buttons);
    }
}