using FileShare.Presentation.Services;
using CommunityToolkit.Mvvm.Messaging;
using FileShare.Core.Services;
using FileShare.LocalSend;
using FileShare.Mobile.Localization;
using FileShare.Mobile.Messages;
using FileShare.Presentation.Helpers;
using Microsoft.Extensions.Logging;
using System.Threading;

namespace FileShare.Mobile.Services;

/// <summary>
/// <see cref="IAppUiBridge"/> 的移动端实现：LocalSend 互通层的通知、接收确认与传输状态
/// 全部投递到 MAUI 主线程处理。
/// </summary>
public sealed class LocalSendUiBridge : ILocalSendUiBridge
{
    private static readonly TimeSpan ConfirmTimeout = TimeSpan.FromSeconds(60);

    private readonly IAlertService _alertService;
    private readonly IAppSettingsService _settingsService;
    private readonly ILogger<LocalSendUiBridge> _logger;
    private readonly UiThreadDispatcher _uiDispatcher;

    public LocalSendUiBridge(
        IAlertService alertService,
        IAppSettingsService settingsService,
        ILoggerFactory loggerFactory,
        UiThreadDispatcher uiDispatcher)
    {
        _alertService = alertService;
        _settingsService = settingsService;
        _logger = loggerFactory.CreateLogger<LocalSendUiBridge>();
        _uiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));
    }

    public void ShowToast(string title, string message, Action? onClick = null)
    {
        _uiDispatcher.Run(() => _ = _alertService.DisplayToastAsync(
            string.IsNullOrEmpty(title) ? message : $"{title}: {message}"));
    }

    public void ShowTextMessage(string senderName, string message)
    {
        _uiDispatcher.Run(async () =>
        {
            try
            {
                var copy = await _alertService.ShowConfirmationAsync(
                    L.Get("收到文本消息"),
                    string.IsNullOrWhiteSpace(senderName)
                        ? message
                        : L.F("来自 {0}\n\n{1}", senderName, message),
                    MessageBoxIcon.Information,
                    L.Get("复制"),
                    L.Get("关闭"));

                if (copy && !string.IsNullOrEmpty(message))
                {
                    await Clipboard.Default.SetTextAsync(message);
                    await _alertService.DisplayToastAsync(L.Get("已复制文本消息"));
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "显示 LocalSend 文本消息失败");
            }
        });
    }

    public string GetText(string key) => L.Get(key);

    public async Task<ExternalReceiveDecision> ConfirmReceiveAsync(ExternalReceiveRequest request)
    {
        var settings = _settingsService.Current;

        // 与自有协议一致：收藏设备 + 允许自动接收 → 免确认
        if (settings.AutoAcceptFromFavorites && settings.IsFavorite(request.SenderId))
        {
            return ExternalReceiveDecision.AcceptOnce;
        }

        var tcs = new TaskCompletionSource<ExternalReceiveDecision>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        _uiDispatcher.Run(async () =>
        {
            try
            {
                var saveHint = string.IsNullOrWhiteSpace(request.SaveDirectory)
                    ? L.Get("将按文件类型自动归类保存")
                    : L.F("将保存到：{0}", request.SaveDirectory);
                var accept = await _alertService.ShowConfirmationAsync(
                    L.Get("接收文件"),
                    L.F("来自 {0} 的文件\n\n{1}\n{2}\n{3}",
                        request.SenderName, request.FileName, FileSizeFormatter.Format(request.FileSize, spaceBeforeUnit: true), saveHint),
                    MessageBoxIcon.Question,
                    L.Get("接收"),
                    L.Get("拒绝"));

                tcs.TrySetResult(accept ? ExternalReceiveDecision.AcceptOnce : ExternalReceiveDecision.Declined);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "LocalSend 接收确认失败");
                tcs.TrySetResult(ExternalReceiveDecision.Declined);
            }
        });

        using var timeoutCts = new CancellationTokenSource();
        var timeoutTask = Task.Delay(ConfirmTimeout, timeoutCts.Token);
        var completed = await Task.WhenAny(tcs.Task, timeoutTask).ConfigureAwait(false);
        if (completed == tcs.Task)
        {
            timeoutCts.Cancel();
            return await tcs.Task.ConfigureAwait(false);
        }

        return ExternalReceiveDecision.Declined;
    }

    public void ReportTransfer(ExternalTransferUpdate update)
    {
        WeakReferenceMessenger.Default.Send(new LocalSendTransferMessage(update));
    }
}
