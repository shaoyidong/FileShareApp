using Microsoft.Maui.Controls.Xaml;
using Shyd.Prism.Localization;

namespace FileShare.Mobile.Localization;

/// <summary>
/// XAML 标记扩展：<c>Text="{loc:Tr 中文原文}"</c> → 当前语言译文。
/// <para>key 一律使用中文原文（源语言 zh-CN），译文由 Localization/packs/*.json 提供。</para>
/// </summary>
[ContentProperty(nameof(Text))]
[AcceptEmptyServiceProvider]
public sealed class TrExtension : IMarkupExtension<string>
{
    /// <summary>中文原文（同时作为翻译 key）。</summary>
    public string Text { get; set; } = string.Empty;

    public string ProvideValue(IServiceProvider serviceProvider) => L.Get(Text);

    object IMarkupExtension.ProvideValue(IServiceProvider serviceProvider) => ProvideValue(serviceProvider);
}

/// <summary>C# 侧的取译文简写（key 为中文原文），对应桌面端的 Loc.Get / Loc.F。</summary>
public static class L
{
    /// <summary>取译文；未初始化或缺失译文时回退为 key 本身。</summary>
    public static string Get(string key) => Loc.Get(key);

    /// <summary>取带参数的译文（key 内使用 {0} {1} ...）。</summary>
    public static string F(string key, params object[] args) => Loc.F(key, args);
}
