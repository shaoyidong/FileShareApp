using System.IO;

namespace FileShare.Mobile.Services;

/// <summary>外部应用通过系统「分享 / 打开方式」交给 FileShare 的单个文件。</summary>
/// <param name="Path">本地可读路径（content:// 已拷贝到缓存，file:// 为原始路径）。</param>
/// <param name="DisplayName">原始文件名，用于界面展示与传输列表。</param>
/// <param name="Size">文件字节数。</param>
public sealed record PendingShareFile(string Path, string DisplayName, long Size);

/// <summary>外部应用传入的待发送内容（文件或文本），先进入待发送状态，选定设备后再发送。</summary>
public sealed class PendingShare
{
    public IReadOnlyList<PendingShareFile> Files { get; init; } = Array.Empty<PendingShareFile>();

    public string? Text { get; init; }

    /// <summary>为 content:// 内容拷贝的临时目录，发送完成或取消后删除。</summary>
    public string? TempDirectory { get; init; }

    public bool HasFiles => Files.Count > 0;
}

/// <summary>
/// 「先文件后设备」待发送队列：Android 层把系统分享 / 打开方式传入的内容解析并拷贝到缓存后放入，
/// 首页展示待发送卡片；用户点击设备卡片时取走并发送。
/// 这样系统级的「打开方式 / 分享到 FileShare」可以直接选设备发送，而应用内仍保留「先选设备再选内容」。
/// </summary>
public sealed class ExternalShareCoordinator
{
    private readonly object _lock = new();
    private PendingShare? _pending;

    /// <summary>待发送内容变化（设置 / 取走 / 取消）。可能来自后台线程，订阅方需自行切回 UI 线程。</summary>
    public event Action? Changed;

    public PendingShare? Current
    {
        get
        {
            lock (_lock)
            {
                return _pending;
            }
        }
    }

    public void Set(PendingShare share)
    {
        PendingShare? replaced;
        lock (_lock)
        {
            replaced = _pending;
            _pending = share;
        }

        if (replaced is not null)
        {
            DeleteCache(replaced);
        }

        Changed?.Invoke();
    }

    /// <summary>取走待发送内容（不删除缓存，由发送完成后调用方清理）。</summary>
    public PendingShare? Take()
    {
        PendingShare? taken;
        lock (_lock)
        {
            taken = _pending;
            _pending = null;
        }

        if (taken is not null)
        {
            Changed?.Invoke();
        }

        return taken;
    }

    /// <summary>取消待发送内容并清理缓存。</summary>
    public void Clear()
    {
        var pending = Take();
        if (pending is not null)
        {
            DeleteCache(pending);
        }
    }

    /// <summary>删除为外部分享内容拷贝的临时目录（原始路径文件不会受影响）。</summary>
    public static void DeleteCache(PendingShare share)
    {
        if (string.IsNullOrEmpty(share.TempDirectory))
        {
            return;
        }

        try
        {
            if (Directory.Exists(share.TempDirectory))
            {
                Directory.Delete(share.TempDirectory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 缓存清理失败不影响功能，系统回收缓存目录时也会清理
        }
    }
}
