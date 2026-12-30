using CommunityToolkit.Maui.Alerts;
using CommunityToolkit.Maui.Core;
using FileShare.Mobile.Localization;
using FileShare.Presentation.Services;
using Font = Microsoft.Maui.Font;

namespace FileShare.Mobile.Services
{
    public class AlertService : IAlertService
    {
        private static Page GetMainPage() =>
            (Application.Current?.Windows?[0]?.Page) ?? throw new InvalidOperationException("MainPage is not set. Ensure the app has a MainPage.");

        public async Task ShowMessageAsync(
            string title,
            string message,
            MessageBoxIcon icon = MessageBoxIcon.Information,
            string? acceptText = null)
        {
            // MAUI DisplayAlert 没有图标参数，图标样式由系统原生弹窗决定
            await GetMainPage().DisplayAlertAsync(title, message, acceptText ?? L.Get("确定"));
        }

        public async Task<bool> ShowConfirmationAsync(
            string title,
            string message,
            MessageBoxIcon icon = MessageBoxIcon.Question,
            string? acceptText = null,
            string? cancelText = null)
        {
            return await GetMainPage().DisplayAlertAsync(
                title,
                message,
                acceptText ?? L.Get("确定"),
                cancelText ?? L.Get("取消"));
        }

        public async Task<string?> DisplayPromptAsync(string title, string message, string accept = "OK", string cancel = "取消", string? placeholder = null, int maxLength = -1, Keyboard? keyboard = null)
        {
            var mainPage = (Application.Current?.Windows?[0]?.Page) ?? throw new InvalidOperationException("MainPage is not set. Ensure the app has a MainPage.");
            if (mainPage == null)
            {
                return null;
            }

            return await mainPage.DisplayPromptAsync(title, message, accept, cancel, placeholder, maxLength, keyboard ?? Keyboard.Default);
        }

        public async Task DisplayToastAsync(string message,double textSize = 14)
        {
            var toast = Toast.Make(message,textSize:textSize);
            await toast.Show();
        }

        public async Task DisplaySnackbarAsync(string message, Action? action = null,
        string actionButtonText = "OK",
        TimeSpan? duration = null)
        {

            //var snackbarOptions = new SnackbarOptions
            //{
            //    BackgroundColor = Color.FromArgb("#FF3300"),
            //    TextColor = Colors.White,
            //    ActionButtonTextColor = Colors.Yellow,
            //    CornerRadius = new CornerRadius(0),
            //    Font = Font.SystemFontOfSize(18),
            //    ActionButtonFont = Font.SystemFontOfSize(14)
            //};

            var snackbar = Snackbar.Make(message,action,actionButtonText,duration);

            await snackbar.Show();
        }

        public async Task<string> DisplayActionSheetAsync(string title, string cancel, string? destruction, params string[] buttons)
        {
            var mainPage = (Application.Current?.Windows?[0]?.Page) ?? throw new InvalidOperationException("MainPage is not set. Ensure the app has a MainPage.");

            return await mainPage.DisplayActionSheetAsync(title, cancel, destruction, buttons);
        }
    }
}
