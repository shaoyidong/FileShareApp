using System;
using FileShare.Presentation.Services;

namespace FileShare.Desktop.Helpers;

/// <summary>把 Shyd.Prism 的 Toast 服务适配为共享的 <see cref="IToastService"/> 契约。</summary>
internal sealed class DesktopToastServiceAdapter : IToastService
{
    private readonly Shyd.Prism.Notifications.IToastService _inner;

    public DesktopToastServiceAdapter(Shyd.Prism.Notifications.IToastService inner)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    }

    public void Show(string title, string message, Action? onClick = null, string? hint = null) =>
        _inner.Show(title, message, onClick, hint);
}
