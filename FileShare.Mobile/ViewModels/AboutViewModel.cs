using Microsoft.Maui.ApplicationModel;
using FileShare.Mobile.Localization;
using FileShare.Mobile.Services;
using FileShare.Presentation.Services;
using FileShare.Presentation.ViewModels;

namespace FileShare.Mobile.ViewModels;

/// <summary>
/// 关于页：布局与文案对齐 Avalonia 版；动态卡片（线上获取 / 本地缓存）与二维码复用共享
/// <see cref="AboutViewModelBase{TImage, TService}"/>。
/// </summary>
public partial class AboutViewModel : AboutViewModelBase<ImageSource, IAboutContentService>
{
    public string AppName => "FileShare";

    public string Tagline => L.Get("局域网传输");

    public string MadeWith => "Made with .NET MAUI 10";

    public AboutViewModel(IAboutContentService contentService)
        : base(contentService, MobileShellService.Instance)
    {
    }

    private sealed class MobileShellService : IShellService
    {
        public static readonly MobileShellService Instance = new();

        public void OpenFile(string path)
        {
        }

        public void OpenUrl(string url) => _ = Launcher.OpenAsync(url);

        public void RevealInFileManager(string path)
        {
        }
    }
}