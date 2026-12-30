using FileShare.Core.Models;

namespace FileShare.Presentation.Models;

/// <summary>语言下拉项。</summary>
public sealed record LanguageOption(string Code, string Text);

/// <summary>主题 / 主题模式下拉项（id 来自主题包或官方模式）。</summary>
public sealed record ThemeOption(string Id, string Name);

/// <summary>设备类型下拉项。</summary>
public sealed record DeviceTypeOption(DeviceType Value, string Text);