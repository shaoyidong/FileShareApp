using FileShare.Mobile.ViewModels;

namespace FileShare.Mobile.Views;

public partial class SettingsPage : ContentPage
{
    private readonly SettingsViewModel _viewModel;

    public SettingsPage(SettingsViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        BindingContext = viewModel;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();

        // 从系统「所有文件访问权限」设置页返回后刷新权限状态
        _viewModel.RefreshStorageAccessState();
    }
}
