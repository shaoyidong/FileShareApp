using FileShare.Core.Common;
using FileShare.Mobile.ViewModels;
using FileShare.Presentation;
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

    protected override void OnAppearing()
    {
        base.OnAppearing();

        // Android 11+ 未开启「所有文件访问权限」时引导用户到系统设置页开启
        if (BindingContext is MainPageViewModel viewModel)
        {
            SafeFireAndForget.Run(() => viewModel.EnsureStorageAccessAsync());
        }
    }

    /// <summary>点击设备卡片：弹出移动端操作面板选择发送内容。</summary>
    private void OnDeviceTapped(object? sender, TappedEventArgs e)
    {
        if (BindingContext is not MainPageViewModel viewModel)
        {
            return;
        }

        var device = e.Parameter as DeviceInfo
            ?? (sender as BindableObject)?.BindingContext as DeviceInfo;

        // 框架事件处理器必须返回 void：异步工作交给统一入口观察异常
        SafeFireAndForget.Run(() => viewModel.ShowDeviceActionsAsync(device));
    }

    /// <summary>移除 / 取消一条传输任务。</summary>
    private void OnRemoveTransferClicked(object? sender, EventArgs e)
    {
        if (BindingContext is MainPageViewModel viewModel
            && sender is Button { CommandParameter: FileTransferViewModel item })
        {
            viewModel.TransferList.RemoveTransferCommand.Execute(item);
        }
    }
}
