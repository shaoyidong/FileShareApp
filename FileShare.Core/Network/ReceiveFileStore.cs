using FileShare.Core.Common;
using FileShare.Core.Models;
using FileShare.Core.Services;
using Microsoft.Extensions.Logging;

namespace FileShare.Core.Network;

/// <summary>
/// 接收文件在磁盘上的落点决策：目标路径解析、可用空间预检、临时文件提交与清理。
/// </summary>
/// <remarks>
/// 从 <see cref="TcpFileTransferService"/> 拆出，让「文件放哪里」与「字节怎么传」可以各自演进；
/// 断点续传要求请求阶段与数据阶段解析出同一个 .part 路径，因此这里不持有任何传输状态，
/// 只做纯路径/落盘判定。
/// </remarks>
internal sealed class ReceiveFileStore
{
    /// <summary>空间预检时预留的余量，避免刚好写满磁盘。</summary>
    private const long FreeSpaceMargin = 64L * 1024 * 1024;

    private readonly IPlatformDirectoryService _directoryService;
    private readonly FileNameConflictPolicy _conflictPolicy;
    private readonly ILogger _logger;

    public ReceiveFileStore(
        IPlatformDirectoryService directoryService,
        FileNameConflictPolicy conflictPolicy,
        ILogger logger)
    {
        _directoryService = directoryService;
        _conflictPolicy = conflictPolicy;
        _logger = logger;
    }

    /// <summary>
    /// 解析接收目标（保存目录 + 正式路径 + .part 临时路径）。请求阶段与数据阶段共用同一结果，
    /// 这样断点续传时两边能定位到同一个 .part 文件。
    /// </summary>
    public ReceiveTarget ResolveTargets(TransferRequest request, FileTransferInfo transferInfo)
    {
        var saveRoot = transferInfo.SavePath;
        if (string.IsNullOrEmpty(saveRoot))
        {
            saveRoot = FileTypeHelper.GetDirectoryByFileType(request.FileName, _directoryService);
        }

        var relativePath = FileNameHelper.SanitizeRelativePath(transferInfo.RelativePath);
        var safeFileName = FileNameHelper.SanitizeFileName(request.FileName);
        string? relativeDirectory = null;

        if (!string.IsNullOrEmpty(relativePath))
        {
            var relativeName = Path.GetFileName(relativePath);
            var relativeDir = Path.GetDirectoryName(relativePath);

            if (!string.IsNullOrEmpty(relativeName))
            {
                safeFileName = FileNameHelper.SanitizeFileName(relativeName, safeFileName);
            }

            if (!string.IsNullOrEmpty(relativeDir))
            {
                relativeDirectory = relativeDir;
            }
        }

        var targetDirectory = string.IsNullOrEmpty(relativeDirectory)
            ? saveRoot
            : Path.Combine(saveRoot, relativeDirectory);

        var finalFilePath = FileNameHelper.ResolveTargetPath(targetDirectory, safeFileName, _conflictPolicy);

        return new ReceiveTarget(targetDirectory, finalFilePath, finalFilePath + ".part");
    }

    /// <summary>
    /// 判断能否从上次中断处续传：.part 存在且长度在 (0, fileSize) 之间时返回该长度，否则返回 0。
    /// <para>长度已不小于目标大小时说明旧临时文件不可用（残留/脏数据），顺手清掉，避免影响下一次传输。</para>
    /// </summary>
    public long DetectResumeOffset(string partPath, long fileSize)
    {
        if (!File.Exists(partPath))
        {
            return 0;
        }

        var length = new FileInfo(partPath).Length;
        if (length > 0 && length < fileSize)
        {
            return length;
        }

        if (length >= fileSize)
        {
            DeleteQuietly(partPath);
        }

        return 0;
    }

    /// <summary>
    /// 判断目标目录所在磁盘是否有足够空间（预留 64MB 余量）。无法判断时放行。
    /// </summary>
    public bool HasEnoughFreeSpace(string directory, long requiredBytes)
    {
        try
        {
            var fullPath = Path.GetFullPath(directory);
            var root = Path.GetPathRoot(fullPath);

            // Unix 系（含 Android/iOS）的挂载点往往不是 "/"：
            // 如 Android 的 /storage/emulated/0 实际位于 /data 分区，用 "/" 查询拿到的是系统分区，
            // 可用空间极小会误判"磁盘空间不足"。此时跳过预检，由后续写入报错即可。
            if (string.IsNullOrEmpty(root) || root == "/")
            {
                return true;
            }

            var drive = new DriveInfo(root);
            if (!drive.IsReady)
            {
                return true;
            }

            return drive.AvailableFreeSpace > requiredBytes + FreeSpaceMargin;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // 网络路径、权限受限等情况无法判断，交给后续写入去报错
            _logger.LogDebug(ex, "无法判断目录可用空间，跳过预检: {Directory}", directory);
            return true;
        }
    }

    /// <summary>
    /// 把临时文件提交为正式文件（同样遵守同名策略，避免与其他并发传输/已有文件冲突）。
    /// 成功返回 true，并通过 <paramref name="committedPath"/> 返回最终文件路径；
    /// 保存目录、文件名等由调用方从最终路径自行解析。
    /// </summary>
    public bool Commit(string partPath, string finalPath, out string committedPath)
    {
        committedPath = string.Empty;
        try
        {
            if (!File.Exists(partPath))
            {
                _logger.LogWarning("临时文件不存在，无法提交: {Path}", partPath);
                return false;
            }

            var directory = Path.GetDirectoryName(finalPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            if (File.Exists(finalPath) && _conflictPolicy == FileNameConflictPolicy.Rename)
            {
                finalPath = FileNameHelper.ResolveTargetPath(directory ?? string.Empty, Path.GetFileName(finalPath), _conflictPolicy);
            }

            File.Move(partPath, finalPath, overwrite: true);
            committedPath = finalPath;

            _logger.LogDebug("文件已保存: {Path}", finalPath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _logger.LogError(ex, "提交接收文件失败: {Part} -> {Final}", partPath, finalPath);
            DeleteQuietly(partPath);
            return false;
        }
    }

    /// <summary>
    /// 安静地删除文件：不存在或被占用时只记调试日志，临时文件清理失败不应影响传输结果。
    /// </summary>
    public void DeleteQuietly(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "删除临时文件失败: {Path}", path);
        }
    }
}

/// <summary>
/// 一个接收任务在磁盘上的三个落点。请求阶段算出后缓存，数据/校验阶段复用。
/// </summary>
internal readonly record struct ReceiveTarget(string Directory, string FinalPath, string PartPath);
