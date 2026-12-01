using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using FileShare.Core.Models;
using FileShare.Core.Network;
using FileShare.Core.Network.Discovery;
using FileShare.Core.Services;
using FileShare.Desktop.Services;
using Shyd.Prism.Notifications;
using Shyd.Prism.Dialogs;
using Shyd.Prism.Regions;
using FileShare.Desktop.Theming;
using FileShare.LocalSend;
using FileShare.Desktop.Views;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Shyd.Prism.Localization;
using LocalSend.Core.Http.DtoV2;
using FileShare.Desktop.Helpers;
using Avalonia;

using Shyd.Prism.Mvvm;

namespace FileShare.Desktop.ViewModels
{
    /// <summary>
    /// 主界面视图模型：设备发现、手动 IP 直连、网段扫描、文件发送与传输任务管理。
    /// </summary>
    public partial class MainViewModel : ViewModelBase, INavigationAware
    {
        private readonly IFileShareServiceManager _serviceManager;
        private readonly IPlatformDialogService _dialogService;
        private readonly IDialogService _dialogs;
        private readonly IRegionManager _regionManager;
        private readonly IMessenger _messenger;
        private readonly IAppSettingsService _settingsService;
        private readonly IThemeService _themeService;
        private readonly IToastService? _toastService;
        private readonly ITrayService? _trayService;
        private readonly ILocalSendInteropHost? _localSendHost;
        private readonly Dictionary<string, LocalSendPeer> _localSendPeers = new();
        private readonly SynchronizationContext _uiContext;
        private readonly IClassicDesktopStyleApplicationLifetime? _appLifetime;
        private readonly IClipboardService _clipboardService;
        private readonly ILogger<MainViewModel> _logger;
        private readonly string _localDeviceId;

        private CancellationTokenSource? _scanCts;
        private SubnetScanProgressCollector? _scanCollector;
        private DispatcherTimer? _scanProgressTimer;
        private TransferQueueControl? _sendQueue;

        [ObservableProperty]
        public partial bool IsSending { get; set; }

        [ObservableProperty]
        public partial bool IsSendPaused { get; set; }
        [ObservableProperty]
        public partial bool IsScanning { get; set; }

        [ObservableProperty]
        public partial bool IsSubnetScanning { get; set; }

        [ObservableProperty]
        public partial bool IsConnecting { get; set; }

        [ObservableProperty]
        public partial double SubnetScanProgress { get; set; }

        [ObservableProperty]
        public partial string SubnetCidr { get; set; } = "192.168.1.0/24";

        [ObservableProperty]
        public partial string ManualAddress { get; set; } = string.Empty;

        [ObservableProperty]
        public partial string StatusMessage { get; set; } = Loc.Get("准备就绪");

        /// <summary>
        /// 文件传输服务是否已成功启动。
        /// 启动失败（端口被系统保留 / 被占用）时进程仍会停留在界面上，
        /// 此时「关闭窗口隐藏到托盘」只会留下一个收不了文件的隐形进程，
        /// 所以关闭窗口需要直接退出而不是隐藏。
        /// </summary>
        public bool IsServiceRunning { get; private set; }

        private DeviceItemViewModel? _selectedItem;

        public DeviceItemViewModel? SelectedItem
        {
            get => _selectedItem;
            set
            {
                if (SetProperty(ref _selectedItem, value))
                {
                    OnPropertyChanged(nameof(SelectedDevice));
                    OnPropertyChanged(nameof(IsDeviceSelected));
                }
            }
        }

        [ObservableProperty]
        public partial string LocalDeviceSummary { get; set; } = string.Empty;

        /// <summary>本机设备信息。</summary>
        public DeviceInfo? LocalDevice { get; }

        /// <summary>窗口标题。</summary>
        public string WindowTitle => LocalDevice is null
            ? Loc.Get("FileShare 局域网传输")
            : Loc.F("FileShare 局域网传输 - {0} ({1})", LocalDevice.DeviceName, LocalDevice.IpAddress);

        /// <summary>
        /// 当前选中的设备。保留 <see cref="DeviceInfo"/> 形态，便于外部/测试直接赋值。
        /// </summary>
        public DeviceInfo? SelectedDevice
        {
            get => SelectedItem?.Device;
            set
            {
                if (value is null)
                {
                    SelectedItem = null;
                    return;
                }

                var item = Devices.FirstOrDefault(device => device.DeviceId == value.DeviceId);
                if (item is null)
                {
                    item = new DeviceItemViewModel(value, _settingsService.Current.IsFavorite(value.DeviceId));
                    Devices.Add(item);
                }

                SelectedItem = item;
            }
        }

        public bool IsDeviceSelected => SelectedDevice is not null;

        public bool HasTransferTasks => TransferTasks.Count > 0;

        /// <summary>设备数量文本。</summary>
        public string DeviceCountText => Loc.F("共 {0} 台", Devices.Count);

        public ObservableCollection<DeviceItemViewModel> Devices { get; }
        public ObservableCollection<FileTransferViewModel> TransferTasks { get; }
        public ObservableCollection<FileTransferViewModel> SentTransferTasks { get; }
        public ObservableCollection<FileTransferViewModel> ReceivedTransferTasks { get; }

        /// <summary>待发送队列（可重排）。</summary>
        public ObservableCollection<SendQueueItemViewModel> SendQueue { get; } = new();

        /// <summary>队列是否有待发送项。</summary>
        public bool HasQueue => SendQueue.Count > 0;

        /// <summary>队列数量文本。</summary>
        public string QueueCountText => Loc.F("待发送 {0} 项", SendQueue.Count);

        public ICommand RefreshDevicesCommand { get; }
        public ICommand SendFileCommand { get; }
        public ICommand SendFilesCommand { get; }
        public ICommand SendFolderCommand { get; }
        public ICommand SendTextCommand { get; }
        public ICommand SendClipboardCommand { get; }
        public ICommand ConnectByAddressCommand { get; }
        public ICommand ScanSubnetCommand { get; }
        public ICommand CancelSubnetScanCommand { get; }
        public ICommand ToggleFavoriteCommand { get; }
        public ICommand AcceptTransferCommand { get; }
        public ICommand RejectTransferCommand { get; }
        public ICommand RemoveTransferCommand { get; }
        public ICommand RetryTransferCommand { get; }
        public ICommand CopyMessageCommand { get; }
        public ICommand ShowHistoryCommand { get; }
        public ICommand ShowSettingsCommand { get; }
        public ICommand PauseSendCommand { get; }
        public ICommand ResumeSendCommand { get; }
        public ICommand CancelSendCommand { get; }
        public ICommand MoveQueueUpCommand { get; }
        public ICommand MoveQueueDownCommand { get; }
        public ICommand RemoveQueueItemCommand { get; }
        public ICommand ClearQueueCommand { get; }

        public MainViewModel(
            IFileShareServiceManager serviceManager,
            IPlatformDialogService dialogService,
            IDialogService dialogs,
            IRegionManager regionManager,
            IMessenger messenger,
            IClassicDesktopStyleApplicationLifetime? appLifetime,
            SynchronizationContext uiContext,
            ILoggerFactory? loggerFactory = null,
            IAppSettingsService? settingsService = null,
            IThemeService? themeService = null,
            IToastService? toastService = null,
            ITrayService? trayService = null,
            ILocalSendInteropHost? localSendHost = null,
            IClipboardService? clipboardService = null)
        {
            _serviceManager = serviceManager ?? throw new ArgumentNullException(nameof(serviceManager));
            _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
            _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
            _regionManager = regionManager ?? throw new ArgumentNullException(nameof(regionManager));
            _messenger = messenger ?? throw new ArgumentNullException(nameof(messenger));
            _appLifetime = appLifetime;
            _uiContext = uiContext ?? SynchronizationContext.Current ?? new SynchronizationContext();
            _logger = loggerFactory?.CreateLogger<MainViewModel>() ?? NullLogger<MainViewModel>.Instance;

            // 设置与皮肤服务缺失时退化为「进程内默认值」，保证视图模型可独立创建（单元测试/设计器）
            _settingsService = settingsService ?? new InMemoryAppSettingsService();
            _themeService = themeService ?? new NoOpThemeService();
            _toastService = toastService;
            _trayService = trayService;
            _localSendHost = localSendHost;
            _clipboardService = clipboardService ?? NullClipboardService.Instance;

            Devices = new ObservableCollection<DeviceItemViewModel>();
            TransferTasks = new ObservableCollection<FileTransferViewModel>();
            SentTransferTasks = new ObservableCollection<FileTransferViewModel>();
            ReceivedTransferTasks = new ObservableCollection<FileTransferViewModel>();
            TransferTasks.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasTransferTasks));
            Devices.CollectionChanged += (_, _) => OnPropertyChanged(nameof(DeviceCountText));
            if (_localSendHost is not null)
            {
                _localSendHost.PeerDiscovered += OnLocalSendPeerDiscovered;
                _localSendHost.PeerLost += OnLocalSendPeerLost;
                foreach (var peer in _localSendHost.Peers)
                {
                    RegisterLocalSendPeer(peer);
                }
            }

            SendQueue.CollectionChanged += (_, _) =>
            {
                OnPropertyChanged(nameof(HasQueue));
                OnPropertyChanged(nameof(QueueCountText));
            };

            LocalDevice = _serviceManager.GetLocalDeviceInfo();
            _localDeviceId = LocalDevice?.DeviceId ?? string.Empty;
            if (LocalDevice is not null)
            {
                LocalDeviceSummary = Loc.F("本机：{0} · {1}:{2}", LocalDevice.DeviceName, LocalDevice.IpAddress, LocalDevice.Port);
            }

            // 默认填入本机所在网段，用户直接点「扫描」即可
            SubnetCidr = LocalNetworkHelper.GetSuggestedCidr() ?? "192.168.1.0/24";

            _serviceManager.OnDeviceDiscovered += OnDeviceDiscovered;
            _serviceManager.OnDeviceRemoved += OnDeviceRemoved;
            _serviceManager.OnTransferRequestSendAndReceive += OnTransferRequestSendAndReceive;
            _serviceManager.OnTransferProgressUpdated += OnTransferProgressUpdated;
            _serviceManager.OnTransferCompleted += OnTransferCompleted;
            _settingsService.Changed += OnSettingsChanged;
            Loc.LanguageChanged += OnLanguageChanged;
            _serviceManager.OnFirstUseTrusted += OnFirstUseTrusted;
            _serviceManager.OnFingerprintMismatch += OnFingerprintMismatch;

            // 外部协议（LocalSend / 网页分享）的传输更新经 WeakReferenceMessenger 进入传输列表。
            // 用 static 处理器 + this 作为 recipient：消息总线只弱引用 ViewModel，
            // 处理器不捕获 this，即便忘记退订也不会把 ViewModel 钉在内存里（Dispose 仍显式退订）。
            _messenger.Register<ExternalTransferUpdate>(
                this,
                static (recipient, update) => ((MainViewModel)recipient).ReportExternalTransfer(update));

            RefreshDevicesCommand = new RelayCommand(async () => await RefreshDevicesAsync());
            SendFileCommand = new RelayCommand(async () => await SendFileAsync());
            SendFilesCommand = new RelayCommand(async () => await SendFilesAsync());
            SendFolderCommand = new RelayCommand(async () => await SendFolderAsync());
            SendTextCommand = new RelayCommand(async () => await SendTextAsync());
            SendClipboardCommand = new RelayCommand(async () => await SendClipboardAsync());
            ConnectByAddressCommand = new RelayCommand(async () => await ConnectByAddressAsync());
            ScanSubnetCommand = new AsyncRelayCommand(ScanSubnetAsync);
            CancelSubnetScanCommand = new RelayCommand(CancelSubnetScan);
            ToggleFavoriteCommand = new RelayCommand<DeviceItemViewModel>(ToggleFavorite);
            AcceptTransferCommand = new RelayCommand<FileTransferViewModel>(AcceptTransfer);
            RejectTransferCommand = new RelayCommand<FileTransferViewModel>(RejectTransfer);
            RemoveTransferCommand = new RelayCommand<FileTransferViewModel>(RemoveTransfer);
            RetryTransferCommand = new RelayCommand<FileTransferViewModel>(RetryTransfer);
            CopyMessageCommand = new RelayCommand<FileTransferViewModel>(async item => await CopyMessageAsync(item));
            ShowHistoryCommand = new RelayCommand(ShowHistory);
            ShowSettingsCommand = new RelayCommand(ShowSettings);
            PauseSendCommand = new RelayCommand(PauseSending);
            ResumeSendCommand = new RelayCommand(ResumeSending);
            CancelSendCommand = new RelayCommand(CancelSending);
            MoveQueueUpCommand = new RelayCommand<SendQueueItemViewModel>(item => MoveQueueItem(item, -1));
            MoveQueueDownCommand = new RelayCommand<SendQueueItemViewModel>(item => MoveQueueItem(item, 1));
            RemoveQueueItemCommand = new RelayCommand<SendQueueItemViewModel>(RemoveQueueItem);
            ClearQueueCommand = new RelayCommand(ClearQueue);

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
                StatusMessage = Loc.Get("准备就绪");
                _logger.LogInformation("服务启动成功");
            }
            catch (Exception ex)
            {
                IsServiceRunning = false;
                // 端口被占用是最常见的启动失败原因（另一实例已在运行 / 端口被其它程序占用）
                // 注意 AccessDenied(10013) 与 AddressAlreadyInUse(10048) 是两回事：
                // 前者通常是端口落进了 WSL / Docker / Hyper-V 的动态保留段（netsh excludedportrange），
                // 提示用户“关闭另一个实例”完全无效，必须换端口。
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

        private async Task RefreshDevicesAsync()
        {
            try
            {
                IsScanning = true;
                StatusMessage = Loc.Get("正在扫描设备...");
                await _serviceManager.RefreshDevicesAsync();
                await Task.Delay(2000); // 等待设备响应
                StatusMessage = Loc.F("扫描完成，当前在线 {0} 台设备", Devices.Count);
            }
            catch (Exception ex)
            {
                StatusMessage = Loc.F("扫描设备失败: {0}", ex.Message);
                _logger.LogError(ex, "扫描设备失败");
            }
            finally
            {
                IsScanning = false;
            }
        }

        /// <summary>
        /// 单文件发送（保留旧入口）。
        /// </summary>
        private async Task SendFileAsync()
        {
            if (SelectedDevice is null)
            {
                StatusMessage = Loc.Get("请先选择目标设备");
                return;
            }

            var target = SelectedDevice;
            var files = await _dialogService.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
            {
                Title = Loc.Get("选择要发送的文件"),
                AllowMultiple = false
            });

            if (files.Count == 0)
            {
                return;
            }

            var filePath = files[0].Path.LocalPath;

            try
            {
                StatusMessage = Loc.F("准备发送文件: {0}", Path.GetFileName(filePath));
                var success = await _serviceManager.SendFileAsync(filePath, target);

                if (success)
                {
                    StatusMessage = Loc.Get("文件发送成功");
                    _logger.LogInformation("文件发送成功: {Path} 到设备 {Device}", filePath, target.DeviceName);
                }
                else
                {
                    StatusMessage = Loc.Get("文件发送失败");
                    _logger.LogError("文件发送失败: {Path} 到设备 {Device}", filePath, target.DeviceName);
                }
            }
            catch (Exception ex)
            {
                StatusMessage = Loc.F("发送文件失败: {0}", ex.Message);
                _logger.LogError(ex, "发送文件失败: {Path} 到设备 {Device}", filePath, target.DeviceName);
            }
        }

        /// <summary>
        /// 多文件发送（对应 LocalSend 的「一次拖入/选择多个文件」）。
        /// </summary>
        private async Task SendFilesAsync()
        {
            if (SelectedDevice is null)
            {
                StatusMessage = Loc.Get("请先选择目标设备");
                return;
            }

            var target = SelectedDevice;
            var files = await _dialogService.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
            {
                Title = Loc.Get("选择要发送的文件（可多选）"),
                AllowMultiple = true
            });

            if (files.Count == 0)
            {
                return;
            }

            var paths = files.Select(file => file.Path.LocalPath).Where(File.Exists).ToList();
            if (paths.Count == 0)
            {
                StatusMessage = Loc.Get("没有可发送的文件");
                return;
            }

            var progress = new Progress<FileSendProgress>(item =>
            {
                StatusMessage = Loc.F("正在发送 ({0}/{1}): {2}", item.Index, item.Total, Path.GetFileName(item.FilePath));
            });

            EnqueueFiles(paths);
            await StartQueueIfIdleAsync();
        }

        /// <summary>
        /// 把文件加入发送队列（文件夹会展开为其中的文件，保留相对路径）。
        /// </summary>
        private void EnqueueFiles(IEnumerable<string> filePaths, string? folderRoot = null, string? folderName = null)
        {
            foreach (var path in filePaths)
            {
                string? relativePath = null;
                if (!string.IsNullOrEmpty(folderRoot) && !string.IsNullOrEmpty(folderName))
                {
                    relativePath = Path.Combine(folderName, Path.GetRelativePath(folderRoot, path));
                }

                SendQueue.Add(new SendQueueItemViewModel(path, relativePath));
            }
        }

        private void EnqueueFolder(string folderPath)
        {
            try
            {
                var root = new DirectoryInfo(folderPath);
                var files = root.EnumerateFiles("*", SearchOption.AllDirectories)
                    .Select(file => file.FullName)
                    .ToList();

                if (files.Count == 0)
                {
                    StatusMessage = Loc.Get("文件夹为空，无需发送");
                    return;
                }

                EnqueueFiles(files, folderPath, root.Name);
                StatusMessage = Loc.F("已加入队列：{0} 个文件", files.Count);
            }
            catch (Exception ex)
            {
                StatusMessage = Loc.F("读取文件夹失败: {0}", ex.Message);
                _logger.LogError(ex, "读取文件夹失败: {Path}", folderPath);
            }
        }

        private void MoveQueueItem(SendQueueItemViewModel? item, int offset)
        {
            if (item is null)
            {
                return;
            }

            var index = SendQueue.IndexOf(item);
            var target = index + offset;

            if (index < 0 || target < 0 || target >= SendQueue.Count)
            {
                return;
            }

            SendQueue.Move(index, target);
        }

        private void RemoveQueueItem(SendQueueItemViewModel? item)
        {
            if (item is not null)
            {
                SendQueue.Remove(item);
            }
        }

        private void ClearQueue()
        {
            if (IsSending)
            {
                StatusMessage = Loc.Get("正在发送，请先暂停或取消后再清空队列");
                return;
            }

            SendQueue.Clear();
            StatusMessage = Loc.Get("已清空发送队列");
        }

        /// <summary>
        /// 按当前队列顺序逐项发送（暂停后可调整顺序，重排立即生效）。
        /// </summary>
        private async Task StartQueueIfIdleAsync()
        {
            if (IsSending || SendQueue.Count == 0)
            {
                return;
            }

            var target = SelectedDevice;
            if (target is null)
            {
                StatusMessage = Loc.Get("请先选择目标设备，选择后可继续发送队列");
                return;
            }

            var total = SendQueue.Count;
            var index = 0;
            var failed = 0;
            var queue = BeginSendQueue();

            try
            {
                while (SendQueue.Count > 0)
                {
                    if (queue.IsCancelled)
                    {
                        break;
                    }

                    var item = SendQueue[0];
                    index++;
                    StatusMessage = Loc.F("正在发送 ({0}/{1}): {2}", index, total, item.DisplayName);

                    bool success;
                    try
                    {
                        success = await SendSingleToTargetAsync(item.Path, item.RelativePath, queue, null);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "发送文件失败: {Path}", item.Path);
                        success = false;
                    }

                    if (!success)
                    {
                        failed++;
                    }

                    SendQueue.Remove(item);
                }

                StatusMessage = queue.IsCancelled
                    ? Loc.Get("已取消发送（剩余项目仍在队列中）")
                    : failed == 0
                        ? Loc.F("{0} 个文件发送成功", total)
                        : Loc.F("发送完成：成功 {0} 个，失败 {1} 个", total - failed, failed);
            }
            finally
            {
                EndSendQueue();
            }
        }

        /// <summary>
        /// 开始一批发送：创建队列控制器，返回给 SendFilesAsync / SendFolderAsync。
        /// </summary>
        private TransferQueueControl BeginSendQueue()
        {
            EndSendQueue();

            _sendQueue = new TransferQueueControl();
            IsSending = true;
            IsSendPaused = false;
            return _sendQueue;
        }

        /// <summary>结束一批发送并释放队列控制器。</summary>
        private void EndSendQueue()
        {
            _sendQueue?.Dispose();
            _sendQueue = null;
            IsSending = false;
            IsSendPaused = false;
        }

        private void PauseSending()
        {
            if (_sendQueue is null || _sendQueue.IsPaused)
            {
                return;
            }

            _sendQueue.Pause();
            IsSendPaused = true;
            StatusMessage = Loc.Get("已暂停：当前文件传完后暂停，点击「继续」恢复");
        }

        private void ResumeSending()
        {
            if (_sendQueue is null || !_sendQueue.IsPaused)
            {
                return;
            }

            _sendQueue.Resume();
            IsSendPaused = false;
            StatusMessage = Loc.Get("已继续发送");
        }

        private void CancelSending()
        {
            if (_sendQueue is null)
            {
                return;
            }

            _sendQueue.Cancel();
            StatusMessage = Loc.Get("正在取消发送...");
        }
        /// <summary>
        /// 发送整个文件夹（保留目录结构）。
        /// </summary>
        private async Task SendFolderAsync()
        {
            if (SelectedDevice is null)
            {
                StatusMessage = Loc.Get("请先选择目标设备");
                return;
            }

            var target = SelectedDevice;
            var folders = await _dialogService.OpenFolderPickerAsync(new Avalonia.Platform.Storage.FolderPickerOpenOptions
            {
                Title = Loc.Get("选择要发送的文件夹"),
                AllowMultiple = false
            });

            if (folders.Count == 0)
            {
                return;
            }

            var uri = folders[0].Path;
            var folderPath = uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeFile ? uri.LocalPath : uri.OriginalString;

            var progress = new Progress<FileSendProgress>(item =>
            {
                StatusMessage = Loc.F("正在发送文件夹 ({0}/{1}): {2}", item.Index, item.Total, Path.GetFileName(item.FilePath));
            });

            EnqueueFolder(folderPath);
            await StartQueueIfIdleAsync();
        }

        /// <summary>
        /// 发送文本（对端收到一条可复制的文本消息，不落盘）。
        /// </summary>
        private async Task SendTextAsync()
        {
            if (SelectedDevice is null)
            {
                StatusMessage = Loc.Get("请先选择目标设备");
                return;
            }

            var target = SelectedDevice;

            if (_appLifetime?.MainWindow is null)
            {
                StatusMessage = Loc.Get("当前窗口不可用，无法打开文本编辑框");
                return;
            }

            // 按名称打开（仿 Prism 的 ShowDialog("DialogView")，非泛型；泛型 ShowDialogAsync<TViewModel> 等价）
            var result = await _dialogs.ShowDialogAsync(
                SendTextViewModel.DialogKeys.DialogName,
                new DialogParameters
                {
                    [SendTextViewModel.DialogKeys.TargetDeviceName] = target.DeviceName
                });

            result.Parameters.TryGetValue<string>(SendTextViewModel.DialogKeys.Text, out var text);
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            await SendTextCoreAsync(text);
        }

        /// <summary>
        /// 发送系统剪贴板：优先文件 → 图片（截图转 PNG）→ 文本兜底（作为文本消息）。
        /// </summary>
        private async Task SendClipboardAsync()
        {
            if (SelectedDevice is null)
            {
                StatusMessage = Loc.Get("请先选择目标设备");
                return;
            }

            try
            {
                var content = await _clipboardService.ReadAsync().ConfigureAwait(true);
                if (content is null)
                {
                    StatusMessage = Loc.Get("剪贴板不可用");
                    return;
                }

                switch (content.Kind)
                {
                    // ① 文件（或文件夹）：走现有批量发送队列
                    case ClipboardContentKind.Files:
                        StatusMessage = Loc.F("剪贴板中有 {0} 个文件，正在发送...", content.FilePaths.Count);
                        await SendPathsAsync(content.FilePaths);
                        return;

                    // ② 图片：截图通常在剪贴板里是位图，由服务另存为 PNG 后发送
                    case ClipboardContentKind.Image when content.ImagePath is { } imagePath:
                        try
                        {
                            StatusMessage = Loc.Get("正在发送剪贴板图片...");
                            await SendPathsAsync(new[] { imagePath });
                        }
                        finally
                        {
                            TryDeleteQuietly(imagePath);
                        }
                        return;

                    // ③ 文本兜底：作为原生文本消息发送
                    case ClipboardContentKind.Text when !string.IsNullOrWhiteSpace(content.Text):
                        await SendTextCoreAsync(content.Text);
                        return;

                    default:
                        StatusMessage = Loc.Get("剪贴板中没有可发送的内容");
                        return;
                }
            }
            catch (Exception ex)
            {
                StatusMessage = Loc.F("读取剪贴板失败: {0}", ex.Message);
                _logger.LogWarning(ex, "读取剪贴板失败");
            }
        }

        private static void TryDeleteQuietly(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception)
            {
                // 临时文件清理失败不影响结果
            }
        }

        /// <summary>把一批本地路径加入发送队列并等待发送完成。</summary>
        private async Task SendPathsAsync(IReadOnlyList<string> paths)
        {
            var existing = paths.Where(File.Exists).ToList();
            if (existing.Count == 0)
            {
                StatusMessage = Loc.Get("没有可发送的文件");
                return;
            }

            EnqueueFiles(existing);
            await StartQueueIfIdleAsync();
        }

        /// <summary>
        /// 把文本发给当前选中的设备：LocalSend 走 Preview 信号，自有协议走原生文本消息类型。
        /// </summary>
        private async Task SendTextCoreAsync(string text)
        {
            var target = SelectedDevice;
            if (target is null)
            {
                return;
            }

            try
            {
                StatusMessage = Loc.F("正在发送文本（{0} 字符）...", text.Length);
                bool success;
                string? error = null;
                if (SelectedLocalSendPeer is { } localSendPeer && _localSendHost is not null)
                {
                    var result = await _localSendHost.SendMessageAsync(localSendPeer, text);
                    success = result.Success;
                    error = result.Error;
                }
                else
                {
                    success = await _serviceManager.SendTextMessageAsync(text, target);
                }

                StatusMessage = success
                    ? Loc.Get("文本已发送")
                    : string.IsNullOrEmpty(error)
                        ? Loc.Get("文本发送失败")
                        : Loc.F("发送失败: {0}", error!);
            }
            catch (Exception ex)
            {
                StatusMessage = Loc.F("发送文本失败: {0}", ex.Message);
                _logger.LogError(ex, "发送文本失败");
            }
        }

        /// <summary>
        /// 处理拖拽进来的文件/文件夹（由 MainView 的 DragDrop 事件调用）。
        /// </summary>
        public async Task HandleDroppedPathsAsync(IReadOnlyList<string> paths)
        {
            if (paths is null || paths.Count == 0)
            {
                return;
            }

            // 未选设备但只发现了一台时，自动选中，省一次点击
            if (SelectedDevice is null)
            {
                if (Devices.Count == 1)
                {
                    SelectedItem = Devices[0];
                }
                else
                {
                    StatusMessage = Loc.Get("请先在左侧选择目标设备，再拖入文件");
                    return;
                }
            }

            var target = SelectedDevice!;
            var files = paths.Where(File.Exists).ToList();
            var folders = paths.Where(Directory.Exists).ToList();

            if (files.Count == 0 && folders.Count == 0)
            {
                StatusMessage = Loc.Get("拖入的内容无法识别");
                return;
            }

            var progress = new Progress<FileSendProgress>(item =>
            {
                StatusMessage = Loc.F("正在发送 ({0}/{1}): {2}", item.Index, item.Total, Path.GetFileName(item.FilePath));
            });

            if (files.Count > 0)
            {
                EnqueueFiles(files);
            }

            foreach (var folder in folders)
            {
                EnqueueFolder(folder);
            }

            await StartQueueIfIdleAsync();
        }

        /// <summary>
        /// 手动输入 IP（可带端口）直连。跨子网或广播被拦截时使用。
        /// </summary>
        private async Task ConnectByAddressAsync()
        {
            if (IsConnecting)
            {
                return;
            }

            var input = ManualAddress?.Trim();
            if (string.IsNullOrEmpty(input))
            {
                StatusMessage = Loc.Get("请输入设备 IP 地址，例如 192.168.1.20 或 192.168.1.20:5237");
                return;
            }

            if (!DeviceAddress.TryParse(input, _settingsService.Current.TransferPort, out _, out var error))
            {
                StatusMessage = error ?? Loc.Get("地址格式不正确");
                return;
            }

            IsConnecting = true;
            StatusMessage = Loc.F("正在连接 {0} ...", input);
            try
            {
                var device = await _serviceManager.ConnectByAddressAsync(input);
                if (device is null)
                {
                    // 兜底：对端可能是官方 LocalSend 客户端（HTTP v2），用 /info 探测
                    var probed = await TryProbeLocalSendAsync(input).ConfigureAwait(true);
                    if (probed is not null)
                    {
                        RegisterLocalSendPeer(probed);
                        SelectedItem = Devices.FirstOrDefault(item => item.DeviceId == probed.DeviceId);
                        StatusMessage = Loc.F("已连接 {0} ({1}:{2})", probed.Alias, probed.IpAddress, probed.Port);
                        ManualAddress = string.Empty;
                        return;
                    }

                    StatusMessage = Loc.F("无法连接 {0}，请确认对端已启动、端口开放且网络可达", input);
                    _logger.LogWarning("手动连接失败: {Address}", input);
                    return;
                }

                AddOrUpdateDevice(device);
                SelectedDevice = device;
                StatusMessage = Loc.F("已连接 {0} ({1}:{2})", device.DeviceName, device.IpAddress, device.Port);
                ManualAddress = string.Empty;
            }
            catch (Exception ex)
            {
                StatusMessage = Loc.F("连接失败: {0}", ex.Message);
                _logger.LogError(ex, "手动连接失败: {Address}", input);
            }
            finally
            {
                IsConnecting = false;
            }
        }

        /// <summary>
        /// 探测目标是否为 LocalSend 设备（输入可带端口，默认 53317）。
        /// </summary>
        private async Task<LocalSendPeer?> TryProbeLocalSendAsync(string input)
        {
            if (_localSendHost is null)
            {
                return null;
            }

            var port = 53317;
            var address = input.Trim();

            var colon = address.LastIndexOf(':');
            if (colon > 0 && int.TryParse(address[(colon + 1)..], out var explicitPort))
            {
                address = address[..colon];
                port = explicitPort;
            }

            try
            {
                return await _localSendHost.ProbePeerAsync(address, port).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "探测 LocalSend 设备失败: {Address}:{Port}", address, port);
                return null;
            }
        }

        /// <summary>
        /// 扫描一个网段（跨子网场景下的批量发现）。
        /// </summary>
        private async Task ScanSubnetAsync()
        {
            if (IsSubnetScanning)
            {
                return;
            }

            if (!SubnetScanner.TryParseCidr(SubnetCidr, out _, out _, out var error))
            {
                StatusMessage = error ?? Loc.Get("网段格式不正确");
                return;
            }

            IsSubnetScanning = true;
            SubnetScanProgress = 0;
            StatusMessage = Loc.Get("正在扫描网段…");
            _scanCts = new CancellationTokenSource();

            // 扫描期间对 UI 线程「零跨线程投递」：后台只把结果聚合进采集器，结束时一次性入列。
            // Windows 手动拖动窗口会进入 modal move loop，线程池 Timer + Post 会和输入/渲染
            // 争用 UI 线程。进度条与「当前扫描 IP」都由 UI 线程自己的 DispatcherTimer
            // 以 Background 优先级低频直读采集器快照：不排队自定义消息、不逐条刷新，
            // 拖动/输入优先，进度与 IP 仍可见。
            var collector = new SubnetScanProgressCollector();
            _scanCollector = collector;
            _scanProgressTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                // 共享 socket 批量探测下 /24 只需约 0.7 秒，1 秒间隔会让 IP 显示来不及出现；
                // 300ms 是低频折中（大网段约 4 秒 → 十余次），且是 UI 线程自己的 Background
                // 定时器，不是线程池 Timer + Post，拖动/输入始终优先。
                Interval = TimeSpan.FromMilliseconds(300)
            };
            _scanProgressTimer.Tick += (_, _) =>
            {
                if (_scanCollector is not { Total: > 0 } current)
                {
                    return;
                }

                // 进度与「当前 IP」同一节奏（300ms 一次）更新：两者都只读采集器快照，
                // 不跨线程 Post、不逐条刷新；Background 优先级让拖动 / 输入始终优先。
                var percent = current.Percent;
                if (Math.Abs(SubnetScanProgress - percent) > 0.05)
                {
                    SubnetScanProgress = percent;
                }

                var address = current.CurrentAddress;
                if (string.IsNullOrEmpty(address))
                {
                    return;
                }

                var text = Loc.F("正在扫描 {0} ... ({1}/{2})",
                    address, current.Scanned, current.Total);
                if (!string.Equals(StatusMessage, text, StringComparison.Ordinal))
                {
                    StatusMessage = text;
                }
            };
            _scanProgressTimer.Start();

            var scanToken = _scanCts.Token;
            IReadOnlyList<DeviceInfo>? scannedDevices = null;
            try
            {
                scannedDevices = await _serviceManager.ScanSubnetAsync(SubnetCidr, collector, scanToken);
                // 批量探测的取消是正常控制流（不抛 OCE），用令牌状态判断收尾文案；
                // 下面的 catch 仍保留，用于预取消或回退路径按 .NET 契约抛出的 OCE。
                StatusMessage = scanToken.IsCancellationRequested
                    ? Loc.Get("已停止扫描")
                    : Loc.F("扫描完成，网段 {0} 内发现 {1} 台设备", SubnetCidr, scannedDevices.Count);
            }
            catch (OperationCanceledException)
            {
                StatusMessage = Loc.Get("已停止扫描");
            }
            catch (Exception ex)
            {
                StatusMessage = Loc.F("扫描失败: {0}", ex.Message);
                _logger.LogError(ex, "扫描网段失败: {Cidr}", SubnetCidr);
            }
            finally
            {
                // 先停掉低优先级定时器，避免收尾文案被最后一次 Tick 覆盖。
                _scanProgressTimer?.Stop();
                _scanProgressTimer = null;

                // 正常完成 / 取消 / 失败都保留已探测到的设备，一次性并入列表。
                // 权威结果是扫描返回值；采集器里的 FoundDevice 作为补充 —— 共享 socket
                // 批量探测下迟到的 UDP 应答可能晚于对应地址的进度上报，单靠采集器会漏设备。
                var (_, foundDevices) = collector.Drain();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var device in foundDevices.Concat(scannedDevices ?? Array.Empty<DeviceInfo>()))
                {
                    if (seen.Add(device.DeviceId))
                    {
                        AddOrUpdateDevice(device, silent: true);
                    }
                }

                _scanCollector = null;
                IsSubnetScanning = false;
                SubnetScanProgress = 0;
                _scanCts?.Dispose();
                _scanCts = null;
            }
        }

        private void CancelSubnetScan()
        {
            // 先停掉进度/IP 刷新：取消到 finally 之间还有一小段异步时间，
            // 低频 Tick 会把「正在停止扫描…」覆盖回「正在扫描 x.x.x.x ...」。
            _scanProgressTimer?.Stop();

            // 立刻给 UI 反馈，不等后台扫描收尾。
            StatusMessage = Loc.Get("正在停止扫描…");

            var cts = _scanCts;
            if (cts is null)
            {
                return;
            }

            _ = CancelScanAsync(cts);
        }

        private async Task CancelScanAsync(CancellationTokenSource cts)
        {
            try
            {
                // CancelAsync 把已注册的取消回调放到线程池执行，不阻塞 UI 线程；
                // 异常在这里被完整观察，不会变成 UnobservedTaskException。
                await cts.CancelAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                // 扫描已结束并释放了 CTS，忽略
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "取消网段扫描时回调异常");
            }
        }

        private void ToggleFavorite(DeviceItemViewModel? item)
        {
            if (item is null)
            {
                return;
            }

            var isFavorite = false;
            _settingsService.Update(settings => isFavorite = settings.ToggleFavorite(item.DeviceId));

            item.IsFavorite = isFavorite;

            // 收藏的设备置顶
            var index = Devices.IndexOf(item);
            if (isFavorite && index > 0)
            {
                Devices.RemoveAt(index);
                Devices.Insert(0, item);
            }

            StatusMessage = isFavorite
                ? Loc.F("已收藏 {0}；在设置中开启「自动接收收藏设备」后可免确认接收", item.DeviceName)
                : Loc.F("已取消收藏 {0}", item.DeviceName);
        }

        private async void AcceptTransfer(FileTransferViewModel? viewModel)
        {
            if (viewModel?.TransferId is null)
            {
                return;
            }

            // 设置了固定保存目录时不再每次询问
            var fixedDirectory = _settingsService.Current.SaveDirectory;
            if (!string.IsNullOrEmpty(fixedDirectory))
            {
                _serviceManager.HandleTransferRequest(viewModel.TransferId, true, fixedDirectory);
                StatusMessage = Loc.F("开始接收文件: {0} (保存到: {1})", viewModel.FileName, fixedDirectory);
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

            var savePath = MainViewModel.GetSafePath(folder[0].Path);
            _serviceManager.HandleTransferRequest(viewModel.TransferId, true, savePath);
            StatusMessage = Loc.F("开始接收文件: {0} (保存到: {1})", viewModel.FileName, savePath);
            _logger.LogInformation("开始接收文件: {File} (保存到: {Path})", viewModel.FileName, savePath);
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

            _serviceManager.HandleTransferRequest(viewModel.TransferId, false);
            StatusMessage = Loc.F("已拒绝文件: {0}", viewModel.FileName);
            _logger.LogInformation("已拒绝文件: {File}", viewModel.FileName);
        }

        /// <summary>
        /// 把设备合并到列表：已存在则刷新显示，不存在则按「收藏优先」插入。
        /// </summary>
        private void AddOrUpdateDevice(DeviceInfo device, bool silent = false)
        {
            if (device is null || string.IsNullOrEmpty(device.DeviceId) || device.DeviceId == _localDeviceId)
            {
                return;
            }

            var existing = Devices.FirstOrDefault(item => item.DeviceId == device.DeviceId);
            if (existing is not null)
            {
                existing.RefreshDisplay();
                return;
            }

            // 同一台设备可能先通过 LocalSend 被发现；FileShare 协议条目信息更完整，替换掉它
            var localSendDuplicate = Devices.FirstOrDefault(item =>
                IsLocalSendDeviceId(item.DeviceId) && SameIp(item.IpAddress, device.IpAddress));
            if (localSendDuplicate is not null)
            {
                Devices.Remove(localSendDuplicate);
                _logger.LogDebug("IP {Ip} 已由 FileShare 设备呈现，移除重复的 LocalSend 条目 {Name}",
                    device.IpAddress, localSendDuplicate.DeviceName);
            }

            var item = new DeviceItemViewModel(device, _settingsService.Current.IsFavorite(device.DeviceId));
            if (item.IsFavorite)
            {
                Devices.Insert(0, item);
            }
            else
            {
                Devices.Add(item);
            }

            // 扫描批量入列时静默：状态文本与日志每 500ms 反复写会拖慢 UI 线程
            if (silent)
            {
                return;
            }

            StatusMessage = Loc.F("发现设备: {0}", device.DeviceName);
            _logger.LogInformation("发现设备: {Name} ({Id})", device.DeviceName, device.DeviceId);
        }

        private void OnDeviceDiscovered(DeviceInfo device)
        {
            if (device.DeviceId == _localDeviceId)
            {
                return;
            }

            // 扫描期间（含收尾的 InjectDevice 批量）不逐台 Post 到 UI 队列：
            // ScanSubnetAsync 结束时用采集器一次性入列，既避免队列洪峰，
            // 也避免迟到的事件回调覆盖「扫描完成 / 已停止」收尾文案。
            if (IsSubnetScanning)
            {
                return;
            }

            RunOnUiThread(() => AddOrUpdateDevice(device));
        }

        private void OnDeviceRemoved(string deviceId)
        {
            if (deviceId == _localDeviceId)
            {
                return;
            }

            RunOnUiThread(() =>
            {
                var existing = Devices.FirstOrDefault(item => item.DeviceId == deviceId);
                if (existing is null)
                {
                    return;
                }

                Devices.Remove(existing);
                StatusMessage = Loc.F("设备已离线: {0}", existing.DeviceName);
                _logger.LogInformation("设备已离线: {Name} ({Id})", existing.DeviceName, deviceId);

                // FileShare 条目下线，但同 IP 的 LocalSend 仍然可用时恢复显示，避免设备直接从列表消失
                var localSendPeer = _localSendPeers.Values.FirstOrDefault(peer => SameIp(peer.IpAddress, existing.IpAddress));
                if (localSendPeer is not null)
                {
                    RegisterLocalSendPeer(localSendPeer);
                }
            });
        }

        /// <summary>
        /// 重试一次失败的发送。直接移除旧失败项，发送服务会照常新建一条传输行，
        /// 因此不需要在 UI 层把新旧 TransferId 做映射。接收端保留 .part，可自动续传。
        /// </summary>
        private async void RetryTransfer(FileTransferViewModel? model)
        {
            if (model?.SourcePath is null || model.TargetDeviceId is null)
            {
                return;
            }

            if (!File.Exists(model.SourcePath))
            {
                StatusMessage = Loc.Get("找不到该文件（可能已被移动或删除）。");
                return;
            }

            if (_localSendPeers.TryGetValue(model.TargetDeviceId, out var localSendPeer) && _localSendHost is not null)
            {
                // 真正发起发送时才移除旧行：紧接着上报的 Transferring 会生成新的传输行
                RemoveTransferFromLists(model);
                StatusMessage = Loc.F("准备发送文件: {0}", model.FileName);
                try
                {
                    var localResult = await _localSendHost.SendFileAsync(localSendPeer, model.SourcePath, null, null);
                    if (!localResult.Success)
                    {
                        StatusMessage = Loc.F("发送失败: {0}", localResult.Error ?? string.Empty);
                    }
                }
                catch (Exception ex)
                {
                    StatusMessage = Loc.F("发送文件失败: {0}", ex.Message);
                    _logger.LogError(ex, "重试发送（LocalSend）失败: {Path}", model.SourcePath);
                }

                return;
            }

            var target = Devices.FirstOrDefault(item => item.DeviceId == model.TargetDeviceId)?.Device;
            target ??= _serviceManager.GetLocalDeviceInfo() is { } local && local.DeviceId == model.TargetDeviceId
                ? local
                : null;

            if (target is null)
            {
                StatusMessage = Loc.Get("设备已离线: {0}").Replace("{0}", model.TargetDeviceId);
                return;
            }

            RemoveTransferFromLists(model);
            StatusMessage = Loc.F("准备发送文件: {0}", model.FileName);
            try
            {
                var success = await _serviceManager.SendSingleAsync(model.SourcePath, target, null, null);
                if (!success)
                {
                    StatusMessage = Loc.Get("文件发送失败");
                }
            }
            catch (Exception ex)
            {
                StatusMessage = Loc.F("发送文件失败: {0}", ex.Message);
                _logger.LogError(ex, "重试发送失败: {Path}", model.SourcePath);
            }
        }
        private async void RemoveTransfer(FileTransferViewModel? model)
        {
            if (model?.TransferId == null)
            {
                return;
            }

            switch (model.Status)
            {
                case TransferStatus.Pending:
                    _serviceManager.CancelTransfer(model.TransferId);
                    StatusMessage = Loc.F("已拒绝文件: {0}", model.FileName);
                    _logger.LogInformation("已拒绝文件: {File}", model.FileName);
                    break;
                case TransferStatus.Transferring:
                    var result = await _dialogService.ShowConfirmationDialogAsync(Loc.Get("移除确认"), Loc.Get("正在传输中，确定要移除吗？"));
                    if (!result)
                    {
                        return;
                    }

                    _serviceManager.CancelTransfer(model.TransferId);
                    _logger.LogInformation("已取消文件传输: {File}", model.FileName);
                    break;
                case TransferStatus.Completed:
                case TransferStatus.Failed:
                case TransferStatus.Cancelled:
                    break;
                default:
                    break;
            }

            RemoveTransferFromLists(model);
        }

        private void RemoveTransferFromLists(FileTransferViewModel model)
        {
            TransferTasks.Remove(model);
            SentTransferTasks.Remove(model);
            ReceivedTransferTasks.Remove(model);
        }

        /// <summary>
        /// 把 LocalSend / 网页分享等外部协议的传输同步到主界面传输列表（新建或更新）。
        /// 由 <see cref="FileShare.LocalSend.IAppUiBridge.ReportTransfer"/> 调用，可能来自后台线程。
        /// </summary>
        public void ReportExternalTransfer(ExternalTransferUpdate update)
        {
            RunOnUiThread(() =>
            {
                var vm = TransferTasks.FirstOrDefault(task => task.TransferId == update.TransferId);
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
                    StatusMessage = Loc.Get("剪贴板不可用");
                    return;
                }

                StatusMessage = Loc.Get("已复制文本消息");
            }
            catch (Exception ex)
            {
                StatusMessage = Loc.F("复制失败: {0}", ex.Message);
            }
        }

        private void OnTransferRequestSendAndReceive(FileTransferInfo info)
        {
            RunOnUiThread(() =>
            {
                var transferViewModel = FileTransferViewModel.FromModel(info);
                TransferTasks.Insert(0, transferViewModel);

                // 每条传输在方向列表里也只保留一份（文本消息原先会在这里重复插入）
                var directionTasks = info.SenderId == _localDeviceId
                    ? SentTransferTasks
                    : ReceivedTransferTasks;
                if (!directionTasks.Contains(transferViewModel))
                {
                    directionTasks.Insert(0, transferViewModel);
                }

                if (info.SenderId == _localDeviceId)
                {
                    StatusMessage = Loc.F("准备发送文件: {0}", info.FileName);
                    _logger.LogInformation("准备发送文件: {File} ({Id})", info.FileName, info.TransferId);
                }
                else
                {
                    StatusMessage = Loc.F("收到文件传输请求: {0}", info.FileName);
                    _logger.LogInformation("收到文件传输请求: {File} ({Id})", info.FileName, info.TransferId);
                }
            });

            // 文本消息在协议层已免确认直接完成：显示气泡 + 接收时弹窗，不弹确认窗、不走 Quick Save
            if (info.IsMessage)
            {
                RunOnUiThread(() =>
                {
                    StatusMessage = info.Direction == TransferDirection.Send
                        ? Loc.Get("正在发送文本消息...")
                        : Loc.Get("收到文本消息");

                    if (info.Direction == TransferDirection.Receive &&
                        !string.IsNullOrEmpty(info.MessageText))
                    {
                        ShowReceivedMessageWindow(info.SenderId, info.MessageText!);
                    }
                });
                return;
            }

            // Quick Save：收藏设备发来的文件自动接收
            if (info.Direction == TransferDirection.Receive &&
                info.SenderId != _localDeviceId &&
                _settingsService.Current.AutoAcceptFromFavorites &&
                _settingsService.Current.IsFavorite(info.SenderId))
            {
                _serviceManager.HandleTransferRequest(info.TransferId, true, _settingsService.Current.SaveDirectory);
                RunOnUiThread(() => StatusMessage = Loc.F("已自动接收收藏设备的文件: {0}", info.FileName));
                _logger.LogInformation("自动接收收藏设备文件: {File} ({Id})", info.FileName, info.TransferId);
                return;
            }

            // 接收请求用模态窗口确认（P0）：任务列表里的内联按钮保留，但 60 秒窗口很容易被错过
            if (info.Direction == TransferDirection.Receive && info.SenderId != _localDeviceId)
            {
                RunOnUiThread(() => _ = ShowReceiveRequestDialogAsync(info));
            }
        }

        /// <summary>
        /// 收到原生文本消息时展示消息卡片（全文 + 复制全文），不阻塞。
        /// 与 LocalSend 路径保持一致：主窗口可见时（包括被其他窗口挡住）只弹卡片；
        /// 只有主窗口隐藏到托盘或最小化时才弹通知，点击通知才激活主窗口并弹卡片。
        /// </summary>
        private void ShowReceivedMessageWindow(string senderId, string message)
        {
            var senderName = Devices.FirstOrDefault(item => item.DeviceId == senderId)?.DeviceName
                             ?? senderId;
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
            var isBackground = IsBackgroundWindow(owner.IsVisible, owner.WindowState);
            if (!isBackground)
            {
                ActivateMainWindow();
                ShowMessageCard();
                return;
            }

            _toastService?.Show(
                Loc.Get("收到文本消息"),
                message.Length > 60 ? message[..60] + "…" : message,
                () => _uiContext.Post(_ =>
                {
                    ActivateMainWindow();
                    ShowMessageCard();
                }, null),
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
            var isBackground = IsBackgroundWindow(owner.IsVisible, owner.WindowState);
            if (isBackground)
            {
                // 托盘 / 后台：只弹通知，不自动激活主窗口；点击通知才显示主窗口 + 弹确认窗
                var name = Devices.FirstOrDefault(item => item.DeviceId == info.SenderId)?.DeviceName
                           ?? info.SenderId;
                _toastService?.Show(
                    Loc.Get("收到文件传输请求"),
                    Loc.F("{0} 想发送：{1}", name, info.FileName),
                    () =>
                    {
                        ActivateMainWindow();
                        _ = ShowReceiveRequestDialogCoreAsync(owner, info);
                    },
                    Loc.Get("点击查看（6 秒后自动关闭）"));
                return Task.CompletedTask;
            }

            // 窗口可见（哪怕被其它程序遮挡）：激活主窗口后直接弹确认窗
            ActivateMainWindow();
            return ShowReceiveRequestDialogCoreAsync(owner, info);
        }

        private async Task ShowReceiveRequestDialogCoreAsync(Avalonia.Controls.Window owner, FileTransferInfo info)
        {
            try
            {
                var senderName = Devices.FirstOrDefault(item => item.DeviceId == info.SenderId)?.DeviceName
                                 ?? info.SenderId;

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
                    _serviceManager.HandleTransferRequest(info.TransferId, choice.Accept, savePath);

                    StatusMessage = choice.Accept
                        ? Loc.F("已接受文件: {0}", info.FileName)
                        : Loc.F("已拒绝文件: {0}", info.FileName);
                    return;
                }

                // X 关闭 / 结果缺失：立即按拒绝回传，不等传输服务超时
                _serviceManager.HandleTransferRequest(info.TransferId, false);
                StatusMessage = Loc.F("已拒绝文件: {0}", info.FileName);
                _logger.LogInformation("确认窗未给出选择，按拒绝处理: {Id}", info.TransferId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "显示接收确认窗口失败，回退为内联确认");
            }
        }

        private void OnLocalSendPeerDiscovered(LocalSendPeer peer)
        {
            RunOnUiThread(() => RegisterLocalSendPeer(peer));
        }

        /// <summary>LocalSend 设备长时间不再宣告，从设备列表移除。</summary>
        private void OnLocalSendPeerLost(string deviceId)
        {
            RunOnUiThread(() =>
            {
                _localSendPeers.Remove(deviceId);
                var item = Devices.FirstOrDefault(d => d.DeviceId == deviceId);
                if (item is not null)
                {
                    Devices.Remove(item);
                    _logger.LogInformation("LocalSend 设备已离线: {DeviceId}", deviceId);
                }
            });
        }

        /// <summary>把 LocalSend 设备并入设备列表（已存在则忽略）。</summary>
        private void RegisterLocalSendPeer(LocalSendPeer peer)
        {
            _localSendPeers[peer.DeviceId] = peer;

            if (Devices.Any(item => item.DeviceId == peer.DeviceId))
            {
                return;
            }

            // 同一台机器通常同时开着 FileShare 与 LocalSend 端口：
            // 已有同 IP 的 FileShare 条目时，保留信息更完整的 FileShare 设备，跳过 LocalSend 条目。
            if (Devices.Any(item => !IsLocalSendDeviceId(item.DeviceId) && SameIp(item.IpAddress, peer.IpAddress)))
            {
                _logger.LogDebug("IP {Ip} 已由 FileShare 设备呈现，跳过 LocalSend 设备 {Alias}", peer.IpAddress, peer.Alias);
                return;
            }

            var device = new DeviceInfo
            {
                DeviceId = peer.DeviceId,
                DeviceName = peer.Alias,
                IpAddress = peer.IpAddress,
                Port = peer.Port,
                DeviceType = peer.DeviceType switch
                {
                    global::LocalSend.Core.Model.DeviceType.Mobile => DeviceType.Mobile,
                    global::LocalSend.Core.Model.DeviceType.Web => DeviceType.Desktop,
                    _ => DeviceType.Desktop
                },
                SupportsTls = peer.Protocol == ProtocolTypeV2.Https
            };

            Devices.Add(new DeviceItemViewModel(device, isFavorite: _settingsService.Current.IsFavorite(peer.DeviceId), isLocalSend: true));
            _logger.LogInformation("已把 LocalSend 设备加入列表: {Name} ({Ip}:{Port}, 类型={Type})", peer.Alias, peer.IpAddress, peer.Port, device.DeviceType);
        }

        /// <summary>LocalSend 设备 ID 以固定前缀区分于 FileShare 协议设备。</summary>
        private static bool IsLocalSendDeviceId(string deviceId) =>
            deviceId.StartsWith("localsend:", StringComparison.Ordinal);

        /// <summary>比较两个设备 IP 是否相同（用于同一设备双协议去重）。</summary>
        private static bool SameIp(string? a, string? b) =>
            !string.IsNullOrWhiteSpace(a) && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        /// <summary>当前选中的设备是否是 LocalSend 设备。</summary>
        private LocalSendPeer? SelectedLocalSendPeer =>
            SelectedItem is { IsLocalSend: true } item && _localSendPeers.TryGetValue(item.DeviceId, out var peer)
                ? peer
                : null;

        /// <summary>按设备类型选择发送实现（LocalSend 走 HTTP，自有协议走 TCP）。</summary>
        private async Task<bool> SendSingleToTargetAsync(
            string filePath,
            string? relativePath,
            TransferQueueControl? queue,
            Action<ulong, ulong>? progress)
        {
            var peer = SelectedLocalSendPeer;
            if (peer is not null && _localSendHost is not null)
            {
                var result = await _localSendHost
                    .SendFileAsync(peer, filePath, relativePath, progress, queue?.Token ?? CancellationToken.None)
                    .ConfigureAwait(true);

                if (!result.Success && !string.IsNullOrEmpty(result.Error))
                {
                    StatusMessage = Loc.F("发送失败: {0}", result.Error!);
                }

                return result.Success;
            }

            var target = SelectedDevice;
            if (target is null)
            {
                return false;
            }

            return await _serviceManager.SendSingleAsync(filePath, target, relativePath, queue).ConfigureAwait(true);
        }

        /// <summary>
        /// 语言切换后立即生效：重算依赖 Loc 的属性，并重建当前视图（{loc:Tr} 在视图加载时求值）。
        /// </summary>
        private void OnLanguageChanged()
        {
            RunOnUiThread(() =>
            {
                foreach (var device in Devices)
                {
                    device.RefreshDisplay();
                }

                foreach (var task in TransferTasks)
                {
                    task.RefreshLocalization();
                }

                OnPropertyChanged(nameof(WindowTitle));
                OnPropertyChanged(nameof(DeviceCountText));
                OnPropertyChanged(nameof(QueueCountText));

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
            RunOnUiThread(() =>
            {
                foreach (var item in Devices)
                {
                    var isFavorite = _settingsService.Current.IsFavorite(item.DeviceId);
                    if (item.IsFavorite != isFavorite)
                    {
                        item.IsFavorite = isFavorite;
                    }
                }

                // 收藏设备置顶（Move 而不是清空重建，避免丢失 ListBox 选中项）
                var insertAt = 0;
                foreach (var favorite in Devices.Where(device => device.IsFavorite).ToList())
                {
                    var index = Devices.IndexOf(favorite);
                    if (index > insertAt)
                    {
                        Devices.Move(index, insertAt);
                    }

                    insertAt++;
                }
            });
        }
        /// <summary>把主窗口唤到前台（通知卡片点击、托盘恢复共用）。</summary>
        private void ActivateMainWindow()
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
            RunOnUiThread(() =>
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

            RunOnUiThread(() =>
            {
                StatusMessage = Loc.Get("安全警告：设备证书指纹与记录不一致，连接已拒绝");
                _ = _dialogService.ShowInfomationDialogAsync(
                    Loc.Get("安全警告"),
                    Loc.F("设备 {0} 的证书指纹与之前记录的不一致，可能存在中间人攻击，连接已被拒绝。\n\n", peerId) +
                    Loc.F("已记录：{0}\n", ShortenFingerprint(knownFingerprint)) +
                    Loc.F("本次：  {0}\n\n", ShortenFingerprint(presentedFingerprint)) +
                    Loc.Get("如果确认对方重装过系统/重新生成了证书，可在「设置 → 信任设备」中清除该设备的记录后重试。"));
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

        private void OnTransferProgressUpdated(FileTransferInfo updatedInfo)
        {
            RunOnUiThread(() =>
            {
                var viewModel = TransferTasks.FirstOrDefault(task => task.TransferId == updatedInfo.TransferId);
                if (viewModel is null)
                {
                    return;
                }

                viewModel.Status = updatedInfo.Status;
                viewModel.FileSize = updatedInfo.FileSize;
                viewModel.TransferredSize = updatedInfo.TransferredSize;
                viewModel.ProgressPercentage = updatedInfo.ProgressPercentage;
                viewModel.SpeedBytesPerSecond = updatedInfo.TransferRateBytesPerSec;

                StatusMessage = Loc.F("正在传输: {0} ({1:F1}%)", updatedInfo.FileName, updatedInfo.ProgressPercentage);
            });
        }

        private void OnTransferCompleted(FileTransferInfo updatedInfo, string? errorMessage)
        {
            RunOnUiThread(() =>
            {
                var viewModel = TransferTasks.FirstOrDefault(task => task.TransferId == updatedInfo.TransferId);
                if (viewModel is not null)
                {
                    viewModel.Status = updatedInfo.Status;
                    viewModel.FileSize = updatedInfo.FileSize;
                    viewModel.TransferredSize = updatedInfo.TransferredSize;
                    viewModel.ProgressPercentage = updatedInfo.ProgressPercentage;
                    viewModel.SpeedBytesPerSecond = 0;
                }

                switch (updatedInfo.Status)
                {
                    case TransferStatus.Completed:
                        StatusMessage = Loc.F("文件传输完成: {0}", updatedInfo.FileName);
                        // 文本消息已有自己的「收到文本消息」通知（托盘时点击它才会弹消息卡片）。
                        // 这里再弹一条「传输完成」会覆盖单例 toast，导致点击后只有主窗口、没有消息弹窗。
                        if (ShouldShowCompletionToast(updatedInfo.IsMessage,
                                _appLifetime?.MainWindow is { IsActive: false }))
                        {
                            _toastService?.Show(Loc.Get("传输完成"), updatedInfo.FileName, ActivateMainWindow,
                                Loc.Get("点击查看（6 秒后自动关闭）"));
                        }
                        _logger.LogInformation("文件传输完成: {File} ({Id})", updatedInfo.FileName, updatedInfo.TransferId);
                        break;
                    case TransferStatus.Failed:
                        StatusMessage = Loc.F("文件传输失败: {0}", errorMessage ?? string.Empty);
                        _logger.LogError("文件传输失败: {File} ({Id}), {Error}", updatedInfo.FileName, updatedInfo.TransferId, errorMessage);
                        break;
                    case TransferStatus.Cancelled:
                        StatusMessage = Loc.F("文件传输取消: {0}", errorMessage ?? string.Empty);
                        _logger.LogInformation("文件传输取消: {File} ({Id}), {Error}", updatedInfo.FileName, updatedInfo.TransferId, errorMessage);
                        break;
                    default:
                        StatusMessage = errorMessage ?? string.Empty;
                        break;
                }
            });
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

        /// <summary>
        /// 把操作投递到 UI 线程执行（异步，不阻塞调用线程）。
        /// <para>
        /// 用 Post 而不是 Send：Send 会让后台线程阻塞等待，且让 UI 线程「带外」插队执行，
        /// 事件频繁时（扫描 / 传输进度 / 设备上下线）会打断输入与渲染，表现为拖动窗口卡顿。
        /// 回调里的异常在 UI 线程上发生，需要单独捕获，外层 try/catch 覆盖不到。
        /// </para>
        /// </summary>
        private void RunOnUiThread(Action action)
        {
            if (SynchronizationContext.Current == _uiContext)
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "在 UI 线程执行操作失败");
                }

                return;
            }

            _uiContext.Post(_ =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "在 UI 线程执行操作失败");
                }
            }, null);
        }

        public void Dispose()
        {
            // 显式退订（弱引用之外的双保险：让处理器立即停止、也可被 GC 回收）
            _messenger.Unregister<ExternalTransferUpdate>(this);

            _serviceManager.OnDeviceDiscovered -= OnDeviceDiscovered;
            _serviceManager.OnDeviceRemoved -= OnDeviceRemoved;
            _serviceManager.OnTransferRequestSendAndReceive -= OnTransferRequestSendAndReceive;
            _serviceManager.OnTransferProgressUpdated -= OnTransferProgressUpdated;
            _serviceManager.OnTransferCompleted -= OnTransferCompleted;
            _settingsService.Changed -= OnSettingsChanged;
            Loc.LanguageChanged -= OnLanguageChanged;
            _localSendHost?.PeerDiscovered -= OnLocalSendPeerDiscovered;
            _localSendHost?.PeerLost -= OnLocalSendPeerLost;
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

        public void InitializeFromApplication(Application application) { }      

        public int ReloadThemes() => 0;
    }
}
