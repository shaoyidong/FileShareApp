using FileShare.Mobile.ViewModels;
using FileShare.Presentation;
using FileShare.Presentation.ViewModels;

namespace FileShare.Mobile.Views;

public partial class HistoryPage : ContentPage
{
    public HistoryPage(HistoryViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
    }

    private bool _firstAppearance = true;

    protected override void OnAppearing()
    {
        base.OnAppearing();

        if (BindingContext is not HistoryViewModel viewModel)
        {
            return;
        }

        if (_firstAppearance)
        {
            _firstAppearance = false;

            // 先让页面完成首帧渲染（IsLoading 初始为 true，首帧会显示加载圈），
            // 再开始查询；否则首次进入时列表布局会占用 UI 线程，加载圈来不及绘制。
            Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(120), () => _ = viewModel.LoadHistoryAsync());
            return;
        }

        // 再次进入时静默刷新：刚接收/发送完的记录必须能立刻出现在历史里
        // （列表已加载过，不会再弹全屏加载圈）。
        _ = viewModel.LoadHistoryAsync();
    }

    /// <summary>更多操作（打开 / 复制 / 信息 / 删除），使用移动端底部操作面板。</summary>
    private void OnMoreClicked(object? sender, EventArgs e)
    {
        if (BindingContext is HistoryViewModel viewModel
            && sender is Button { CommandParameter: HistoryItemViewModel item })
        {
            viewModel.ShowOperationContextMenuCommand.Execute(item);
        }
    }
}
