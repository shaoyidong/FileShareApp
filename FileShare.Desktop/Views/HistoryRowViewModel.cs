using FileShare.Presentation.ViewModels;

namespace FileShare.Desktop.Views;

/// <summary>
/// Avalonia 历史列表的一行 = 左右两个卡位（仅 View 层使用的布局投影）。
/// <para>VirtualizingStackPanel 只支持单列虚拟化，View 把共享 ViewModel 的扁平
/// <see cref="HistoryViewModelBase.HistoryItems"/> 按两个一条拼成行，既保留双列卡片外观，
/// 又能让列表走虚拟化（只实例化可视区附近的行）。</para>
/// </summary>
public sealed class HistoryRowViewModel(HistoryItemViewModel? left, HistoryItemViewModel? right)
{
    public HistoryItemViewModel? Left { get; } = left;

    public HistoryItemViewModel? Right { get; } = right;
}