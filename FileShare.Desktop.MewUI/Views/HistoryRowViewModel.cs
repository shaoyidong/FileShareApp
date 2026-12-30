using FileShare.Presentation.ViewModels;

namespace FileShare.Desktop.MewUI.Views;

/// <summary>
/// MewUI 历史列表的一行 = 左右两个卡位（仅 View 层使用的布局投影）。
/// View 订阅共享 ViewModel 的扁平 <see cref="HistoryViewModelBase.HistoryItems"/>，
/// 在这里按两个一条拼行，保留双列卡片外观与列表虚拟化。
/// </summary>
public sealed class HistoryRowViewModel(HistoryItemViewModel? left, HistoryItemViewModel? right)
{
    public HistoryItemViewModel? Left { get; } = left;

    public HistoryItemViewModel? Right { get; } = right;
}