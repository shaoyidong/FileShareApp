using FileShare.Mobile.ViewModels;
using DeviceInfo = FileShare.Core.Models.DeviceInfo;

namespace FileShare.Mobile;

public partial class MainPage : ContentPage
{
    public MainPage(MainPageViewModel viewModel)
    {
        InitializeComponent();
#if IOS
        this.SafeAreaEdges = SafeAreaEdges.All;
#endif
        BindingContext = viewModel;
    }

    /// <summary>点击设备卡片：弹出移动端操作面板选择发送内容。</summary>
    private async void OnDeviceTapped(object? sender, TappedEventArgs e)
    {
        if (BindingContext is not MainPageViewModel viewModel)
        {
            return;
        }

        var device = e.Parameter as DeviceInfo
            ?? (sender as BindableObject)?.BindingContext as DeviceInfo;
        await viewModel.ShowDeviceActionsAsync(device);
    }

    /// <summary>移除 / 取消一条传输任务。</summary>
    private void OnRemoveTransferClicked(object? sender, EventArgs e)
    {
        if (BindingContext is MainPageViewModel viewModel
            && sender is Button { CommandParameter: FileTransferViewModel item })
        {
            viewModel.RemoveTransferCommand.Execute(item);
        }
    }
}
