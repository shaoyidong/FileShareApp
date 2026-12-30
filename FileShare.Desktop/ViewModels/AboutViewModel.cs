using System;
using System.Threading.Tasks;
using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;
using FileShare.Desktop.Services;
using FileShare.Presentation.Services;
using Shyd.Prism.Dialogs;
using Shyd.Prism.Mvvm;
using FileShare.Presentation.ViewModels;

namespace FileShare.Desktop.ViewModels;

/// <summary>
/// 关于窗口的展示数据与交互：共享逻辑见 <see cref="AboutViewModelBase{TImage, TService}"/>，
/// 这里只负责 Avalonia 对话框生命周期与设计器回退。
/// </summary>
public sealed partial class AboutViewModel : AboutViewModelBase<IImage, IAboutContentService>, IDialogAware
{
    /// <inheritdoc />
    public event Action<IDialogResult>? RequestClose;

    /// <inheritdoc />
    public bool CanCloseDialog() => true;

    /// <inheritdoc />
    public void OnDialogOpened(IDialogParameters parameters)
    {
    }

    /// <inheritdoc />
    public void OnDialogClosed() => Dispose();

    /// <summary>设计器 / 单元测试使用的回退：内置默认内容 + 空外壳实现。</summary>
    public AboutViewModel() : this(DesignAboutContentService.Instance, NullShellService.Instance)
    {
    }

    public AboutViewModel(IAboutContentService contentService, IShellService shellService)
        : base(contentService, shellService)
    {
    }

    /// <summary>关闭弹窗（经 DialogService 回传结果并关闭窗口）。</summary>
    [RelayCommand]
    private void Close() => RequestClose?.Invoke(new DialogResult(ButtonResult.Cancel));

    /// <summary>设计器 / 单元测试回退：内置默认内容，不读写文件、不发起网络请求。</summary>
    private sealed class DesignAboutContentService : IAboutContentService
    {
        public static readonly DesignAboutContentService Instance = new();

        public AboutContent Current => AboutContentService.Defaults;

        public IImage? QrImage => null;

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
