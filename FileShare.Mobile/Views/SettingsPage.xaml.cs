using FileShare.Mobile.ViewModels;

namespace FileShare.Mobile.Views;

public partial class SettingsPage : ContentPage
{
    public SettingsPage(SettingsViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
    }

    private void OnCheckOptionTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Label { Parent: Grid grid })
        {
            var checkBox = grid.Children.OfType<CheckBox>().FirstOrDefault();
            checkBox?.IsChecked = !checkBox.IsChecked;
        }
    }
}
