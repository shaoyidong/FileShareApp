#if ANDROID
using FileShare.Core.Models;
using FileShare.Core.Models.Entities;
using FileShare.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace FileShare.Mobile.Services;

/// <summary>
/// 移动端专属的数据库服务包装：接收文件先由 Core 按普通路径写入应用专属暂存目录，
/// 在写入「已完成」接收历史前，通过 <see cref="AndroidMediaStorePublisher"/> 发布到
/// MediaStore 公共分类目录，并让历史记录保存最终公共路径 / content URI。
/// Core 与桌面端无需感知 Android 的 Scoped Storage 细节。
/// </summary>
public sealed class AndroidReceivedFileDatabaseService : IDatabaseService
{
    private readonly IDatabaseService _inner;
    private readonly AndroidDirectoryService _directoryService;
    private readonly ILogger _logger;

    public AndroidReceivedFileDatabaseService(
        IDatabaseService inner,
        AndroidDirectoryService directoryService,
        ILoggerFactory? loggerFactory = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _directoryService = directoryService ?? throw new ArgumentNullException(nameof(directoryService));
        _logger = loggerFactory?.CreateLogger<AndroidReceivedFileDatabaseService>()
                  ?? NullLogger<AndroidReceivedFileDatabaseService>.Instance;
    }

    public string GetOrCreateDeviceId() => _inner.GetOrCreateDeviceId();

    public async Task<bool> AddSingleReceiveHistoryAsync(ReceiveHistoryEntity receiveHistory)
    {
        if (ShouldPublish(receiveHistory))
        {
            await PublishReceivedFileAsync(receiveHistory).ConfigureAwait(false);
        }

        if (receiveHistory.Direction == TransferDirection.Send)
        {
            ApplyPickedFileOrigin(receiveHistory);
        }

        return await _inner.AddSingleReceiveHistoryAsync(receiveHistory).ConfigureAwait(false);
    }

    /// <summary>
    /// 发送记录实际使用的 FilePath 是系统选择器复制到应用缓存的可读副本；
    /// 把选择时捕获到的原始公共目录写入 SavePath，历史文件信息即可显示真实来源路径，
    /// 而无需修改 Core 的发送流程。
    /// </summary>
    private static void ApplyPickedFileOrigin(ReceiveHistoryEntity entity)
    {
        if (!string.IsNullOrWhiteSpace(entity.SavePath) || string.IsNullOrWhiteSpace(entity.FilePath))
        {
            return;
        }

        var originalPath = FileShare.Mobile.Platforms.Android.AndroidPickedFileOrigins
            .ResolveOriginalPath(entity.FilePath, entity.FileName, entity.FileSize);
        if (!string.IsNullOrWhiteSpace(originalPath))
        {
            entity.SavePath = Path.GetDirectoryName(originalPath) ?? string.Empty;
        }
    }

    public Task<bool> DeleteSingleReceiveHistoryAsync(int id) => _inner.DeleteSingleReceiveHistoryAsync(id);

    public Task<bool> ClearReceiveHistoryAsync() => _inner.ClearReceiveHistoryAsync();

    public Task<IEnumerable<ReceiveHistoryEntity>> GetAllReceiveHistoryAsync() =>
        _inner.GetAllReceiveHistoryAsync();

    public Task<IReadOnlyList<ReceiveHistoryEntity>> GetReceiveHistoryPageAsync(
        int pageSize, int? beforeId, TransferDirection? direction) =>
        _inner.GetReceiveHistoryPageAsync(pageSize, beforeId, direction);

    public Task<int> CountReceiveHistoryAsync(TransferDirection? direction) =>
        _inner.CountReceiveHistoryAsync(direction);

    private static bool ShouldPublish(ReceiveHistoryEntity entity) =>
        entity.Direction == TransferDirection.Receive
        && entity.Status == TransferStatus.Completed
        && string.IsNullOrEmpty(entity.Message)
        && !string.IsNullOrWhiteSpace(entity.FilePath)
        && !entity.FilePath.StartsWith("content://", StringComparison.OrdinalIgnoreCase)
        && File.Exists(entity.FilePath);

    private async Task PublishReceivedFileAsync(ReceiveHistoryEntity entity)
    {
        try
        {
            var relativeDirectory = AndroidMediaStorePublisher.ResolveRelativeDirectory(entity.SavePath, GetStagingRoots());
            var published = await AndroidMediaStorePublisher
                .PublishAsync(entity.FilePath!, relativeDirectory, entity.FileName)
                .ConfigureAwait(false);

            if (published is null)
            {
                _logger.LogWarning("接收文件发布到公共目录失败，保留暂存路径: {Path}", entity.FilePath);
                return;
            }

            entity.FilePath = published.FilePath;
            entity.SavePath = published.SavePath;
            entity.FileName = published.FileName;
            _logger.LogInformation("接收文件已发布到公共目录: {Path}", entity.FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _logger.LogWarning(ex, "接收文件发布到公共目录异常，保留暂存路径: {Path}", entity.FilePath);
        }
    }

    private IEnumerable<string> GetStagingRoots()
    {
        yield return _directoryService.GetPicturesDirectory();
        yield return _directoryService.GetVideosDirectory();
        yield return _directoryService.GetMusicDirectory();
        yield return _directoryService.GetDocumentsDirectory();
        yield return _directoryService.GetDownloadsDirectory();
    }
}
#endif