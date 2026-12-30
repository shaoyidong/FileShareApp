using System;
using System.Windows.Input;
using Aprillz.MewUI;
using Aprillz.MewUI.Controls;

namespace FileShare.Desktop.MewUI.Views;

/// <summary>视图层共用的轻量样式/控件工厂（统一卡片、按钮、标题的观感）。</summary>
internal static class UiKit
{
    /// <summary>应用窗口图标（嵌入资源 Assets\logo.ico，不依赖输出目录里的文件）。</summary>
    public static IconSource? WindowIcon => Helpers.AppIcon.WindowIcon;

    private const string IconFontResourceName = "FileShare.Desktop.MewUI.Assets.Fonts.FluentSystemIcons-Regular.ttf";

    private static readonly Lazy<FontResource?> IconFont = new(LoadIconFont, isThreadSafe: true);

    private static FontResource? LoadIconFont()
    {
        try
        {
            var assembly = typeof(UiKit).Assembly;
            using var stream = assembly.GetManifestResourceStream(IconFontResourceName);
            return stream is null ? null : FontResources.Register(stream, ".ttf", "FluentSystemIcons-Regular");
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Fluent 图标字体族名（从嵌入字体注册得到；加载失败时为 null，退回普通文字字形）。</summary>
    public static string? IconFontFamily => IconFont.Value?.FontFamily;

    /// <summary>一个 Fluent 图标字形（FluentUI.* 常量）。</summary>
    public static TextBlock IconText(string glyph, double fontSize = 16, bool accent = false)
    {
        var text = new TextBlock().Text(glyph).FontSize(fontSize);
        if (IconFontFamily is { Length: > 0 } family)
        {
            text.FontFamily(family);
        }

        if (accent)
        {
            text.WithTheme((theme, tb) => tb.Foreground(theme.Palette.Accent));
        }

        return text;
    }

    /// <summary>无边框透明底的图标按钮（工具栏 / 卡片操作）。</summary>
    public static Button IconButton(string glyph, Action onClick, string? tooltip = null, double fontSize = 16, bool accent = false)
    {
        var button = new Button()
            .Content(IconText(glyph, fontSize, accent))
            .Background(Color.FromArgb(0, 0, 0, 0))
            .BorderThickness(0)
            .OnClick(onClick);
        if (!string.IsNullOrEmpty(tooltip))
        {
            button.ToolTip(tooltip!);
        }

        return button;
    }

    /// <summary>带主题配色的卡片容器。</summary>
    public static Border Card(UIElement child, double padding = 14, double spacing = 0) => new Border()
        .Padding(padding)
        .WithTheme((theme, border) =>
        {
            border.Background(theme.Palette.ContainerBackground);
            border.BorderBrush(theme.Palette.ControlBorder);
            border.BorderThickness(theme.Metrics.ControlBorderThickness);
            border.CornerRadius(theme.Metrics.ControlCornerRadius);
        })
        .Child(child);

    /// <summary>分区标题。</summary>
    public static TextBlock Heading(string text) => new TextBlock().Text(text).FontSize(15).SemiBold();

    /// <summary>次要说明文字（小号、禁用色）。</summary>
    public static TextBlock Caption(string text) => new TextBlock()
        .Text(text)
        .FontSize(ThemeFontSize.Small)
        .WithTheme((theme, tb) => tb.Foreground(theme.Palette.DisabledText));

    /// <summary>把按钮点击接到带参数 <see cref="ICommand"/>（执行前先检查 CanExecute）。</summary>
    public static Button Command(string text, ICommand command, Func<object?> parameter) =>
        new Button()
            .Content(text)
            .OnClick(() =>
            {
                var value = parameter?.Invoke();
                if (command.CanExecute(value))
                {
                    command.Execute(value);
                }
            });

    /// <summary>无参命令按钮。</summary>
    public static Button Command(string text, ICommand command) =>
        new Button()
            .Content(text)
            .OnClick(() =>
            {
                if (command.CanExecute(null))
                {
                    command.Execute(null);
                }
            });

    /// <summary>强调色实心按钮（主操作）。</summary>
    public static Button AccentCommand(string text, ICommand command) =>
        Command(text, command).WithTheme((theme, button) =>
        {
            button.Background(theme.Palette.Accent);
            button.Foreground(theme.Palette.AccentText);
        });

    /// <summary>已选中的筛选按钮（用主题强调色区分）。</summary>
    public static Button AccentButton(string text, Action onClick) =>
        new Button()
            .Content(text)
            .OnClick(onClick)
            .WithTheme((theme, button) =>
            {
                button.Background(theme.Palette.Accent);
                button.Foreground(theme.Palette.AccentText);
            });

    /// <summary>表单中的一行：左侧标签 + 右侧控件（可选提示文字）。</summary>
    public static Grid FormRow(string label, UIElement editor, string? hint = null)
    {
        var caption = Caption(label);

        if (string.IsNullOrEmpty(hint))
        {
            return new Grid()
                .Columns("150,*")
                .Spacing(8)
                .Children(caption.CenterVertical(), editor.Column(1));
        }

        return new Grid()
            .Columns("150,*")
            .Rows("Auto,Auto")
            .Spacing(4)
            .Children(
                caption.Margin(0, 8, 0, 0),
                editor.Column(1),
                Caption(hint!).Column(1).Row(1));
    }
}
