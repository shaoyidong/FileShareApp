using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using FileShare.Presentation.Services;

namespace FileShare.Desktop.Services;

/// <summary>
/// Avalonia 文件 / 文件夹选择器：把 <see cref="IStorageProvider"/> 适配为共享的字符串路径契约。
/// </summary>
public sealed class AvaloniaPickerService : IPickerService
{
    private readonly IClassicDesktopStyleApplicationLifetime _appLifetime;

    public AvaloniaPickerService(IClassicDesktopStyleApplicationLifetime appLifetime)
    {
        _appLifetime = appLifetime;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<string>> OpenFilePickerAsync(string title, bool allowMultiple = true)
    {
        var topLevel = TopLevel.GetTopLevel(_appLifetime.MainWindow);
        if (topLevel?.StorageProvider == null)
        {
            return Array.Empty<string>();
        }

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = allowMultiple
        });

        if (files.Count == 0)
        {
            return Array.Empty<string>();
        }

        var paths = new List<string>(files.Count);
        foreach (var file in files)
        {
            paths.Add(ToLocalPath(file.Path));
        }

        return paths;
    }

    /// <inheritdoc/>
    public async Task<string?> OpenFolderPickerAsync(string title)
    {
        var topLevel = TopLevel.GetTopLevel(_appLifetime.MainWindow);
        if (topLevel?.StorageProvider == null)
        {
            return null;
        }

        var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false
        });

        return folders.Count == 0 ? null : ToLocalPath(folders[0].Path);
    }

    private static string ToLocalPath(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeFile ? uri.LocalPath : uri.OriginalString;
}