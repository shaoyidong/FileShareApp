using System;
using FileShare.Core.Services;
using FileShare.Desktop.MewUI.Services;
using FileShare.Presentation;
using FileShare.Presentation.Services;
using FileShare.Presentation.ViewModels;

namespace FileShare.Desktop.MewUI.ViewModels;

/// <summary>
/// MewUI 端历史页 ViewModel：分页 / 筛选 / 删除逻辑全部位于
/// <see cref="HistoryViewModelBase"/>，这里仅处理返回主界面导航。
/// 双列布局由 <see cref="Views.HistoryView"/> 根据扁平的 <see cref="HistoryViewModelBase.HistoryItems"/> 自行拼行。
/// </summary>
public sealed class HistoryViewModel : HistoryViewModelBase
{
    public HistoryViewModel(
        IFileShareServiceManager serviceManager,
        IMessageBoxService messageBoxService,
        INavigationService navigation,
        IClipboardService clipboardService,
        IShellService shellService)
        : base(serviceManager, messageBoxService, CreateGoBack(navigation), clipboardService, shellService)
    {
    }

    private static Action CreateGoBack(INavigationService navigation)
    {
        ArgumentNullException.ThrowIfNull(navigation);
        return navigation.ShowMain;
    }
}
