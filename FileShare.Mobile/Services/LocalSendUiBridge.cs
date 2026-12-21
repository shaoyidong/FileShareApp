using CommunityToolkit.Mvvm.Messaging;
using FileShare.Core.Services;
using FileShare.LocalSend;
using FileShare.Mobile.Localization;
using FileShare.Mobile.Messages;
using Microsoft.Extensions.Logging;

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

    public LocalSendUiBridge(
        IAlertService alertService,
        IAppSettingsService settingsService,
        ILoggerFactory loggerFactory)
    {
        _alertService = alertService;
        _settingsService = settingsService;
        _logger = loggerFactory.CreateLogger<LocalSendUiBridge>();
    }

    public void ShowToast(string title, string message, Action? onClick = null)
    {
        MainThread.BeginInvokeOnMainThread(() => _ = _alertService.DisplayToastAsync(
            string.IsNullOrEmpty(title) ? message : $"{title}: {message}"));
    }

    public void ShowTextMessage(string senderName, string message)
    {
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            try
            {
                var copy = await _alertService.DisplayAlertAsync(
                    L.Get("收到文本消息"),
                    string.IsNullOrWhiteSpace(senderName)
                        ? message
                        : L.F("来自 {0}\n\n{1}", senderName, message),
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

        MainThread.BeginInvokeOnMainThread(async () =>
        {
            try
            {
                var saveHint = string.IsNullOrWhiteSpace(request.SaveDirectory)
                    ? L.Get("将按文件类型自动归类保存")
                    : L.F("将保存到：{0}", request.SaveDirectory);
                var accept = await _alertService.DisplayAlertAsync(
                    L.Get("接收文件"),
                    L.F("来自 {0} 的文件\n\n{1}\n{2}\n{3}",
                        request.SenderName, request.FileName, FormatSize(request.FileSize), saveHint),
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

        var completed = await Task.WhenAny(tcs.Task, Task.Delay(ConfirmTimeout)).ConfigureAwait(false);
        return completed == tcs.Task
            ? await tcs.Task.ConfigureAwait(false)
            : ExternalReceiveDecision.Declined;
    }

    public void CancelReceiveRequest(string requestId)
    {
        // 原生 DisplayAlert 弹出后无法由代码改写内容或关闭；
        // 发送方取消的终态由传输列表上报（Cancelled + 发送方已取消）并在列表/toast 中提示，
        // 协议层也已拒绝该会话，用户之后即使点「接收」也不会生效。
    }

    public void ReportTransfer(ExternalTransferUpdate update)
    {
        WeakReferenceMessenger.Default.Send(new LocalSendTransferMessage(update));
    }

    private static string FormatSize(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = bytes;
        var index = 0;
        while (value >= 1024 && index < units.Length - 1)
        {
            value /= 1024;
            index++;
        }

        return $"{value:0.#} {units[index]}";
    }
}
