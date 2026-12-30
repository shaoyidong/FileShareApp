using System;
using FileShare.Desktop.MewUI.Services;
using FileShare.Presentation;
using FileShare.Presentation.Abstractions;

namespace FileShare.Desktop.MewUI.Helpers;

/// <summary>把 MewUI 的 <see cref="IAppHost"/> 适配为共享 <see cref="IDesktopAppHost"/> 契约。</summary>
internal sealed class MewDesktopAppHost : IDesktopAppHost
{
    private readonly IAppHost _appHost;

    public MewDesktopAppHost(IAppHost appHost)
    {
        _appHost = appHost ?? throw new ArgumentNullException(nameof(appHost));
    }

    public bool HasMainWindow => _appHost.MainWindow is not null;

    public bool IsMainWindowInactive => _appHost.MainWindow is { IsActive: false };

    public bool IsMainWindowBackground => _appHost.IsMainWindowBackground;

    public void ActivateMainWindow() => _appHost.ActivateMainWindow();
}
