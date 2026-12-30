using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using FileShare.Desktop.ViewModels;
using FileShare.Presentation.ViewModels;

namespace FileShare.Desktop.Views
{
    /// <summary>
    /// 历史页视图：ViewModel 只提供扁平 <see cref="HistoryViewModelBase.HistoryItems"/>，
    /// 这里按双列布局把两条记录拼成一行，并通过虚拟化列表渲染。
    /// </summary>
    public partial class HistoryView : UserControl
    {
        /// <summary>距底部小于该像素值时触发下一页加载。</summary>
        private const double LoadMoreThresholdPixels = 200;

        /// <summary>供 ItemsControl 绑定的双列行投影（纯 View 层布局数据）。</summary>
        private readonly ObservableCollection<HistoryRowViewModel> _rows = new();

        private HistoryViewModel? _viewModel;
        private ObservableCollection<HistoryItemViewModel>? _items;

        public HistoryView()
        {
            InitializeComponent();
            HistoryList.ItemsSource = _rows;
            DataContextChanged += OnDataContextChanged;
            AttachViewModel(DataContext as HistoryViewModel);
        }

        private void OnDataContextChanged(object? sender, EventArgs e)
        {
            AttachViewModel(DataContext as HistoryViewModel);
        }

        private void AttachViewModel(HistoryViewModel? viewModel)
        {
            if (ReferenceEquals(_viewModel, viewModel))
            {
                return;
            }

            _viewModel?.PropertyChanged -= OnViewModelPropertyChanged;

            DetachItems();

            _viewModel = viewModel;
            if (viewModel is not null)
            {
                viewModel.PropertyChanged += OnViewModelPropertyChanged;
                AttachItems(viewModel.HistoryItems);
            }

            RebuildRows();
        }

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(HistoryViewModel.HistoryItems) || _viewModel is null)
            {
                return;
            }

            AttachItems(_viewModel.HistoryItems);
            RebuildRows();
        }

        private void AttachItems(ObservableCollection<HistoryItemViewModel> items)
        {
            DetachItems();
            _items = items;
            _items.CollectionChanged += OnItemsCollectionChanged;
        }

        private void DetachItems()
        {
            _items?.CollectionChanged -= OnItemsCollectionChanged;
            _items = null;
        }

        private void OnItemsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            RebuildRows();
        }

        private void RebuildRows()
        {
            _rows.Clear();
            var items = _viewModel?.HistoryItems;
            if (items is null)
            {
                return;
            }

            for (var i = 0; i < items.Count; i += 2)
            {
                _rows.Add(new HistoryRowViewModel(
                    items[i],
                    i + 1 < items.Count ? items[i + 1] : null));
            }
        }

        /// <summary>
        /// 滚动接近底部时通知 ViewModel 续载下一页（键集分页）。
        /// </summary>
        private void OnHistoryScrollChanged(object? sender, ScrollChangedEventArgs e)
        {
            if (sender is not ScrollViewer scroll || DataContext is not HistoryViewModel viewModel)
            {
                return;
            }

            var remaining = scroll.Extent.Height - scroll.Offset.Y - scroll.Viewport.Height;
            if (remaining <= LoadMoreThresholdPixels)
            {
                viewModel.LoadMoreCommand.Execute(null);
            }
        }
    }
}