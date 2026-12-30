using System;
using System.Threading.Tasks;
using Aprillz.MewUI;
using FileShare.Desktop.MewUI.Services;
using FileShare.Presentation.Services;
using FileShare.Presentation.ViewModels;

namespace FileShare.Desktop.MewUI.ViewModels;

/// <summary>
/// 关于窗口的展示数据与交互（MewUI 版）：共享逻辑见
/// <see cref="AboutViewModelBase{TImage, TService}"/>，这里只提供平台图片类型与设计器回退。
/// </summary>
public sealed class AboutViewModel : AboutViewModelBase<ImageSource, IAboutContentService>
{
    public string AppName => "FileShare";

    /// <summary>设计器 / 单元测试使用的回退：内置默认内容 + 空外壳实现。</summary>
    public AboutViewModel() : this(DesignAboutContentService.Instance, NullShellService.Instance)
    {
    }

    public AboutViewModel(IAboutContentService contentService, IShellService shellService)
        : base(contentService, shellService)
    {
    }

    /// <summary>设计器 / 单元测试回退：内置默认内容，不读写文件、不发起网络请求。</summary>
    private sealed class DesignAboutContentService : IAboutContentService
    {
        public static readonly DesignAboutContentService Instance = new();

        public AboutContent Current => AboutContentService.Defaults;

        public ImageSource? QrImage => null;

        public event Action? ContentChanged
        {
            add { }
            remove { }
        }

        public void Initialize(string? dataDirectory = null)
        {
        }

        public Task RefreshAsync(bool force = false) => Task.CompletedTask;
    }
}
