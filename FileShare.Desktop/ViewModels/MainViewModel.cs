using ITrayService = FileShare.Desktop.Services.ITrayService;
using Avalonia.Controls.ApplicationLifetimes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using FileShare.Core.Common;
using FileShare.Core.Models;
using FileShare.Core.Services;
using FileShare.Desktop.Services;
using FileShare.Desktop.Helpers;
using FileShare.Desktop.Theming;
using FileShare.Desktop.Views;
using FileShare.LocalSend;
using FileShare.Presentation;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Shyd.Prism.Dialogs;
using Shyd.Prism.Localization;
using Shyd.Prism.Regions;
using Shyd.Prism.Mvvm;
using FileShare.Presentation.Services;
using FileShare.Presentation.Abstractions;
using FileShare.Presentation.Helpers;

namespace FileShare.Desktop.ViewModels
{
    /// <summary>
    /// 主界面视图模型（外壳/协调者）：负责导航、状态栏、本机信息与服务生命周期；
    /// 设备发现、发送入口与传输列表分别委托给
    /// <see cref="DeviceListViewModel"/>、<see cref="SendViewModel"/>、<see cref="TransferListViewModel"/>。
    /// </summary>
    public partial class MainViewModel : ViewModelBase, INavigationAware, IShellContext
    {
        private readonly IFileShareServiceManager _serviceManager;
        private readonly IMessageBoxService _messageBoxService;
        private readonly IRegionManager _regionManager;
        private readonly IAppSettingsService _settingsService;
        private readonly IThemeService _themeService;
        private readonly IToastService? _toastService;
        private readonly ITrayService? _trayService;
        private readonly UiThreadDispatcher _uiDispatcher;
        private readonly IClassicDesktopStyleApplicationLifetime? _appLifetime;
        private readonly ILogger<MainViewModel> _logger;

        [ObservableProperty]
        public partial string StatusMessage { get; set; } = Loc.Get("准备就绪");

        [ObservableProperty]
        public partial string LocalDeviceSummary { get; set; } = string.Empty;

        /// <summary>本机设备信息。</summary>
        public DeviceInfo? LocalDevice { get; }

        /// <summary>
        /// 文件传输服务是否已成功启动。
        /// 启动失败（端口被系统保留 / 被占用）时进程仍会停留在界面上，
        /// 此时「关闭窗口隐藏到托盘」只会留下一个收不了文件的隐形进程，
        /// 所以关闭窗口需要直接退出而不是隐藏。
        /// </summary>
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

        public MainViewModel(
            IFileShareServiceManager serviceManager,
            IPickerService pickerService,
            IMessageBoxService messageBoxService,
            IDialogService dialogs,
            IRegionManager regionManager,
            IMessenger messenger,
            IClassicDesktopStyleApplicationLifetime? appLifetime,
            UiThreadDispatcher uiDispatcher,
            ILoggerFactory? loggerFactory = null,
            IAppSettingsService? settingsService = null,
            IThemeService? themeService = null,
            IToastService? toastService = null,
            ITrayService? trayService = null,
            ILocalSendInteropHost? localSendHost = null,
            IClipboardService? clipboardService = null)
        {
            _serviceManager = serviceManager ?? throw new ArgumentNullException(nameof(serviceManager));
            _messageBoxService = messageBoxService ?? throw new ArgumentNullException(nameof(messageBoxService));
            _regionManager = regionManager ?? throw new ArgumentNullException(nameof(regionManager));
            _logger = loggerFactory?.CreateLogger<MainViewModel>() ?? NullLogger<MainViewModel>.Instance;
            _uiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));

            // 子视图模型各自持有 ILogger<T>，日志分类能直接指向出问题的类型
            var subLoggerFactory = loggerFactory ?? NullLoggerFactory.Instance;

            // 设置与皮肤服务缺失时退化为「进程内默认值」，保证视图模型可独立创建（单元测试/设计器）
            _settingsService = settingsService ?? new InMemoryAppSettingsService();
            _themeService = themeService ?? new NoOpThemeService();
            _toastService = toastService;
            _trayService = trayService;
            _appLifetime = appLifetime;
            var clipboard = clipboardService ?? NullClipboardService.Instance;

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
                _serviceManager, pickerService, dialogs, clipboard, appLifetime, localSendHost, DeviceList, this,
                _uiDispatcher, _settingsService, subLoggerFactory.CreateLogger<SendViewModel>());
            TransferList = new TransferListViewModel(
                _serviceManager, pickerService, messageBoxService, dialogs, clipboard, _settingsService, toastService,
                appLifetime, localSendHost, DeviceList, this, _uiDispatcher, messenger, localDeviceId,
                subLoggerFactory.CreateLogger<TransferListViewModel>());

            _settingsService.Changed += OnSettingsChanged;
            Loc.LanguageChanged += OnLanguageChanged;
            _serviceManager.OnFirstUseTrusted += OnFirstUseTrusted;
            _serviceManager.OnFingerprintMismatch += OnFingerprintMismatch;

            ShowHistoryCommand = new RelayCommand(ShowHistory);
            ShowSettingsCommand = new RelayCommand(ShowSettings);

            _ = InitializeAsync();
        }

        /// <summary>导航进入主界面时刷新本机摘要（设置页改设备名后返回即更新）。</summary>
        public bool IsNavigationTarget(NavigationContext context) => true;

        public void OnNavigatedTo(NavigationContext context) => RefreshLocalDeviceSummary();

        public void OnNavigatedFrom(NavigationContext context)
        {
        }

        private void ShowHistory()
        {
            _regionManager.RequestNavigate(NavigationPages.MainRegion, NavigationPages.History);
        }

        private void ShowSettings()
        {
            _regionManager.RequestNavigate(NavigationPages.MainRegion, NavigationPages.Settings);
        }

        private void RefreshLocalDeviceSummary()
        {
            if (LocalDevice is not null)
            {
                LocalDeviceSummary = Loc.F("本机：{0} · {1}:{2}", LocalDevice.DeviceName, LocalDevice.IpAddress, LocalDevice.Port);
            }
        }

        private async Task InitializeAsync()
        {
            try
            {
                await _serviceManager.StartServicesAsync();
                IsServiceRunning = true;
                // 启动期间设备发现可能已经把状态栏更新为「发现设备: xxx」，不能无条件覆盖回「准备就绪」。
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
                // 端口被占用是最常见的启动失败原因（另一实例已在运行 / 端口被其它程序占用）
                // 注意 AccessDenied(10013) 与 AddressAlreadyInUse(10048) 是两回事：
                // 前者通常是端口落进了 WSL / Docker / Hyper-V 的动态保留段（netsh excludedportrange），
                // 提示用户「关闭另一个实例」完全无效，必须换端口。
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

        /// <summary>处理拖拽进来的文件/文件夹（由 MainView 的 DragDrop 事件调用）。</summary>
        public Task HandleDroppedPathsAsync(IReadOnlyList<string> paths) => Sender.HandleDroppedPathsAsync(paths);

        /// <summary>
        /// 语言切换后立即生效：重算依赖 Loc 的属性，并重建当前视图（{loc:Tr} 在视图加载时求值）。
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

                // 语言切换后重建当前页视图（保留 VM），{loc:Tr} 重新求值；
                // 设置页保留原有行为：切语言后回主界面
                if (_regionManager.GetActivePage(NavigationPages.MainRegion) == NavigationPages.Settings)
                {
                    _regionManager.RequestNavigate(NavigationPages.MainRegion, NavigationPages.Main);
                }
                else
                {
                    _regionManager.Refresh(NavigationPages.MainRegion);
                }

                StatusMessage = Loc.Get("语言已切换");
            });
        }

        /// <summary>
        /// 设置变化时刷新设备列表中的收藏状态：
        /// 这样在「接收请求」弹窗里勾选「以后自动接收」，列表里的 ★ 会立即同步（并置顶）。
        /// </summary>
        private void OnSettingsChanged(object? sender, EventArgs e)
        {
            _uiDispatcher.Run(DeviceList.RefreshFavoriteStates);
        }

        /// <summary>把主窗口唤到前台（通知卡片点击、托盘恢复共用）。</summary>
        public void ActivateMainWindow()
        {
            var window = _appLifetime?.MainWindow;
            if (window is null)
            {
                return;
            }

            window.Show();
            if (window.WindowState == Avalonia.Controls.WindowState.Minimized)
            {
                window.WindowState = Avalonia.Controls.WindowState.Normal;
            }

            window.Activate();
        }

        /// <summary>
        /// 首次信任某设备证书（TOFU）。
        /// </summary>
        private void OnFirstUseTrusted(string peerId, string fingerprint)
        {
            _uiDispatcher.Run(() =>
            {
                StatusMessage = Loc.F("已记录新设备的证书指纹（{0}），再次连接会校验一致性", ShortenFingerprint(fingerprint));
            });

            _logger.LogInformation("TOFU 首次信任: {Peer} {Fingerprint}", peerId, fingerprint);
        }

        /// <summary>
        /// 证书指纹不一致：疑似中间人攻击。连接已被拒绝，这里只负责提醒用户。
        /// </summary>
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
        /// 主窗口被其他窗口遮挡时 IsVisible 仍为 true、WindowState 仍为 Normal，应直接弹消息卡片。
        /// </summary>
        internal static bool IsBackgroundWindow(bool isVisible, Avalonia.Controls.WindowState windowState) =>
            !isVisible || windowState == Avalonia.Controls.WindowState.Minimized;

        /// <summary>
        /// 文本消息有自己的通知，完成事件不能再弹一条「传输完成」覆盖掉它。
        /// </summary>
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
    }

    /// <summary>
    /// 默认（无持久化）设置服务：仅在未注入 <see cref="IAppSettingsService"/> 时使用（设计器/单元测试）。
    /// </summary>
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

    /// <summary>
    /// 空实现皮肤服务：未注入 <see cref="IThemeService"/> 时使用。
    /// </summary>
    internal sealed class NoOpThemeService : IThemeService
    {
        public string Current { get; private set; } = ThemePack.DefaultId;

        public IReadOnlyList<ThemePack> AvailableThemes => Array.Empty<ThemePack>();

        public void Apply(string themeId) => Current = string.IsNullOrWhiteSpace(themeId) ? ThemePack.DefaultId : themeId;

        public void InitializeFromApplication(Avalonia.Application application) { }

        public int ReloadThemes() => 0;
    }
}
