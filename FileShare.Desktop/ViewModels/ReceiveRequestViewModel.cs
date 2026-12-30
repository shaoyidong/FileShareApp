using FileShare.Presentation.Dialogs;
using System;
using CommunityToolkit.Mvvm.Input;
using FileShare.Core.Models;
using FileShare.Presentation;
using Shyd.Prism.Dialogs;
using Shyd.Prism.Localization;
using Shyd.Prism.Mvvm;
using FileShare.Presentation.ViewModels;
using FileShare.Presentation.Models;

namespace FileShare.Desktop.ViewModels;

/// <summary>
/// 接收文件确认弹窗 ViewModel：展示字段见 <see cref="ReceiveRequestViewModelBase"/>，
/// 这里负责 Avalonia 对话框生命周期与结果回传。
/// </summary>
public sealed partial class ReceiveRequestViewModel : ReceiveRequestViewModelBase, IDialogAware
{
    /// <inheritdoc />
    public string Title => Loc.Get("文件传输请求");

    /// <inheritdoc />
    public event Action<IDialogResult>? RequestClose;

    public RelayCommand AcceptCommand { get; }
    public RelayCommand DeclineCommand { get; }

    public ReceiveRequestViewModel()
    {
        AcceptCommand = new RelayCommand(() => Close(accept: true));
        DeclineCommand = new RelayCommand(() => Close(accept: false));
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
        var transfer = parameters.GetValue<FileTransferInfo>(DialogContracts.ReceiveRequest.Transfer);
        parameters.TryGetValue<string>(DialogContracts.ReceiveRequest.SaveDirectory, out var saveDirectory);
        parameters.TryGetValue<string>(DialogContracts.ReceiveRequest.SenderName, out var senderName);
        Initialize(transfer, saveDirectory, senderName);
    }

    private void Close(bool accept) =>
        RequestClose?.Invoke(new DialogResult(
            accept ? ButtonResult.Ok : ButtonResult.No,
            new DialogParameters
            {
                [DialogContracts.ReceiveRequest.Result] = new ReceiveRequestResult(accept, AlwaysAccept)
            }));
}
