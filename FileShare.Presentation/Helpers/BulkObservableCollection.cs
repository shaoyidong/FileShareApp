using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace FileShare.Presentation.Helpers;

/// <summary>
/// 支持一次性整体替换的 <see cref="ObservableCollection{T}"/>：
/// 只发出一次 Reset 通知，避免逐条 Add/Remove 触发多次列表刷新。
/// 移动端保持同一个集合实例绑定 CollectionView，筛选切换不会重建列表适配器和卡片模板。
/// </summary>
public sealed class BulkObservableCollection<T> : ObservableCollection<T>
{
    public void ReplaceAll(IEnumerable<T> items)
    {
        Items.Clear();
        foreach (var item in items)
        {
            Items.Add(item);
        }

        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}