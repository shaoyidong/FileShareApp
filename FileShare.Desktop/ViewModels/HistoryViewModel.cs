using FileShare.Core.Services;
using FileShare.Presentation;
using FileShare.Presentation.Services;
using Shyd.Prism.Regions;
using FileShare.Presentation.ViewModels;
using FileShare.Presentation.Helpers;

namespace FileShare.Desktop.ViewModels;

/// <summary>
/// Avalonia 端历史页 ViewModel：分页 / 筛选 / 删除逻辑全部位于
/// <see cref="HistoryViewModelBase"/>，这里仅处理 Prism 返回导航。
/// 双列布局由 <see cref="Views.HistoryView"/> 根据扁平的 <see cref="HistoryViewModelBase.HistoryItems"/> 自行拼行。
/// </summary>
public sealed class HistoryViewModel : HistoryViewModelBase
{
    public HistoryViewModel(
        IFileShareServiceManager serviceManager,
        IMessageBoxService messageBoxService,
        IRegionManager regionManager,
        IClipboardService clipboardService,
        IShellService shellService)
        : base(
            serviceManager,
            messageBoxService,
            CreateGoBack(regionManager),
            clipboardService,
            shellService)
    {
    }

    private static System.Action CreateGoBack(IRegionManager regionManager)
    {
        System.ArgumentNullException.ThrowIfNull(regionManager);
        return () => regionManager.GoBack(NavigationPages.MainRegion);
    }
}
