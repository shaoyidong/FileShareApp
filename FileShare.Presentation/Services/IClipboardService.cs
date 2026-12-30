using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace FileShare.Presentation.Services;

/// <summary>剪贴板内容的优先级：文件 → 图片 → 文本，与「发送剪贴板」的既有行为一致。</summary>
public enum ClipboardContentKind
{
    Empty,
    Text,
    Image,
    Files
}

/// <summary>剪贴板内容快照。</summary>
public sealed record ClipboardContent(
    ClipboardContentKind Kind,
    IReadOnlyList<string> FilePaths,
    string? Text,
    string? ImagePath)
{
    public static ClipboardContent Empty { get; } =
        new(ClipboardContentKind.Empty, Array.Empty<string>(), null, null);
}

/// <summary>
/// 系统剪贴板服务：调用方不直接接触平台剪贴板 API，方便平台替换与单元测试。
/// </summary>
public interface IClipboardService
{
    Task<bool> SetTextAsync(string text);

    /// <returns>null 表示剪贴板不可用；否则返回当前可发送内容的快照。</returns>
    Task<ClipboardContent?> ReadAsync();
}

/// <summary>设计器 / 单元测试使用的空实现。</summary>
public sealed class NullClipboardService : IClipboardService
{
    public static readonly NullClipboardService Instance = new();

    public Task<bool> SetTextAsync(string text) => Task.FromResult(false);

    public Task<ClipboardContent?> ReadAsync() =>
        Task.FromResult<ClipboardContent?>(null);
}