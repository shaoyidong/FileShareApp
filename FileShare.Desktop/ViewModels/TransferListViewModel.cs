using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Controls.ApplicationLifetimes;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using FileShare.Core.Models;
using FileShare.Core.Services;
using FileShare.Desktop.Services;
using FileShare.LocalSend;
using FileShare.Presentation;
using Microsoft.Extensions.Logging;
using Shyd.Prism.Dialogs;
using Shyd.Prism.Localization;
using Shyd.Prism.Notifications;

namespace FileShare.Desktop.ViewModels;

/// <summary>
/// 传输列表子视图模型：接受/拒绝/重试/移除、外部协议（LocalSend / 网页分享）同步。
/// 集合维护、进度/完成状态更新与事件订阅由 <see cref="TransferListViewModelBase"/> 统一处理。
/// </summary>
public sealed partial class TransferListViewModel : TransferListViewModelBase
{
    private readonly IPlatformDialogService _dialogService;
    private readonly IDialogService _dialogs;
    private readonly IClipboardService _clipboardService;
    private readonly IAppSettingsService _settingsService;
    private readonly IToastService? _toastService;
    private readonly IClassicDesktopStyleApplicationLifetime? _appLifetime;
    private readonly ILocalSendInteropHost? _localSendHost;
    private readonly DeviceListViewModel _deviceList;
    private readonly IMessenger _messenger;
    private readonly IShellContext _desktopShell;

    public bool HasTransferTasks => TransferTasks.Count > 0;

    public ICommand AcceptTransferCommand { get; }
    public ICommand RejectTransferCommand { get; }
    public ICommand RemoveTransferCommand { get; }
    public ICommand RetryTransferCommand { get; }
    public ICommand CopyMessageCommand { get; }

    public TransferListViewModel(
        IFileShareServiceManager serviceManager,
        IPlatformDialogService dialogService,
        IDialogService dialogs,
        IClipboardService clipboardService,
        IAppSettingsService settingsService,
        IToastService? toastService,
        IClassicDesktopStyleApplicationLifetime? appLifetime,
        ILocalSendInteropHost? localSendHost,
        DeviceListViewModel deviceList,
        IShellContext shell,
        IMessenger messenger,
        string localDeviceId,
        ILogger<TransferListViewModel> logger)
        : base(serviceManager, shell, localDeviceId, logger)
    {
        _dialogService = dialogService;
        _dialogs = dialogs;
        _clipboardService = clipboardService;
        _settingsService = settingsService;
        _toastService = toastService;
        _appLifetime = appLifetime;
        _localSendHost = localSendHost;
        _deviceList = deviceList;
        _messenger = messenger;
        _desktopShell = shell;

        // 外部协议（LocalSend / 网页分享）的传输更新经 WeakReferenceMessenger 进入传输列表。
        // 用 static 处理器 + this 作为 recipient：消息总线只弱引用 ViewModel，
        // 处理器不捕获 this，即便忘记退订也不会把 ViewModel 钉在内存里（Dispose 仍显式退订）。
        _messenger.Register<ExternalTransferUpdate>(
            this,
            static (recipient, update) => ((TransferListViewModel)recipient).ReportExternalTransfer(update));

        AcceptTransferCommand = new AsyncRelayCommand<FileTransferViewModel>(AcceptTransfer);
        RejectTransferCommand = new RelayCommand<FileTransferViewModel>(RejectTransfer);
        RemoveTransferCommand = new AsyncRelayCommand<FileTransferViewModel>(RemoveTransfer);
        RetryTransferCommand = new AsyncRelayCommand<FileTransferViewModel>(RetryTransfer);
        CopyMessageCommand = new AsyncRelayCommand<FileTransferViewModel>(async item => await CopyMessageAsync(item));
    }

    protected override void OnTransferListChanged() => OnPropertyChanged(nameof(HasTransferTasks));

    private async Task AcceptTransfer(FileTransferViewModel? viewModel)
    {
        if (viewModel?.TransferId is null)
        {
            return;
        }

        // 设置了固定保存目录时不再每次询问
        var fixedDirectory = _settingsService.Current.SaveDirectory;
        if (!string.IsNullOrEmpty(fixedDirectory))
        {
            ServiceManager.HandleTransferRequest(viewModel.TransferId, true, fixedDirectory);
            Shell.StatusMessage = Loc.F("开始接收文件: {0} (保存到: {1})", viewModel.FileName, fixedDirectory);
            return;
        }

        var folder = await _dialogService.OpenFolderPickerAsync(new Avalonia.Platform.Storage.FolderPickerOpenOptions
        {
            Title = Loc.Get("选择文件保存位置"),
            AllowMultiple = false
        });

        if (folder.Count == 0)
        {
            return;
        }

        var savePath = GetSafePath(folder[0].Path);
        ServiceManager.HandleTransferRequest(viewModel.TransferId, true, savePath);
        Shell.StatusMessage = Loc.F("开始接收文件: {0} (保存到: {1})", viewModel.FileName, savePath);
        Logger.LogInformation("开始接收文件: {File} (保存到: {Path})", viewModel.FileName, savePath);
    }

    private static string GetSafePath(Uri uri)
    {
        string savePath;
        if (uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeFile)
        {
            savePath = uri.LocalPath; // 只有 file:// 协议才安全
        }
        else
        {
            // 普通本地路径或相对 URI，直接取原始字符串
            savePath = uri.OriginalString;
        }

        // 补全末尾分隔符
        if (!string.IsNullOrEmpty(savePath) && !savePath.EndsWith(Path.DirectorySeparatorChar.ToString()))
        {
            savePath += Path.DirectorySeparatorChar;
        }

        return savePath;
    }

    private void RejectTransfer(FileTransferViewModel? viewModel)
    {
        if (viewModel?.TransferId == null)
        {
            return;
        }

        ServiceManager.HandleTransferRequest(viewModel.TransferId, false);
        Shell.StatusMessage = Loc.F("已拒绝文件: {0}", viewModel.FileName);
        Logger.LogInformation("已拒绝文件: {File}", viewModel.FileName);
    }

    /// <summary>
    /// 重试一次失败的发送。直接移除旧失败项，发送服务会照常新建一条传输行，
    /// 因此不需要在 UI 层把新旧 TransferId 做映射。接收端保留 .part，可自动续传。
    /// </summary>
    private async Task RetryTransfer(FileTransferViewModel? model)
    {
        if (model?.SourcePath is null || model.TargetDeviceId is null)
        {
            return;
        }

        if (!File.Exists(model.SourcePath))
        {
            Shell.StatusMessage = Loc.Get("找不到该文件（可能已被移动或删除）。");
            return;
        }

        if (_deviceList.TryGetLocalSendPeer(model.TargetDeviceId, out var localSendPeer) && _localSendHost is not null)
        {
            // 真正发起发送时才移除旧行：紧接着上报的 Transferring 会生成新的传输行
            RemoveTransferFromLists(model);
            Shell.StatusMessage = Loc.F("准备发送文件: {0}", model.FileName);
            try
            {
                var localResult = await _localSendHost.SendFileAsync(localSendPeer, model.SourcePath, null, null);
                if (!localResult.Success)
                {
                    Shell.StatusMessage = Loc.F("发送失败: {0}", localResult.Error ?? string.Empty);
                }
            }
            catch (Exception ex)
            {
                Shell.StatusMessage = Loc.F("发送文件失败: {0}", ex.Message);
                Logger.LogError(ex, "重试发送（LocalSend）失败: {Path}", model.SourcePath);
            }

            return;
        }

        var target = _deviceList.FindDevice(model.TargetDeviceId);
        target ??= ServiceManager.GetLocalDeviceInfo() is { } local && local.DeviceId == model.TargetDeviceId
            ? local
            : null;

        if (target is null)
        {
            Shell.StatusMessage = Loc.Get("设备已离线: {0}").Replace("{0}", model.TargetDeviceId);
            return;
        }

        RemoveTransferFromLists(model);
        Shell.StatusMessage = Loc.F("准备发送文件: {0}", model.FileName);
        try
        {
            var success = await ServiceManager.SendSingleAsync(model.SourcePath, target, null, null);
            if (!success)
            {
                Shell.StatusMessage = Loc.Get("文件发送失败");
            }
        }
        catch (Exception ex)
        {
            Shell.StatusMessage = Loc.F("发送文件失败: {0}", ex.Message);
            Logger.LogError(ex, "重试发送失败: {Path}", model.SourcePath);
        }
    }

    private Task RemoveTransfer(FileTransferViewModel? model) =>
        RemoveTransferAsync(model, () => _dialogService.ShowConfirmationDialogAsync(
            Loc.Get("移除确认"), Loc.Get("正在传输中，确定要移除吗？")));

    /// <summary>
    /// 把 LocalSend / 网页分享等外部协议的传输同步到主界面传输列表（新建或更新）。
    /// 由 <see cref="FileShare.LocalSend.IAppUiBridge.ReportTransfer"/> 调用，可能来自后台线程。
    /// </summary>
    internal void ReportExternalTransfer(ExternalTransferUpdate update)
    {
        Shell.RunOnUiThread(() =>
        {
            var vm = FindTransfer(update.TransferId);
            if (vm is null)
            {
                vm = new FileTransferViewModel
                {
                    TransferId = update.TransferId,
                    FileName = update.FileName,
                    FileSize = update.FileSize,
                    TransferredSize = update.TransferredSize,
                    Direction = update.Direction,
                    Status = update.Status,
                    SenderId = update.SenderId,
                    SavePath = update.SavePath,
                    IsMessage = update.IsMessage,
                    MessageText = update.MessageText
                };

                TransferTasks.Insert(0, vm);
                if (update.Direction == TransferDirection.Send)
                {
                    SentTransferTasks.Insert(0, vm);
                }
                else
                {
                    ReceivedTransferTasks.Insert(0, vm);
                }
            }
            else
            {
                if (update.FileSize > 0)
                {
                    vm.FileSize = update.FileSize;
                }
                vm.TransferredSize = update.TransferredSize;
                vm.Status = update.Status;
                if (update.SavePath is not null)
                {
                    vm.SavePath = update.SavePath;
                }
                if (update.IsMessage)
                {
                    vm.IsMessage = true;
                    vm.MessageText = update.MessageText;
                }
            }

            // 方向列表同样只保留一份
            var directionTasks = update.Direction == TransferDirection.Send
                ? SentTransferTasks
                : ReceivedTransferTasks;
            if (!directionTasks.Contains(vm))
            {
                directionTasks.Insert(0, vm);
            }

            if (vm.FileSize > 0)
            {
                vm.ProgressPercentage = Math.Min(100d, (double)vm.TransferredSize / vm.FileSize * 100d);
            }
        });
    }

    /// <summary>把消息全文复制到系统剪贴板。</summary>
    private async Task CopyMessageAsync(FileTransferViewModel? item)
    {
        if (item is null || string.IsNullOrEmpty(item.MessageText))
        {
            return;
        }

        try
        {
            if (!await _clipboardService.SetTextAsync(item.MessageText).ConfigureAwait(true))
            {
                Shell.StatusMessage = Loc.Get("剪贴板不可用");
                return;
            }

            Shell.StatusMessage = Loc.Get("已复制文本消息");
        }
        catch (Exception ex)
        {
            Shell.StatusMessage = Loc.F("复制失败: {0}", ex.Message);
        }
    }

    /// <summary>处理一条来自自有协议传输服务的请求（含自动接收、接收确认窗与文本消息弹窗）。</summary>
    protected override Task OnTransferRequestedAsync(FileTransferInfo info)
    {
        Shell.RunOnUiThread(() =>
        {
            AddTransfer(info);

            if (info.SenderId == LocalDeviceId)
            {
                Shell.StatusMessage = Loc.F("准备发送文件: {0}", info.FileName);
                Logger.LogInformation("准备发送文件: {File} ({Id})", info.FileName, info.TransferId);
            }
            else
            {
                Shell.StatusMessage = Loc.F("收到文件传输请求: {0}", info.FileName);
                Logger.LogInformation("收到文件传输请求: {File} ({Id})", info.FileName, info.TransferId);
            }
        });

        // 文本消息在协议层已免确认直接完成：显示气泡 + 接收时弹窗，不弹确认窗、不走 Quick Save
        if (info.IsMessage)
        {
            Shell.RunOnUiThread(() =>
            {
                Shell.StatusMessage = info.Direction == TransferDirection.Send
                    ? Loc.Get("正在发送文本消息...")
                    : Loc.Get("收到文本消息");

                if (info.Direction == TransferDirection.Receive &&
                    !string.IsNullOrEmpty(info.MessageText))
                {
                    ShowReceivedMessageWindow(info.SenderId, info.MessageText!);
                }
            });
            return Task.CompletedTask;
        }

        // Quick Save：收藏设备发来的文件自动接收
        if (info.Direction == TransferDirection.Receive &&
            info.SenderId != LocalDeviceId &&
            _settingsService.Current.AutoAcceptFromFavorites &&
            _settingsService.Current.IsFavorite(info.SenderId))
        {
            ServiceManager.HandleTransferRequest(info.TransferId, true, _settingsService.Current.SaveDirectory);
            Shell.RunOnUiThread(() => Shell.StatusMessage = Loc.F("已自动接收收藏设备的文件: {0}", info.FileName));
            Logger.LogInformation("自动接收收藏设备文件: {File} ({Id})", info.FileName, info.TransferId);
            return Task.CompletedTask;
        }

        // 接收请求用模态窗口确认（P0）：任务列表里的内联按钮保留，但 60 秒窗口很容易被错过
        if (info.Direction == TransferDirection.Receive && info.SenderId != LocalDeviceId)
        {
            Shell.RunOnUiThread(() => _ = ShowReceiveRequestDialogAsync(info));
        }

        return Task.CompletedTask;
    }

    /// <summary>完成态收尾：桌面端在窗口非激活时补一条完成通知（文本消息除外）。</summary>
    protected override void OnBeforeCancelTransfer(string transferId) => _localSendHost?.CancelTransfer(transferId);

    protected override void OnCompleted(FileTransferInfo info, string? errorMessage)
    {
        if (info.Status != TransferStatus.Completed)
        {
            return;
        }

        // 文本消息已有自己的「收到文本消息」通知（托盘时点击它才会弹消息卡片）。
        // 这里再弹一条「传输完成」会覆盖单例 toast，导致点击后只有主窗口、没有消息弹窗。
        if (MainViewModel.ShouldShowCompletionToast(info.IsMessage,
                _appLifetime?.MainWindow is { IsActive: false }))
        {
            _toastService?.Show(Loc.Get("传输完成"), info.FileName, _desktopShell.ActivateMainWindow,
                Loc.Get("点击查看（6 秒后自动关闭）"));
        }
    }

    /// <summary>
    /// 收到原生文本消息时展示消息卡片（全文 + 复制全文），不阻塞。
    /// 与 LocalSend 路径保持一致：主窗口可见时（包括被其他窗口挡住）只弹卡片；
    /// 只有主窗口隐藏到托盘或最小化时才弹通知，点击通知才激活主窗口并弹卡片。
    /// </summary>
    private void ShowReceivedMessageWindow(string senderId, string message)
    {
        var senderName = _deviceList.GetDeviceName(senderId);
        var owner = _appLifetime?.MainWindow;

        void ShowMessageCard()
        {
            _dialogs.Show<MessageReceivedViewModel>(new DialogParameters
            {
                [MessageReceivedViewModel.DialogKeys.SenderName] = senderName,
                [MessageReceivedViewModel.DialogKeys.Message] = message
            });
        }

        // 无主窗口（测试 / 无界面场景）：直接弹卡片，不发通知
        if (owner is null)
        {
            ShowMessageCard();
            return;
        }

        // IsActive 在主窗口被其他窗口遮挡时也是 false，不能用来判断是否退到后台。
        // 托盘隐藏后 IsVisible=false（WindowState 可能仍是 Normal），最小化则为 Minimized。
        var isBackground = MainViewModel.IsBackgroundWindow(owner.IsVisible, owner.WindowState);
        if (!isBackground)
        {
            _desktopShell.ActivateMainWindow();
            ShowMessageCard();
            return;
        }

        _toastService?.Show(
            Loc.Get("收到文本消息"),
            message.Length > 60 ? message[..60] + "…" : message,
            () => Shell.RunOnUiThread(() =>
            {
                _desktopShell.ActivateMainWindow();
                ShowMessageCard();
            }),
            Loc.Get("点击查看（6 秒后自动关闭）"));
    }

    /// <summary>
    /// 显示接收确认窗口，并在用户选择后把结果回传给传输服务。
    /// </summary>
    private Task ShowReceiveRequestDialogAsync(FileTransferInfo info)
    {
        var owner = _appLifetime?.MainWindow;
        if (owner is null)
        {
            // 没有主窗口（单元测试/无界面场景）：保持内联按钮的默认行为
            return Task.CompletedTask;
        }

        // 和文本消息弹窗保持同一套判定：IsActive 在主窗口被别的窗口遮挡时也是 false，
        // 用它判断会把「只是被遮住」误当成「已退到后台」，于是一个确认窗都不弹、只发 toast。
        // 只有真正不可见（托盘隐藏）或最小化才算后台。
        var isBackground = MainViewModel.IsBackgroundWindow(owner.IsVisible, owner.WindowState);
        if (isBackground)
        {
            // 托盘 / 后台：只弹通知，不自动激活主窗口；点击通知才显示主窗口 + 弹确认窗
            var name = _deviceList.GetDeviceName(info.SenderId);
            _toastService?.Show(
                Loc.Get("收到文件传输请求"),
                Loc.F("{0} 想发送：{1}", name, info.FileName),
                () =>
                {
                    _desktopShell.ActivateMainWindow();
                    _ = ShowReceiveRequestDialogCoreAsync(owner, info);
                },
                Loc.Get("点击查看（6 秒后自动关闭）"));
            return Task.CompletedTask;
        }

        // 窗口可见（哪怕被其它程序遮挡）：激活主窗口后直接弹确认窗
        _desktopShell.ActivateMainWindow();
        return ShowReceiveRequestDialogCoreAsync(owner, info);
    }

    private async Task ShowReceiveRequestDialogCoreAsync(Avalonia.Controls.Window owner, FileTransferInfo info)
    {
        try
        {
            var senderName = _deviceList.GetDeviceName(info.SenderId);

            var result = await _dialogs.ShowDialogAsync<ReceiveRequestViewModel>(new DialogParameters
            {
                [ReceiveRequestViewModel.DialogKeys.Transfer] = info,
                [ReceiveRequestViewModel.DialogKeys.SaveDirectory] = _settingsService.Current.SaveDirectory,
                [ReceiveRequestViewModel.DialogKeys.SenderName] = senderName
            }, new DialogOptions { Owner = owner });

            // 接受（Ok）与拒绝（No）都会携带选择结果，二者都要回传给传输服务；
            // 之前只认 Ok，点「拒绝」走到早退分支，HandleTransferRequest 不会被调用，
            // 发送端只能干等 REQUEST_TIMEOUT_MS（60 秒）后被动失败，表现为「拒绝没成功」。
            if (result.Parameters.TryGetValue<ReceiveRequestResult?>(
                    ReceiveRequestViewModel.DialogKeys.Result, out var choice) &&
                choice is not null)
            {
                if (choice.AlwaysAccept)
                {
                    // Update 会触发 Changed，由 OnSettingsChanged 统一刷新星标与排序
                    _settingsService.Update(settings => settings.ToggleFavorite(info.SenderId));
                }

                var savePath = _settingsService.Current.SaveDirectory;
                ServiceManager.HandleTransferRequest(info.TransferId, choice.Accept, savePath);

                Shell.StatusMessage = choice.Accept
                    ? Loc.F("已接受文件: {0}", info.FileName)
                    : Loc.F("已拒绝文件: {0}", info.FileName);
                return;
            }

            // X 关闭 / 结果缺失：立即按拒绝回传，不等传输服务超时
            ServiceManager.HandleTransferRequest(info.TransferId, false);
            Shell.StatusMessage = Loc.F("已拒绝文件: {0}", info.FileName);
            Logger.LogInformation("确认窗未给出选择，按拒绝处理: {Id}", info.TransferId);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "显示接收确认窗口失败，回退为内联确认");
        }
    }

    internal void RefreshLocalization()
    {
        foreach (var task in TransferTasks)
        {
            task.RefreshLocalization();
        }
    }

    protected override void Dispose(bool disposing)
    {
        // 显式退订（弱引用之外的双保险：让处理器立即停止、也可被 GC 回收）
        _messenger.Unregister<ExternalTransferUpdate>(this);
    }
}
