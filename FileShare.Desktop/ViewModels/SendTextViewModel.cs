using FileShare.Presentation.Dialogs;
using System;
using CommunityToolkit.Mvvm.Input;
using Shyd.Prism.Dialogs;
using Shyd.Prism.Localization;
using Shyd.Prism.Mvvm;
using FileShare.Presentation.ViewModels;

namespace FileShare.Desktop.ViewModels;

/// <summary>「发送文本」弹窗 ViewModel：共享逻辑见 <see cref="SendTextViewModelBase"/>。</summary>
public sealed partial class SendTextViewModel : SendTextViewModelBase, IDialogAware
{
    /// <inheritdoc />
    public string Title => Loc.Get("发送文本");

    /// <inheritdoc />
    public event Action<IDialogResult>? RequestClose;

    public RelayCommand SendCommand { get; }
    public RelayCommand CancelCommand { get; }

    public SendTextViewModel()
    {
        SendCommand = new RelayCommand(Send);
        CancelCommand = new RelayCommand(() => RequestClose?.Invoke(
            new DialogResult(ButtonResult.Cancel)));
    }

    /// <inheritdoc />
    public bool CanCloseDialog() => true;

    /// <inheritdoc />
    public void OnDialogClosed()
    {
    }

    /// <inheritdoc />
    public void OnDialogOpened(IDialogParameters parameters)
    {
        parameters.TryGetValue<string>(DialogContracts.SendText.TargetDeviceName, out var targetDeviceName);
        Initialize(targetDeviceName);
    }

    private void Send()
    {
        if (string.IsNullOrWhiteSpace(Text))
        {
            return;
        }

        RequestClose?.Invoke(new DialogResult(ButtonResult.Ok, new DialogParameters
        {
            [DialogContracts.SendText.Text] = Text
        }));
    }
}
