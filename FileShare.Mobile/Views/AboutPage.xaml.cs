using System;
using FileShare.Mobile.ViewModels;

namespace FileShare.Mobile.Views;

public partial class AboutPage : ContentPage
{
    public AboutPage(AboutViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
        Unloaded += (_, _) => viewModel.Dispose();
    }
}