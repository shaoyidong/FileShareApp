using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using FileShare.Presentation.Services;

namespace FileShare.Desktop.MewUI.Services;

/// <summary>
/// MewUI 文件 / 文件夹选择器：文件 / 文件夹选择由 MewUI 的原生对话框 API 提供。
/// </summary>
public sealed class MewPickerService : IPickerService
{
    private readonly IAppHost _appHost;

    public MewPickerService(IAppHost appHost)
    {
        _appHost = appHost;
    }

    public async Task<IReadOnlyList<string>> OpenFilePickerAsync(string title, bool allowMultiple = true)
    {
        try
        {
            var files = await FileDialog.OpenFilesAsync(new OpenFileDialogOptions
            {
                Owner = _appHost.MainWindow,
                Title = title,
                Multiselect = allowMultiple,
                PreferNative = true
            }, CancellationToken.None).ConfigureAwait(true);

            return files is { Length: > 0 } ? files : Array.Empty<string>();
        }
        catch (Exception)
        {
            return Array.Empty<string>();
        }
    }

    public async Task<string?> OpenFolderPickerAsync(string title)
    {
        try
        {
            return await FileDialog.SelectFolderAsync(new FolderDialogOptions
            {
                Owner = _appHost.MainWindow,
                Title = title,
                PreferNative = true
            }, CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception)
        {
            return null;
        }
    }
}