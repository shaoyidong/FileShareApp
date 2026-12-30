using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using FileShare.Presentation.Abstractions;

namespace FileShare.Desktop.Helpers;

/// <summary>把 Avalonia 的桌面生命周期适配为共享 <see cref="IDesktopAppHost"/> 契约。</summary>
internal sealed class AvaloniaDesktopAppHost : IDesktopAppHost
{
    private readonly IClassicDesktopStyleApplicationLifetime? _lifetime;

    public AvaloniaDesktopAppHost(IClassicDesktopStyleApplicationLifetime? lifetime)
    {
        _lifetime = lifetime;
    }

    public bool HasMainWindow => _lifetime?.MainWindow is not null;

    public bool IsMainWindowInactive => _lifetime?.MainWindow is { IsActive: false };

    public bool IsMainWindowBackground
    {
        get
        {
            var window = _lifetime?.MainWindow;
            return window is not null &&
                   (!window.IsVisible || window.WindowState == WindowState.Minimized);
        }
    }

    public void ActivateMainWindow()
    {
        var window = _lifetime?.MainWindow;
        if (window is null)
        {
            return;
        }

        window.Show();
        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }

        window.Activate();
    }
}
