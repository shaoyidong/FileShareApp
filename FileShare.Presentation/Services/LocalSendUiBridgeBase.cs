using CommunityToolkit.Mvvm.Messaging;
using FileShare.Core.Models;
using FileShare.Core.Services;
using FileShare.LocalSend;
using Shyd.Prism.Localization;
using System;
using System.Threading.Tasks;
using FileShare.Presentation.Abstractions;
using FileShare.Presentation.Helpers;
using FileShare.Presentation.Models;

namespace FileShare.Presentation.Services;

/// <summary>
/// <see cref="IAppUiBridge"/> 的桌面端实现（MewUI 版）：把协议适配层 / 网页分享的通知、文案、
/// 接收确认与传输状态转给桌面 UI，弹窗由各端通过模板方法接入自己的对话框服务。
/// </summary>
public abstract class LocalSendUiBridgeBase : ILocalSendUiBridge
{
    private static readonly TimeSpan ConfirmTimeout = TimeSpan.FromSeconds(60);

    private readonly IToastService _toastService;
    private readonly IAppSettingsService _settingsService;
    private readonly IMessenger _messenger;
    private readonly IDesktopAppHost _appHost;
    private readonly UiThreadDispatcher _uiDispatcher;

    protected LocalSendUiBridgeBase(
        IToastService toastService,
        IAppSettingsService settingsService,
        IMessenger messenger,
        IDesktopAppHost appHost,
        UiThreadDispatcher uiDispatcher)
    {
        _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _messenger = messenger ?? throw new ArgumentNullException(nameof(messenger));
        _appHost = appHost ?? throw new ArgumentNullException(nameof(appHost));
        _uiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));
    }

    /// <inheritdoc />
    public void ShowToast(string title, string message, Action? onClick = null) =>
        _toastService.Show(title, message, onClick,
            Loc.Get(onClick is null ? "6 秒后自动关闭" : "点击查看（6 秒后自动关闭）"));

    /// <inheritdoc />
    public void ShowTextMessage(string senderName, string message)
    {
        _uiDispatcher.Run(() =>
        {
            if (!_appHost.HasMainWindow)
            {
                return;
            }

            // 托盘隐藏 → 窗口不可见，最小化 → WindowState.Minimized
            if (!_appHost.IsMainWindowBackground)
            {
                _appHost.ActivateMainWindow();
                ShowReceivedMessageCard(senderName, message);
                return;
            }

            // 托盘 / 后台：只弹通知；点击通知才显示主窗口并弹消息卡片（与文件接收确认同策略）
            _toastService.Show(
                Loc.Get("收到文本消息"),
                message.Length > 60 ? message[..60] + "…" : message,
                () => _uiDispatcher.Run(() =>
                {
                    _appHost.ActivateMainWindow();
                    ShowReceivedMessageCard(senderName, message);
                }),
                Loc.Get("点击查看（6 秒后自动关闭）"));
        });
    }

    /// <inheritdoc />
    public string GetText(string key) => Loc.Get(key);

    /// <inheritdoc />
    public void ReportTransfer(ExternalTransferUpdate update) =>
        _messenger.Send(update);

    /// <inheritdoc />
    public async Task<ExternalReceiveDecision> ConfirmReceiveAsync(ExternalReceiveRequest request)
    {
        var settings = _settingsService.Current;

        // 与 FileShare 自有协议一致：收藏设备 + 开启自动接收 → 免确认
        if (settings.AutoAcceptFromFavorites && settings.IsFavorite(request.SenderId))
        {
            return ExternalReceiveDecision.AcceptOnce;
        }

        var hasWindow = await InvokeOnUiAsync(() => _appHost.HasMainWindow).ConfigureAwait(false);
        if (!hasWindow)
        {
            // 没有主窗口（无界面场景）：保守拒绝，不静默接收
            return ExternalReceiveDecision.Declined;
        }

        var transfer = new FileTransferInfo
        {
            TransferId = Guid.NewGuid().ToString("N"),
            FileName = request.FileName,
            FileSize = request.FileSize,
            SenderId = request.SenderId,
            ReceiverId = "local-device",
            Direction = TransferDirection.Receive,
            Status = TransferStatus.Pending
        };

        var isBackground = await InvokeOnUiAsync(() => _appHost.IsMainWindowBackground).ConfigureAwait(false);
        if (!isBackground)
        {
            await InvokeOnUiAsync(() => { _appHost.ActivateMainWindow(); return true; }).ConfigureAwait(false);
            return await ShowConfirmDialogAsync(request, transfer).ConfigureAwait(false);
        }

        // 托盘 / 后台：只弹通知；点击通知才显示主窗口并弹确认窗（60 秒总超时保留）
        var decisionTcs = new TaskCompletionSource<ExternalReceiveDecision>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        _toastService.Show(
            Loc.Get("收到文件传输请求"),
            Loc.F("{0} 想发送：{1}", request.SenderName, request.FileName),
            () => _uiDispatcher.Run(async () =>
            {
                _appHost.ActivateMainWindow();
                var decision = await ShowConfirmDialogAsync(request, transfer).ConfigureAwait(true);
                decisionTcs.TrySetResult(decision);
            }),
            Loc.Get("点击查看（6 秒后自动关闭）"));

        var completed = await Task.WhenAny(decisionTcs.Task, Task.Delay(ConfirmTimeout)).ConfigureAwait(false);
        return completed == decisionTcs.Task
            ? await decisionTcs.Task.ConfigureAwait(false)
            : ExternalReceiveDecision.Declined;
    }

    /// <summary>弹接收确认窗，把用户选择映射为接收决策。</summary>
    private async Task<ExternalReceiveDecision> ShowConfirmDialogAsync(
        ExternalReceiveRequest request, FileTransferInfo transfer)
    {
        try
        {
            var choice = await ShowReceiveConfirmDialogAsync(request, transfer).ConfigureAwait(false);

            // 接受（Ok）/拒绝（No）都携带选择结果；X 关闭 / 结果缺失按拒绝处理（与自有协议路径一致）
            if (choice is not null)
            {
                if (choice.AlwaysAccept)
                {
                    _settingsService.Update(s =>
                    {
                        if (!s.IsFavorite(request.SenderId))
                        {
                            s.ToggleFavorite(request.SenderId);
                        }
                    });
                }

                return new ExternalReceiveDecision(choice.Accept, choice.AlwaysAccept);
            }

            return ExternalReceiveDecision.Declined;
        }
        catch (Exception)
        {
            return ExternalReceiveDecision.Declined;
        }
    }

    /// <summary>显示收到的文本消息卡片（非模态、不抢焦点）。</summary>
    protected abstract void ShowReceivedMessageCard(string senderName, string message);

    /// <summary>显示接收确认框并返回用户选择；直接关闭返回 null。</summary>
    protected abstract Task<ReceiveRequestResult?> ShowReceiveConfirmDialogAsync(
        ExternalReceiveRequest request,
        FileTransferInfo transfer);

    /// <summary>把返回值/异常的读取投递到 UI 线程；已在该上下文时直接执行。</summary>
    private Task<T> InvokeOnUiAsync<T>(Func<T> func) => _uiDispatcher.InvokeAsync(func);
}
