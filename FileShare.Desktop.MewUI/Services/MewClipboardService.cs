using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Aprillz.MewUI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using FileShare.Presentation.Services;

namespace FileShare.Desktop.MewUI.Services;

/// <summary>
/// MewUI 剪贴板实现：文本走 MewUI 的 <see cref="Aprillz.MewUI.Platform.PlatformServices.Clipboard"/>，
/// Windows 下的文件列表（CF_HDROP）直接读 Win32 剪贴板；读取优先级保持 文件 → 文本。
/// </summary>
public sealed partial class MewClipboardService : IClipboardService
{
    private readonly ILogger<MewClipboardService> _logger;

    public MewClipboardService(ILogger<MewClipboardService>? logger = null)
    {
        _logger = logger ?? NullLogger<MewClipboardService>.Instance;
    }

    public Task<bool> SetTextAsync(string text)
    {
        try
        {
            var clipboard = Application.Current?.PlatformServices?.Clipboard;
            if (clipboard is null)
            {
                return Task.FromResult(false);
            }

            return Task.FromResult(clipboard.TrySetText(text ?? string.Empty));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "写入剪贴板失败");
            return Task.FromResult(false);
        }
    }

    public Task<ClipboardContent?> ReadAsync()
    {
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                var textOnly = ReadTextFromMewUI();
                return Task.FromResult<ClipboardContent?>(string.IsNullOrWhiteSpace(textOnly)
                    ? ClipboardContent.Empty
                    : new ClipboardContent(ClipboardContentKind.Text, Array.Empty<string>(), textOnly, null));
            }

            var files = ReadFileDropList();
            if (files.Count > 0)
            {
                return Task.FromResult<ClipboardContent?>(new ClipboardContent(ClipboardContentKind.Files, files, null, null));
            }

            var text = ReadUnicodeText() ?? ReadTextFromMewUI();
            return Task.FromResult<ClipboardContent?>(string.IsNullOrWhiteSpace(text)
                ? ClipboardContent.Empty
                : new ClipboardContent(ClipboardContentKind.Text, Array.Empty<string>(), text, null));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "读取剪贴板失败");
            return Task.FromResult<ClipboardContent?>(ClipboardContent.Empty);
        }
    }

    private static string? ReadTextFromMewUI()
    {
        try
        {
            var clipboard = Application.Current?.PlatformServices?.Clipboard;
            if (clipboard is null)
            {
                return null;
            }

            return clipboard.TryGetText(out var text) ? text : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ---------------- Win32 剪贴板（CF_HDROP / CF_UNICODETEXT） ----------------

    private const uint CF_UNICODETEXT = 13;
    private const uint CF_HDROP = 15;

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenClipboard(IntPtr hWndNewOwner);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseClipboard();

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial IntPtr GetClipboardData(uint uFormat);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsClipboardFormatAvailable(uint format);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial IntPtr GlobalLock(IntPtr hMem);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalUnlock(IntPtr hMem);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial UIntPtr GlobalSize(IntPtr hMem);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint DragQueryFileW(IntPtr hDrop, uint iFile, StringBuilder? lpszFile, uint cch);

    private static bool TryOpenClipboard()
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            if (OpenClipboard(IntPtr.Zero))
            {
                return true;
            }

            System.Threading.Thread.Sleep(15);
        }

        return false;
    }

    private static List<string> ReadFileDropList()
    {
        var paths = new List<string>();
        if (!IsClipboardFormatAvailable(CF_HDROP) || !TryOpenClipboard())
        {
            return paths;
        }

        try
        {
            var handle = GetClipboardData(CF_HDROP);
            if (handle == IntPtr.Zero)
            {
                return paths;
            }

            var count = DragQueryFileW(handle, 0xFFFFFFFF, null, 0);
            var builder = new StringBuilder(1024);
            for (uint i = 0; i < count; i++)
            {
                builder.Clear();
                var length = DragQueryFileW(handle, i, builder, (uint)builder.Capacity);
                if (length == 0)
                {
                    continue;
                }

                var path = builder.ToString();
                if (File.Exists(path))
                {
                    paths.Add(path);
                }
                else if (Directory.Exists(path))
                {
                    try
                    {
                        paths.AddRange(Directory.GetFiles(path, "*", SearchOption.AllDirectories));
                    }
                    catch (Exception)
                    {
                        // 无法枚举的目录跳过
                    }
                }
            }
        }
        finally
        {
            CloseClipboard();
        }

        return paths;
    }

    private static string? ReadUnicodeText()
    {
        if (!IsClipboardFormatAvailable(CF_UNICODETEXT) || !TryOpenClipboard())
        {
            return null;
        }

        try
        {
            var handle = GetClipboardData(CF_UNICODETEXT);
            if (handle == IntPtr.Zero)
            {
                return null;
            }

            var pointer = GlobalLock(handle);
            if (pointer == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                return Marshal.PtrToStringUni(pointer);
            }
            finally
            {
                GlobalUnlock(handle);
            }
        }
        finally
        {
            CloseClipboard();
        }
    }
}
