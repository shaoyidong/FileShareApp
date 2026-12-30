using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Aprillz.MewUI.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using FileShare.Core.Common;
using FileShare.Core.Models;
using FileShare.Core.Services;
using FileShare.Desktop.MewUI.Helpers;
using FileShare.Desktop.MewUI.Services;
using FileShare.LocalSend;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Shyd.Prism.Localization;
using Shyd.Prism.Mvvm;
using FileShare.Presentation.Abstractions;
using FileShare.Presentation.Services;
using FileShare.Presentation.Helpers;

namespace FileShare.Desktop.MewUI.ViewModels;

/// <summary>
/// 主界面视图模型（外壳/协调者）：负责导航、状态栏、本机信息与服务生命周期；
/// 设备发现、发送入口与传输列表分别委托给
/// <see cref="DeviceListViewModel"/>、<see cref="SendViewModel"/>、<see cref="TransferListViewModel"/>。
/// </summary>
public partial class MainViewModel : ViewModelBase, IShellContext, INavigationService
{
    private readonly IFileShareServiceManager _serviceManager;
    private readonly IMessageBoxService _messageBoxService;
    private readonly IAppSettingsService _settingsService;
    private readonly IToastService? _toastService;
    private readonly ITrayService? _trayService;
    private readonly IAppHost _appHost;
    private readonly UiThreadDispatcher _uiDispatcher;
    private readonly ILogger<MainViewModel> _logger;

    [ObservableProperty]
    public partial string StatusMessage { get; set; } = Loc.Get("准备就绪");

    [ObservableProperty]
    public partial string LocalDeviceSummary { get; set; } = string.Empty;

    /// <summary>当前激活的页面（<see cref="NavigationPages"/> 常量）。</summary>
    [ObservableProperty]
    public partial string CurrentPage { get; set; } = NavigationPages.Main;

    /// <summary>历史页的视图模型（进入历史页时创建，每次进入重新加载）。</summary>
    [ObservableProperty]
    public partial HistoryViewModel? History { get; set; }

    /// <summary>设置页的视图模型（进入设置页时创建，每次进入重新读取设置）。</summary>
    [ObservableProperty]
    public partial SettingsViewModel? Settings { get; set; }

    /// <summary>本机设备信息。</summary>
    public DeviceInfo? LocalDevice { get; }

    /// <summary>文件传输服务是否已成功启动。</summary>
    public bool IsServiceRunning { get; private set; }

    /// <summary>设备列表（设备发现 / 手动直连 / 网段扫描 / 收藏）。</summary>
    public DeviceListViewModel DeviceList { get; }

    /// <summary>发送入口（文件 / 文件夹 / 文本 / 剪贴板）。</summary>
    public SendViewModel Sender { get; }

    /// <summary>传输列表（接收 / 重试 / 移除 / 外部协议同步）。</summary>
    public TransferListViewModel TransferList { get; }

    /// <summary>窗口标题。</summary>
    public string WindowTitle => LocalDevice is null
        ? Loc.Get("FileShare 局域网传输")
        : Loc.F("FileShare 局域网传输 - {0} ({1})", LocalDevice.DeviceName, LocalDevice.IpAddress);

    public ICommand ShowHistoryCommand { get; }
    public ICommand ShowSettingsCommand { get; }

    /// <summary>语言切换等场景请求视图重建（由 MainWindow 订阅）。</summary>
    public event Action? ViewsRefreshRequested;

    public MainViewModel(
        IFileShareServiceManager serviceManager,
        IPickerService pickerService,
        IMessageBoxService messageBoxService,
        IAppDialogService dialogs,
        IMessenger messenger,
        IAppHost appHost,
        IUiPreferencesService uiPreferences,
        IWebShareHost webShareHost,
        IClipboardService clipboardService,
        ILocalSendInteropHost localSendHost,
        UiThreadDispatcher uiDispatcher,
        ILoggerFactory? loggerFactory = null,
        IAppSettingsService? settingsService = null,
        IToastService? toastService = null,
        ITrayService? trayService = null)
    {
        _serviceManager = serviceManager ?? throw new ArgumentNullException(nameof(serviceManager));
        _messageBoxService = messageBoxService ?? throw new ArgumentNullException(nameof(messageBoxService));
        var appDialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _appHost = appHost ?? throw new ArgumentNullException(nameof(appHost));
        _logger = loggerFactory?.CreateLogger<MainViewModel>() ?? NullLogger<MainViewModel>.Instance;
        _uiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));

        var subLoggerFactory = loggerFactory ?? NullLoggerFactory.Instance;

        _settingsService = settingsService ?? new InMemoryAppSettingsService();
        _toastService = toastService;
        _trayService = trayService;

        LocalDevice = _serviceManager.GetLocalDeviceInfo();
        var localDeviceId = LocalDevice?.DeviceId ?? string.Empty;
        if (LocalDevice is not null)
        {
            LocalDeviceSummary = Loc.F("本机：{0} · {1}:{2}", LocalDevice.DeviceName, LocalDevice.IpAddress, LocalDevice.Port);
        }

        DeviceList = new DeviceListViewModel(
            _serviceManager,
            _settingsService,
            localSendHost,
            this,
            _uiDispatcher,
            localDeviceId,
            subLoggerFactory.CreateLogger<DeviceListViewModel>());
        Sender = new SendViewModel(
            _serviceManager, pickerService, appDialogs, clipboardService, appHost, localSendHost, DeviceList, this,
            _uiDispatcher, _settingsService, subLoggerFactory.CreateLogger<SendViewModel>());
        TransferList = new TransferListViewModel(
            _serviceManager, pickerService, messageBoxService, appDialogs, clipboardService, _settingsService, toastService,
            appHost, localSendHost, DeviceList, this, _uiDispatcher, messenger, localDeviceId,
            subLoggerFactory.CreateLogger<TransferListViewModel>());

        // 设置页 / 历史页的依赖：按需创建
        _settingsFactory = () => new SettingsViewModel(
            _settingsService, pickerService, messageBoxService, appDialogs, this, _serviceManager, localSendHost, uiPreferences,
            webShareHost, trayService ?? new NullTrayService(), new DesktopShellService());
        _historyFactory = () => new HistoryViewModel(
            _serviceManager, messageBoxService, this, clipboardService, new DesktopShellService());

        _settingsService.Changed += OnSettingsChanged;
        Loc.LanguageChanged += OnLanguageChanged;
        _serviceManager.OnFirstUseTrusted += OnFirstUseTrusted;
        _serviceManager.OnFingerprintMismatch += OnFingerprintMismatch;

        ShowHistoryCommand = new RelayCommand(ShowHistory);
        ShowSettingsCommand = new RelayCommand(ShowSettings);

        _ = InitializeAsync();
    }

    private readonly Func<SettingsViewModel> _settingsFactory;
    private readonly Func<HistoryViewModel> _historyFactory;

    private async Task InitializeAsync()
    {
        try
        {
            await _serviceManager.StartServicesAsync();
            IsServiceRunning = true;
            // 启动期间设备发现可能已经把状态栏更新为「发现设备: xxx」，这里不能无条件覆盖回「准备就绪」。
            if (string.IsNullOrWhiteSpace(StatusMessage)
                || string.Equals(StatusMessage, Loc.Get("准备就绪"), StringComparison.Ordinal))
            {
                StatusMessage = Loc.Get("准备就绪");
            }

            _logger.LogInformation("服务启动成功");
        }
        catch (Exception ex)
        {
            IsServiceRunning = false;
            if (ex is System.Net.Sockets.SocketException socketEx)
            {
                StatusMessage = socketEx.SocketErrorCode == System.Net.Sockets.SocketError.AccessDenied
                    ? Loc.F("启动服务失败：端口 {0} 被系统保留（常见于 WSL/Docker/Hyper-V），请在设置里换一个端口（例如 5330）后重启。", _settingsService.Current.TransferPort)
                    : Loc.F("启动服务失败：端口被占用（{0}）。请关闭另一个实例，或在设置里换一个端口。", _settingsService.Current.TransferPort);
            }
            else
            {
                StatusMessage = Loc.F("启动服务失败: {0}", ex.Message);
            }

            _logger.LogError(ex, "启动服务失败");
        }
    }

    /// <summary>处理拖拽进来的文件/文件夹（由 MainView 的 Drop 事件调用）。</summary>
    public Task HandleDroppedPathsAsync(IReadOnlyList<string> paths) => Sender.HandleDroppedPathsAsync(paths);

    private void RefreshLocalDeviceSummary()
    {
        if (LocalDevice is not null)
        {
            LocalDeviceSummary = Loc.F("本机：{0} · {1}:{2}", LocalDevice.DeviceName, LocalDevice.IpAddress, LocalDevice.Port);
        }
    }

    // ---------------- INavigationService ----------------

    public bool IsSettingsActive => CurrentPage == NavigationPages.Settings;

    public void ShowMain() => CurrentPage = NavigationPages.Main;

    public void ShowHistory()
    {
        History = _historyFactory();
        CurrentPage = NavigationPages.History;
    }

    public void ShowSettings()
    {
        Settings = _settingsFactory();
        CurrentPage = NavigationPages.Settings;
    }

    public void RefreshViews() => ViewsRefreshRequested?.Invoke();

    /// <summary>
    /// 语言切换后立即生效：重算依赖 Loc 的属性，并重建当前视图。
    /// </summary>
    private void OnLanguageChanged()
    {
        _uiDispatcher.Run(() =>
        {
            DeviceList.RefreshLocalization();
            TransferList.RefreshLocalization();

            OnPropertyChanged(nameof(WindowTitle));

            if (LocalDevice is not null)
            {
                LocalDeviceSummary = Loc.F("本机：{0} · {1}:{2}", LocalDevice.DeviceName, LocalDevice.IpAddress, LocalDevice.Port);
            }

            // 设置页保留原有行为：切语言后回主界面并重建视图
            if (IsSettingsActive)
            {
                ShowMain();
            }
            else
            {
                RefreshViews();
            }

            StatusMessage = Loc.Get("语言已切换");
        });
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        _uiDispatcher.Run(DeviceList.RefreshFavoriteStates);
    }

    /// <summary>把主窗口唤到前台（通知卡片点击、托盘恢复共用）。</summary>
    public void ActivateMainWindow() => _appHost.ActivateMainWindow();

    private void OnFirstUseTrusted(string peerId, string fingerprint)
    {
        _uiDispatcher.Run(() =>
        {
            StatusMessage = Loc.F("已记录新设备的证书指纹（{0}），再次连接会校验一致性", ShortenFingerprint(fingerprint));
        });

        _logger.LogInformation("TOFU 首次信任: {Peer} {Fingerprint}", peerId, fingerprint);
    }

    private void OnFingerprintMismatch(string peerId, string knownFingerprint, string presentedFingerprint)
    {
        _logger.LogWarning("证书指纹不一致（疑似中间人）: {Peer} 已知={Known} 本次={Presented}", peerId, knownFingerprint, presentedFingerprint);

        _uiDispatcher.Run(() =>
        {
            StatusMessage = Loc.Get("安全警告：设备证书指纹与记录不一致，连接已拒绝");
            _ = _messageBoxService.ShowMessageAsync(
                Loc.Get("安全警告"),
                Loc.F("设备 {0} 的证书指纹与之前记录的不一致，可能存在中间人攻击，连接已被拒绝。\n\n", peerId) +
                Loc.F("已记录：{0}\n", ShortenFingerprint(knownFingerprint)) +
                Loc.F("本次：  {0}\n\n", ShortenFingerprint(presentedFingerprint)) +
                Loc.Get("如果确认对方重装过系统/重新生成了证书，可在「设置 → 信任设备」中清除该设备的记录后重试。"),
                MessageBoxIcon.Warning);
        });
    }

    private static string ShortenFingerprint(string? fingerprint)
    {
        if (string.IsNullOrEmpty(fingerprint))
        {
            return Loc.Get("(空)");
        }

        return fingerprint.Length <= 16 ? fingerprint : $"{fingerprint[..16]}…";
    }

    /// <summary>
    /// 是否应把文本消息作为后台通知处理：只有隐藏到托盘或最小化才算后台。
    /// </summary>
    internal static bool IsBackgroundWindow(bool isVisible, WindowState windowState) =>
        !isVisible || windowState == WindowState.Minimized;

    /// <summary>文本消息有自己的通知，完成事件不能再弹一条「传输完成」覆盖掉它。</summary>
    internal static bool ShouldShowCompletionToast(bool isMessage, bool mainWindowInactive) =>
        !isMessage && mainWindowInactive;

    public void Dispose()
    {
        TransferList.Dispose();
        DeviceList.Dispose();

        _settingsService.Changed -= OnSettingsChanged;
        Loc.LanguageChanged -= OnLanguageChanged;
        _serviceManager.OnFirstUseTrusted -= OnFirstUseTrusted;
        _serviceManager.OnFingerprintMismatch -= OnFingerprintMismatch;
        _serviceManager.Dispose();
    }

    /// <summary>默认（无持久化）设置服务：仅在未注入 <see cref="IAppSettingsService"/> 时使用。</summary>
    internal sealed class InMemoryAppSettingsService : IAppSettingsService
    {
        private readonly AppSettings _current = new();

        public AppSettings Current => _current;

        public string SettingsFilePath => string.Empty;

        public event EventHandler? Changed;

        public void Update(Action<AppSettings> mutate)
        {
            mutate(_current);
            _current.Normalize();
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void Save()
        {
        }

        public bool Reload() => false;
    }

    /// <summary>未配置托盘时的空实现。</summary>
    internal sealed class NullTrayService : ITrayService
    {
        public bool IsAvailable => false;
        public void SetVisible(bool visible) { }
        public void ShowMainWindow() { }
        public void HideMainWindow() { }
        public bool IsExiting { get; set; }
        public void Exit() { }
        public void Dispose() { }
    }
}
