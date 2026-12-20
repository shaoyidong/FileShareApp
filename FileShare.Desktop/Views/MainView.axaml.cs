using Avalonia.Controls;
using Avalonia.Input;
using FileShare.Core.Common;
using FileShare.Desktop.ViewModels;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace FileShare.Desktop;

public partial class MainView : UserControl
{
    public MainView()
    {
        InitializeComponent();

        // 支持把文件/文件夹直接拖进窗口发送
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer?.Contains(DataFormat.File) == true
            ? DragDropEffects.Copy
            : DragDropEffects.None;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        // 框架事件处理器必须返回 void：异步工作交给统一入口观察异常
        SafeFireAndForget.Run(() => HandleDropAsync(e));
    }

    private async Task HandleDropAsync(DragEventArgs e)
    {
        if (DataContext is not MainViewModel viewModel)
        {
            return;
        }

        var items = e.DataTransfer?.TryGetFiles();
        if (items is null)
        {
            return;
        }

        var paths = items
            .Select(item => item.Path.LocalPath)
            .Where(path => !string.IsNullOrEmpty(path))
            .ToList();

        if (paths.Count > 0)
        {
            await viewModel.HandleDroppedPathsAsync(paths);
        }
    }
}
