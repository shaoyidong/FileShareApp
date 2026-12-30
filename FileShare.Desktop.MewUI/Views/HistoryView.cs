using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Windows.Input;
using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using FileShare.Core.Common;
using FileShare.Core.Models;
using FileShare.Desktop.MewUI.ViewModels;
using FileShare.Presentation;
using Shyd.Prism.Localization;
using FileShare.Presentation.ViewModels;
using FileShare.Presentation.Helpers;

namespace FileShare.Desktop.MewUI.Views;

/// <summary>
/// 传输历史页（对齐原 Avalonia 版 HistoryView.axaml）：
/// 顶部工具栏（返回图标 / 标题 / 分隔线 / 全部·仅接收·仅发送 筛选 / 计数 / 清空图标按钮）、
/// 双列卡片列表（文件类型图标或图片缩略图、方向·状态·失败原因、标题、时间·大小·对端、右上「…」菜单）、状态栏。
/// </summary>
public sealed class HistoryView : UserControl
{
    private readonly HistoryViewModel _vm;

    /// <summary>View 层维护的双列行投影（VM 只暴露扁平 HistoryItems，不关心列数）。</summary>
    private readonly ObservableCollection<HistoryRowViewModel> _rows = new();

    private ObservableCollection<HistoryItemViewModel>? _items;

    private ToggleButton? _allFilterButton;
    private ToggleButton? _receivedFilterButton;
    private ToggleButton? _sentFilterButton;
    private bool _syncingFilterButtons;

    /// <summary>筛选开关选中态：使用主题强调色实心背景 + 强调色前景文字，与 Avalonia accent 按钮一致。</summary>
    private static readonly StyleSheet FilterStyles = CreateFilterStyles();

    private static StyleSheet CreateFilterStyles()
    {
        var style = Style.DeriveFromDefault<ToggleButton>(
            setters: [],
            triggers:
            [
                new StateTrigger
                {
                    Match = VisualStateFlags.Checked,
                    Setters =
                    [
                        Setter.Create(Control.BackgroundProperty, static theme => theme.Palette.Accent),
                        Setter.Create(Control.BorderBrushProperty, static theme => theme.Palette.Accent),
                        Setter.Create(TextElement.ForegroundProperty, static theme => theme.Palette.AccentText),
                    ],
                },
            ]);

        var sheet = new StyleSheet();
        sheet.Define("FilterToggle", () => style);
        return sheet;
    }

    public HistoryView(HistoryViewModel vm)
    {
        _vm = vm ?? throw new ArgumentNullException(nameof(vm));
        _vm.PropertyChanged += OnViewModelPropertyChanged;
        AttachItems(_vm.HistoryItems);
        RebuildRows();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(HistoryViewModel.IsAllFilter)
            or nameof(HistoryViewModel.IsReceivedFilter)
            or nameof(HistoryViewModel.IsSentFilter))
        {
            SyncFilterButtons();
            return;
        }

        if (e.PropertyName != nameof(HistoryViewModel.HistoryItems))
        {
            return;
        }

        AttachItems(_vm.HistoryItems);
        RebuildRows();
    }

    /// <summary>筛选按钮为互斥开关：点击当前项时由这里恢复选中，避免 ToggleButton 自行取消选中。</summary>
    private ToggleButton CreateFilterButton(string text, ICommand command)
    {
        var button = new ToggleButton()
            .Content(text)
            .StyleName("FilterToggle")
            .MinWidth(0);
        button.OnCheckedChanged(isChecked =>
        {
            if (_syncingFilterButtons)
            {
                return;
            }

            if (isChecked)
            {
                Invoke(command);
            }

            SyncFilterButtons();
        });
        return button;
    }

    private void SyncFilterButtons()
    {
        if (_allFilterButton is null || _receivedFilterButton is null || _sentFilterButton is null)
        {
            return;
        }

        _syncingFilterButtons = true;
        try
        {
            _allFilterButton.IsChecked(_vm.IsAllFilter);
            _receivedFilterButton.IsChecked(_vm.IsReceivedFilter);
            _sentFilterButton.IsChecked(_vm.IsSentFilter);
        }
        finally
        {
            _syncingFilterButtons = false;
        }
    }

    private void AttachItems(ObservableCollection<HistoryItemViewModel> items)
    {
        _items?.CollectionChanged -= OnItemsCollectionChanged;

        _items = items;
        _items.CollectionChanged += OnItemsCollectionChanged;
    }

    private void OnItemsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RebuildRows();
    }

    /// <summary>把 VM 的扁平历史记录按两个一条拼成双列行。</summary>
    private void RebuildRows()
    {
        _rows.Clear();
        var items = _vm.HistoryItems;
        for (var i = 0; i < items.Count; i += 2)
        {
            _rows.Add(new HistoryRowViewModel(
                items[i],
                i + 1 < items.Count ? items[i + 1] : null));
        }
    }

    protected override Element? OnBuild()
    {
        return new Grid()
            .Rows("Auto,*,Auto")
            .Children(
                BuildToolbar().Row(0),
                BuildList().Row(1).Margin(8),
                BuildStatusBar().Row(2));
    }

    // ---------------- 顶部工具栏 ----------------

    private Border BuildToolbar()
    {
        var countText = UiKit.Caption(string.Empty)
            .Bind(TextBlock.TextProperty, _vm, x => x.HistoryCountText, mode: BindingMode.OneWay)
            .CenterVertical();

        _allFilterButton = CreateFilterButton(Loc.Get("全部"), _vm.ShowAllCommand);
        _receivedFilterButton = CreateFilterButton(Loc.Get("仅接收"), _vm.ShowReceivedCommand);
        _sentFilterButton = CreateFilterButton(Loc.Get("仅发送"), _vm.ShowSentCommand);
        SyncFilterButtons();

        var left = new StackPanel()
            .Horizontal()
            .Spacing(6)
            .VerticalAlignment(VerticalAlignment.Center)
            .Children(
                UiKit.IconButton(FluentUI.arrow_left_24_regular, () => Invoke(_vm.BackCommand), Loc.Get("返回"), 16),
                UiKit.Heading(Loc.Get("传输历史")).CenterVertical(),
                Separator(18),
                _allFilterButton,
                _receivedFilterButton,
                _sentFilterButton,
                countText);

        var delete = UiKit.IconButton(FluentUI.delete_24_regular, () => Invoke(_vm.DeleteHistoryCommand), Loc.Get("清空全部记录"), 16)
            .Column(2);

        return new Border()
            .Padding(8, 6)
            .StyleSheet(FilterStyles)
            .WithTheme((theme, border) =>
            {
                border.Background(theme.Palette.ContainerBackground);
                border.BorderBrush(theme.Palette.ControlBorder);
                border.BorderThickness(new Thickness(0, 0, 0, theme.Metrics.ControlBorderThickness));
            })
            .Child(new Grid().Columns("Auto,*,Auto").Children(left.Column(0), delete));
    }

    private static Border Separator(double height = 20) => new Border()
        .Width(1)
        .Height(height)
        .Margin(2, 0)
        .CenterVertical()
        .WithTheme((theme, border) =>
        {
            border.Background(theme.Palette.ControlBorder);
        });

    // ---------------- 历史列表 ----------------

    private Border BuildList()
    {
        var template = new DelegateTemplate<HistoryRowViewModel>(
            build: context => new Grid()
                .Columns("*,6,*")
                .Margin(0, 0, 0, 6)
                .Children(
                    BuildCell(context, "L").Column(0),
                    BuildCell(context, "R").Column(2)),
            bind: (_, row, _, context) =>
            {
                BindCell(context, "L", row.Left);
                BindCell(context, "R", row.Right);
            },
            unbind: (_, _, _, _) => { });

        // 用 ItemsControl（无选中语义）而不是 ListBox，避免点击卡片后整行出现蓝色选中高亮。
        var list = new ItemsControl()
            .ItemsLayout(new RowsLayout())
            .ItemTemplate(template)
            .WithTheme((theme, c) =>
            {
                c.Background(Color.FromArgb(0, 0, 0, 0));
                c.BorderThickness(0);
            })
            .ItemsSource(new ItemsView<HistoryRowViewModel>(
                _rows,
                r => $"{r.Left?.Id ?? -1}:{r.Right?.Id ?? -1}"));

        var loading = new Border()
            .WithTheme((theme, border) =>
            {
                border.Background(theme.Palette.WindowBackground.WithAlpha(0xC0));
            })
            .Bind(UIElement.IsVisibleProperty, _vm, x => x.IsLoading, mode: BindingMode.OneWay)
            .Child(UiKit.Caption(Loc.Get("加载中..."))
                .HorizontalAlignment(HorizontalAlignment.Center)
                .VerticalAlignment(VerticalAlignment.Center));

        var loadMore = UiKit.Command(Loc.Get("加载更多"), _vm.LoadMoreCommand)
            .HorizontalAlignment(HorizontalAlignment.Center)
            .Margin(0, 6, 0, 2)
            .Bind(UIElement.IsVisibleProperty, _vm, x => x.HasMore, mode: BindingMode.OneWay);

        var body = new Grid()
            .Children(list, loading);

        return UiKit.Card(
            new Grid()
                .Rows("*,Auto")
                .Children(body.Row(0), loadMore.Row(1)),
            padding: 8);
    }

    private Border BuildStatusBar()
    {
        var filterValue = UiKit.Caption(string.Empty)
            .Bind(TextBlock.TextProperty, _vm, x => x.FilterText, mode: BindingMode.OneWay);
        var count = UiKit.Caption(string.Empty)
            .Bind(TextBlock.TextProperty, _vm, x => x.HistoryCountText, mode: BindingMode.OneWay);

        return new Border()
            .Padding(8, 3)
            .WithTheme((theme, border) =>
            {
                border.Background(theme.Palette.ContainerBackground);
                border.BorderBrush(theme.Palette.ControlBorder);
                border.BorderThickness(new Thickness(0, theme.Metrics.ControlBorderThickness, 0, 0));
            })
            .Child(new StackPanel()
                .Horizontal()
                .Spacing(8)
                .Children(UiKit.Caption(Loc.Get("筛选：")), filterValue, count));
    }

    // ---------------- 单张历史卡片 ----------------

    private sealed class CellState
    {
        public HistoryItemViewModel? Item;
        public Grid Root = null!;
        public Border IconBox = null!;
        public Image Thumb = null!;
        public TextBlock IconGlyph = null!;
        public TextBlock Direction = null!;
        public TextBlock Status = null!;
        public TextBlock Title = null!;
        public TextBlock Meta = null!;
        public Button More = null!;
        public Button Open = null!;
        public Button Reveal = null!;
        public Button Copy = null!;
        public Button Delete = null!;
        public Popup Menu = null!;
        public Color AccentColor = Color.FromArgb(0xFF, 0x00, 0x67, 0xC0);
    }

    private Border BuildCell(TemplateContext context, string prefix)
    {
        var state = new CellState();
        state.Root = new Grid();
        state.Root.WithTheme((theme, _) => state.AccentColor = theme.Palette.Accent);

        // 左侧 36×36 图标/缩略图容器
        state.Thumb = new Image()
            .StretchMode(Stretch.Uniform)
            .Width(32)
            .Height(32)
            .HorizontalAlignment(HorizontalAlignment.Center)
            .VerticalAlignment(VerticalAlignment.Center);
        state.IconGlyph = UiKit.IconText(FluentUI.document_48_regular, 22)
            .WithTheme((theme, tb) => tb.Foreground(theme.Palette.Accent))
            .HorizontalAlignment(HorizontalAlignment.Center)
            .VerticalAlignment(VerticalAlignment.Center);
        state.IconBox = new Border()
            .Width(36)
            .Height(36)
            .Margin(0, 0, 8, 0)
            .CornerRadius(2)
            .BorderThickness(1)
            .WithTheme((theme, border) =>
            {
                border.Background(theme.Palette.ControlBackground);
                border.BorderBrush(theme.Palette.ControlBorder);
            })
            .Column(0)
            .VerticalAlignment(VerticalAlignment.Center)
            .Child(new Grid().Children(state.Thumb, state.IconGlyph));

        // 行 1：方向 · 状态 · 失败原因
        state.Direction = new TextBlock().FontSize(11)
            .WithTheme((theme, tb) => tb.Foreground(theme.Palette.DisabledText));
        state.Status = new TextBlock().FontSize(11)
            .TextTrimming(TextTrimming.CharacterEllipsis);
        var topLine = new StackPanel()
            .Horizontal()
            .Spacing(4)
            .Children(state.Direction, state.Status);

        state.Title = new TextBlock()
            .Bold()
            .Margin(0, 1, 0, 0)
            .TextTrimming(TextTrimming.CharacterEllipsis);
        state.Meta = new TextBlock()
            .FontSize(11)
            .Margin(0, 1, 0, 0)
            .TextTrimming(TextTrimming.CharacterEllipsis)
            .WithTheme((theme, tb) => tb.Foreground(theme.Palette.DisabledText));

        var info = new StackPanel()
            .Vertical()
            .Column(1)
            .VerticalAlignment(VerticalAlignment.Center)
            .Children(topLine, state.Title, state.Meta);

        // 「…」菜单（Popup 内四个操作项）
        static Button MenuButton(string text)
        {
            return new Button()
                .Content(text)
                .Background(Color.FromArgb(0, 0, 0, 0))
                .BorderThickness(0)
                .HorizontalAlignment(HorizontalAlignment.Stretch);
        }

        state.Open = MenuButton(Loc.Get("打开文件"));
        state.Open.OnClick(() =>
        {
            if (state.Item is { } item && _vm.OpenFileCommand.CanExecute(item))
            {
                _vm.OpenFileCommand.Execute(item);
            }

            state.Menu.IsOpen = false;
        });
        state.Reveal = MenuButton(Loc.Get("在文件管理器中显示"));
        state.Reveal.OnClick(() =>
        {
            if (state.Item is { } item && _vm.ShowInFileManagerCommand.CanExecute(item))
            {
                _vm.ShowInFileManagerCommand.Execute(item);
            }

            state.Menu.IsOpen = false;
        });
        state.Copy = MenuButton(Loc.Get("复制全文"));
        state.Copy.OnClick(() =>
        {
            if (state.Item is { } item && _vm.CopyMessageCommand.CanExecute(item))
            {
                _vm.CopyMessageCommand.Execute(item);
            }

            state.Menu.IsOpen = false;
        });
        state.Delete = MenuButton(Loc.Get("从历史记录中删除"));
        state.Delete.OnClick(() =>
        {
            if (state.Item is { } item && _vm.DeleteSingleHistoryCommand.CanExecute(item))
            {
                _vm.DeleteSingleHistoryCommand.Execute(item);
            }

            state.Menu.IsOpen = false;
        });

        var menuPanel = new StackPanel()
            .Vertical()
            .Spacing(2)
            .Children(state.Open, state.Reveal, state.Copy, state.Delete);
        var menuCard = new Border()
            .Padding(4)
            .MinWidth(170)
            .WithTheme((theme, border) =>
            {
                border.Background(theme.Palette.ContainerBackground);
                border.BorderBrush(theme.Palette.ControlBorder);
                border.BorderThickness(theme.Metrics.ControlBorderThickness);
                border.CornerRadius(theme.Metrics.ControlCornerRadius);
            })
            .Child(menuPanel);

        state.More = new Button()
            .Content(UiKit.IconText(FluentUI.more_vertical_24_regular, 16))
            .Background(Color.FromArgb(0, 0, 0, 0))
            .BorderThickness(0)
            .Width(28)
            .Height(28)
            .Column(2)
            .VerticalAlignment(VerticalAlignment.Center)
            .ToolTip(Loc.Get("更多操作"));
        state.Menu = new Popup()
            .Placement(PopupAnchorSide.Below)
            .StaysOpen(false)
            .Content(menuCard)
            .PlacementTarget(state.More);
        state.More.OnClick(() => state.Menu.IsOpen = !state.Menu.IsOpen);

        state.Root.Columns("Auto,*,Auto")
            .Padding(6, 5)
            .Children(state.IconBox, info, state.More);

        var card = new Border()
            .Padding(0)
            .WithTheme((theme, border) =>
            {
                border.Background(theme.Palette.ContainerBackground);
                border.BorderBrush(theme.Palette.ControlBorder);
                border.BorderThickness(theme.Metrics.ControlBorderThickness);
                border.CornerRadius(theme.Metrics.ControlCornerRadius);
            })
            .Child(state.Root);
        card.Tag = state;

        return card.Register(context, $"{prefix}_Root");
    }

    private void BindCell(TemplateContext context, string prefix, HistoryItemViewModel? item)
    {
        var card = context.Get<Border>($"{prefix}_Root");
        if (card.Tag is not CellState state)
        {
            return;
        }

        if (item is null)
        {
            card.IsVisible = false;
            state.Item = null;
            state.Menu.IsOpen = false;
            return;
        }

        card.IsVisible = true;
        state.Item = item;
        state.Menu.IsOpen = false;

        // 图标 / 缩略图
        var extension = Path.GetExtension(item.FileName).ToLowerInvariant();
        var isImage = FileTypeHelper.IsImageFile(extension);
        var localPath = isImage ? item.ResolveLocalFile() : null;
        IImageSource? thumbSource = null;
        if (localPath is not null)
        {
            try
            {
                var info = new FileInfo(localPath);
                if (info.Exists && info.Length is > 0 and <= 8 * 1024 * 1024)
                {
                    thumbSource = ImageSource.FromBytes(File.ReadAllBytes(localPath));
                }
            }
            catch (Exception)
            {
                thumbSource = null;
            }
        }

        if (thumbSource is not null)
        {
            state.Thumb.Source = thumbSource;
            state.Thumb.IsVisible = true;
            state.IconGlyph.IsVisible = false;
        }
        else
        {
            state.Thumb.Source = null;
            state.Thumb.IsVisible = false;
            state.IconGlyph.IsVisible = true;
            state.IconGlyph.Text = item.IsMessage ? FluentUI.document_48_regular : GetFileIcon(extension);
        }

        // 方向 / 状态 / 失败原因
        state.Direction.Text = item.DirectionText;
        state.Status.Text = item.StatusDetailText;
        state.Status.Foreground(item.IsSuccess
            ? state.AccentColor
            : Color.FromArgb(0xFF, 0xC4, 0x2B, 0x1C));

        // 标题 / 时间 · 大小 · 对端
        state.Title.Text = item.DisplayTitle;
        state.Meta.Text = item.MetaText;

        // 菜单项显隐与使能
        state.Open.IsVisible = item.IsFileRecord;
        state.Open.IsEnabled = item.HasFile;
        state.Reveal.IsVisible = item.IsFileRecord;
        state.Reveal.IsEnabled = item.HasFile;
        state.Copy.IsVisible = item.IsMessage;
    }

    private static string GetFileIcon(string extension)
    {
        if (FileTypeHelper.IsImageFile(extension))
        {
            return FluentUI.image_48_regular;
        }

        if (FileTypeHelper.IsVideoFile(extension))
        {
            return FluentUI.video_48_regular;
        }

        if (FileTypeHelper.IsAudioFile(extension))
        {
            return FluentUI.music_note_1_24_regular;
        }

        if (FileTypeHelper.IsCompressedFile(extension))
        {
            return FluentUI.folder_zip_24_regular;
        }

        return FluentUI.document_48_regular;
    }

    private static void Invoke(System.Windows.Input.ICommand command)
    {
        if (command.CanExecute(null))
        {
            command.Execute(null);
        }
    }
}
