using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using FileShare.Presentation.Helpers;
using FileShare.Presentation.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileShare.Core.Models;
using FileShare.Core.Network;
using FileShare.Core.Network.Discovery;
using FileShare.Core.Services;
using FileShare.LocalSend;
using FileShare.Presentation;
using Microsoft.Extensions.Logging;
using Shyd.Prism.Localization;
using FileShare.Presentation.Abstractions;
using FileShare.Presentation.LocalSend;
using Shyd.Prism.Mvvm;

namespace FileShare.Presentation.ViewModels;

/// <summary>
/// 设备列表子视图模型：局域网发现、手动 IP 直连、网段扫描、收藏与 LocalSend 设备并入。
/// </summary>
public abstract partial class DeviceListViewModelBase<TItem> : ViewModelBase, IDeviceListContext
    where TItem : DeviceItemViewModelBase
{
    private readonly IFileShareServiceManager _serviceManager;
    private readonly IAppSettingsService _settingsService;
    private readonly ILocalSendInteropHost? _localSendHost;
    private readonly IShellStatusContext _shell;

    /// <summary>UI 线程调度器。</summary>
    protected UiThreadDispatcher UiDispatcher { get; }
    private readonly ILogger _logger;
    private readonly string _localDeviceId;

    /// <summary>已发现的 LocalSend 设备（与自有协议设备共用列表）。</summary>
    private readonly LocalSendPeerRegistry _localSendPeers = new();

    private CancellationTokenSource? _scanCts;
    private SubnetScanProgressCollector? _scanCollector;
    private IUiTimer? _scanProgressTimer;

    [ObservableProperty]
    public partial bool IsScanning { get; set; }

    [ObservableProperty]
    public partial bool IsRefreshing { get; set; }

    [ObservableProperty]
    public partial bool IsSubnetScanning { get; set; }

    [ObservableProperty]
    public partial bool IsConnecting { get; set; }

    [ObservableProperty]
    public partial double SubnetScanProgress { get; set; }

    /// <summary>扫描进度（0~1，便于直接绑定各端 ProgressBar）。</summary>
    public double SubnetScanProgress01 => SubnetScanProgress / 100d;

    partial void OnSubnetScanProgressChanged(double value) => OnPropertyChanged(nameof(SubnetScanProgress01));

    [ObservableProperty]
    public partial string SubnetCidr { get; set; } = "192.168.1.0/24";

    [ObservableProperty]
    public partial string ManualAddress { get; set; } = string.Empty;

    /// <summary>「连接」按钮使能（未在连接中）。</summary>
    public bool IsNotConnecting => !IsConnecting;

    /// <summary>「扫描」按钮可见性（未在扫描中）。</summary>
    public bool IsNotSubnetScanning => !IsSubnetScanning;

    partial void OnIsConnectingChanged(bool value) => OnPropertyChanged(nameof(IsNotConnecting));

    partial void OnIsSubnetScanningChanged(bool value) => OnPropertyChanged(nameof(IsNotSubnetScanning));

    private TItem? _selectedItem;

    public TItem? SelectedItem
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
                item = CreateDeviceItem(value, _settingsService.Current.IsFavorite(value.DeviceId));
                Devices.Add(item);
            }

            SelectedItem = item;
        }
    }

    public bool IsDeviceSelected => SelectedDevice is not null;

    /// <summary>设备列表是否非空（空状态提示用）。</summary>
    public bool HasDevices => Devices.Count > 0;

    /// <summary>设备数量文本。</summary>
    public virtual string DeviceCountText => Loc.F("{0} 台设备", Devices.Count);

    public ObservableCollection<TItem> Devices { get; }

    public ICommand RefreshDevicesCommand { get; }
    public ICommand ConnectByAddressCommand { get; }
    public ICommand ScanSubnetCommand { get; }
    public ICommand CancelSubnetScanCommand { get; }
    public ICommand ToggleFavoriteCommand { get; }

    protected DeviceListViewModelBase(
        IFileShareServiceManager serviceManager,
        IAppSettingsService settingsService,
        ILocalSendInteropHost? localSendHost,
        IShellStatusContext shell,
        UiThreadDispatcher uiDispatcher,
        string localDeviceId,
        ILogger logger)
    {
        _serviceManager = serviceManager;
        _settingsService = settingsService;
        _localSendHost = localSendHost;
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        UiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));
        _logger = logger;
        _localDeviceId = localDeviceId;

        Devices = new ObservableCollection<TItem>();
        Devices.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(DeviceCountText));
            OnPropertyChanged(nameof(HasDevices));
        };

        if (_localSendHost is not null)
        {
            _localSendHost.PeerDiscovered += OnLocalSendPeerDiscovered;
            _localSendHost.PeerLost += OnLocalSendPeerLost;
            foreach (var peer in _localSendHost.Peers ?? Enumerable.Empty<LocalSendPeer>())
            {
                RegisterLocalSendPeer(peer);
            }
        }

        // 默认填入本机所在网段，用户直接点「扫描」即可
        SubnetCidr = LocalNetworkHelper.GetSuggestedCidr() ?? "192.168.1.0/24";

        _serviceManager.OnDeviceDiscovered += OnDeviceDiscovered;
        _serviceManager.OnDeviceRemoved += OnDeviceRemoved;

        RefreshDevicesCommand = new AsyncRelayCommand(async () => await RefreshDevicesAsync());
        ConnectByAddressCommand = new AsyncRelayCommand(async () => await ConnectByAddressAsync());
        ScanSubnetCommand = new AsyncRelayCommand(ScanSubnetAsync);
        CancelSubnetScanCommand = new RelayCommand(CancelSubnetScan);
        ToggleFavoriteCommand = new RelayCommand<TItem>(ToggleFavorite);
    }

    private async Task RefreshDevicesAsync()
    {
        if (IsScanning)
        {
            IsRefreshing = false;
            return;
        }

        try
        {
            IsScanning = true;
            IsRefreshing = true;
            _shell.StatusMessage = Loc.Get("正在扫描设备...");

            // 后台期间过期清理可能被系统挂起：刷新时由发现服务与 LocalSend 对端快照补清
            await RefreshAndWaitForDiscoverySettleAsync().ConfigureAwait(true);
            ReconcileDevicesAfterRefresh();

            _shell.StatusMessage = Loc.F("扫描完成，当前在线 {0} 台设备", Devices.Count);
        }
        catch (Exception ex)
        {
            _shell.StatusMessage = Loc.F("扫描设备失败: {0}", ex.Message);
            _logger.LogError(ex, "扫描设备失败");
        }
        finally
        {
            IsScanning = false;
            IsRefreshing = false;
        }
    }

    /// <summary>
    /// 发出查询后等待响应收敛：每收到一台新设备就重新计时，安静窗口内无新设备即提前结束；
    /// 最长不超过 2 秒（旧实现无条件固定等待 2 秒，响应快时也要空等）。
    /// </summary>
    private async Task RefreshAndWaitForDiscoverySettleAsync()
    {
        const int QuietWindowMs = 500;
        const int MaxWaitMs = 2000;

        using var signal = new SemaphoreSlim(0);
        void OnDiscovered(DeviceInfo _)
        {
            // 信号量只用于唤醒等待，不限制计数上限
            try
            {
                signal.Release();
            }
            catch (ObjectDisposedException)
            {
                // 本轮刷新已结束并释放信号量（事件回调晚到）
            }
        }

        _serviceManager.OnDeviceDiscovered += OnDiscovered;
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await _serviceManager.RefreshDevicesAsync().ConfigureAwait(true);

            while (stopwatch.ElapsedMilliseconds < MaxWaitMs)
            {
                var remaining = (int)Math.Max(0, MaxWaitMs - stopwatch.ElapsedMilliseconds);
                var wait = Math.Min(QuietWindowMs, remaining);
                if (wait <= 0)
                {
                    break;
                }

                if (!await signal.WaitAsync(wait).ConfigureAwait(true))
                {
                    // 安静窗口内没有新设备到达，认为本轮响应结束
                    break;
                }
            }
        }
        finally
        {
            _serviceManager.OnDeviceDiscovered -= OnDiscovered;
        }
    }

    /// <summary>
    /// 刷新结束后按发现服务与 LocalSend 对端的在线快照校对界面列表：
    /// 后台期间 OnDeviceRemoved / PeerLost 事件可能未能及时处理，导致离线设备残留在界面中。
    /// </summary>
    private void ReconcileDevicesAfterRefresh()
    {
        var activeFileShare = _serviceManager.GetDiscoveredDevices();
        var activeLocalSend = _localSendHost?.Peers;

        if (activeLocalSend is not null)
        {
            foreach (var peer in _localSendPeers.Snapshot())
            {
                if (!activeLocalSend.Any(p => p.DeviceId == peer.DeviceId))
                {
                    _localSendPeers.Remove(peer.DeviceId);
                }
            }
        }

        foreach (var item in Devices.ToList())
        {
            var stillOnline = item.IsLocalSend
                ? activeLocalSend is null || activeLocalSend.Any(p => p.DeviceId == item.DeviceId)
                : activeFileShare is null || activeFileShare.Any(d => d.DeviceId == item.DeviceId);

            if (stillOnline)
            {
                continue;
            }

            Devices.Remove(item);
            if (SelectedItem?.DeviceId == item.DeviceId)
            {
                SelectedItem = null;
            }

            _logger.LogInformation("刷新后移除离线设备: {Name} ({Id})", item.DeviceName, item.DeviceId);
        }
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
            _shell.StatusMessage = Loc.Get("请输入设备 IP 地址，例如 192.168.1.20 或 192.168.1.20:5330");
            return;
        }

        if (!DeviceAddress.TryParse(input, _settingsService.Current.TransferPort, out _, out var error))
        {
            _shell.StatusMessage = error ?? Loc.Get("地址格式不正确");
            return;
        }

        IsConnecting = true;
        _shell.StatusMessage = Loc.F("正在连接 {0} ...", input);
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
                    _shell.StatusMessage = Loc.F("已连接 {0} ({1}:{2})", probed.Alias, probed.IpAddress, probed.Port);
                    ManualAddress = string.Empty;
                    return;
                }

                _shell.StatusMessage = Loc.F("无法连接 {0}，请确认对端已启动、端口开放且网络可达", input);
                _logger.LogWarning("手动连接失败: {Address}", input);
                return;
            }

            AddOrUpdateDevice(device);
            SelectedDevice = device;
            _shell.StatusMessage = Loc.F("已连接 {0} ({1}:{2})", device.DeviceName, device.IpAddress, device.Port);
            ManualAddress = string.Empty;
        }
        catch (Exception ex)
        {
            _shell.StatusMessage = Loc.F("连接失败: {0}", ex.Message);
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
    private Task<LocalSendPeer?> TryProbeLocalSendAsync(string input) =>
        LocalSendProbe.TryProbeAsync(_localSendHost, input, LocalSendDefaults.DefaultPort, _logger);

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
            _shell.StatusMessage = error ?? Loc.Get("网段格式不正确");
            return;
        }

        IsSubnetScanning = true;
        SubnetScanProgress = 0;
        _shell.StatusMessage = Loc.Get("正在扫描网段…");
        _scanCts = new CancellationTokenSource();

        // 扫描期间对 UI 线程「零跨线程投递」：后台只把结果聚合进采集器，结束时一次性入列。
        // Windows 手动拖动窗口会进入 modal move loop，线程池 Timer + Post 会和输入/渲染
        // 争用 UI 线程。进度条与「当前扫描 IP」都由 UI 线程自己的 DispatcherTimer
        // 以 Background 优先级低频直读采集器快照：不排队自定义消息、不逐条刷新，
        // 拖动/输入优先，进度与 IP 仍可见。
        var collector = new SubnetScanProgressCollector();
        _scanCollector = collector;
        _scanProgressTimer = CreateUiTimer();
        // 共享 socket 批量探测下 /24 只需约 0.7 秒，1 秒间隔会让 IP 显示来不及出现；
        // 300ms 是低频折中（大网段约 4 秒 → 十余次），且是 UI 线程自己的定时器，
        // 不是线程池 Timer + Post，拖动/输入始终优先。
        _scanProgressTimer.Interval = TimeSpan.FromMilliseconds(300);
        _scanProgressTimer.Tick += () =>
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
            if (!string.Equals(_shell.StatusMessage, text, StringComparison.Ordinal))
            {
                _shell.StatusMessage = text;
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
            _shell.StatusMessage = scanToken.IsCancellationRequested
                ? Loc.Get("已停止扫描")
                : Loc.F("扫描完成，网段 {0} 内发现 {1} 台设备", SubnetCidr, scannedDevices.Count);
        }
        catch (OperationCanceledException)
        {
            _shell.StatusMessage = Loc.Get("已停止扫描");
        }
        catch (Exception ex)
        {
            _shell.StatusMessage = Loc.F("扫描失败: {0}", ex.Message);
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
        _shell.StatusMessage = Loc.Get("正在停止扫描…");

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

    private void ToggleFavorite(TItem? item)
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

        _shell.StatusMessage = isFavorite
            ? Loc.F("已收藏 {0}；在设置中开启「自动接收收藏设备」后可免确认接收", item.DeviceName)
            : Loc.F("已取消收藏 {0}", item.DeviceName);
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

        var item = CreateDeviceItem(device, _settingsService.Current.IsFavorite(device.DeviceId));
        if (item.IsFavorite)
        {
            Devices.Insert(0, item);
        }
        else
        {
            Devices.Add(item);
        }

        OnDeviceAdded(device);

        // 扫描批量入列时静默：状态文本与日志每 500ms 反复写会拖慢 UI 线程
        if (silent)
        {
            return;
        }

        _shell.StatusMessage = Loc.F("发现设备: {0}", device.DeviceName);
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

        UiDispatcher.Run(() => AddOrUpdateDevice(device));
    }

    private void OnDeviceRemoved(string deviceId)
    {
        if (deviceId == _localDeviceId)
        {
            return;
        }

        UiDispatcher.Run(() =>
        {
            var existing = Devices.FirstOrDefault(item => item.DeviceId == deviceId);
            if (existing is null)
            {
                return;
            }

            Devices.Remove(existing);
            _shell.StatusMessage = Loc.F("设备已离线: {0}", existing.DeviceName);
            _logger.LogInformation("设备已离线: {Name} ({Id})", existing.DeviceName, deviceId);

            // FileShare 条目下线，但同 IP 的 LocalSend 仍然可用时恢复显示，避免设备直接从列表消失
            var localSendPeer = _localSendPeers.FindByIp(existing.IpAddress);
            if (localSendPeer is not null)
            {
                RegisterLocalSendPeer(localSendPeer);
            }
        });
    }

    private void OnLocalSendPeerDiscovered(LocalSendPeer peer)
    {
        UiDispatcher.Run(() => RegisterLocalSendPeer(peer));
    }

    /// <summary>LocalSend 设备长时间不再宣告，从设备列表移除。</summary>
    private void OnLocalSendPeerLost(string deviceId)
    {
        UiDispatcher.Run(() =>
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

    /// <summary>把 LocalSend 设备并入设备列表（已存在则忽略）。调用方需保证在 UI 线程上执行。</summary>
    protected void RegisterLocalSendPeer(LocalSendPeer peer)
    {
        _localSendPeers.Set(peer);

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

        var device = LocalSendDeviceMapper.ToDeviceInfo(peer, LocalSendAliasFallback);

        Devices.Add(CreateDeviceItem(device, _settingsService.Current.IsFavorite(peer.DeviceId), isLocalSend: true));
        _logger.LogInformation("已把 LocalSend 设备加入列表: {Name} ({Ip}:{Port}, 类型={Type})", peer.Alias, peer.IpAddress, peer.Port, device.DeviceType);
    }

    /// <summary>LocalSend 设备 ID 以固定前缀区分于 FileShare 协议设备。</summary>
    private static bool IsLocalSendDeviceId(string deviceId) => LocalSendDeviceMapper.IsLocalSendDeviceId(deviceId);

    /// <summary>比较两个设备 IP 是否相同（用于同一设备双协议去重）。</summary>
    private static bool SameIp(string? a, string? b) => LocalSendDeviceMapper.SameIp(a, b);

    /// <summary>当前选中的设备是否是 LocalSend 设备。</summary>
    public LocalSendPeer? SelectedLocalSendPeer =>
        SelectedItem is { IsLocalSend: true } item ? _localSendPeers.Get(item.DeviceId) : null;

    /// <summary>按 DeviceId 查找已发现的设备（重试发送时定位目标）。</summary>
    public DeviceInfo? FindDevice(string deviceId) =>
        Devices.FirstOrDefault(item => item.DeviceId == deviceId)?.Device;

    /// <summary>按 DeviceId 取设备显示名（列表里找不到时用对端请求里声明的名称，再回退为 ID）。</summary>
    public string GetDeviceName(string deviceId, string? declaredName = null) =>
        Devices.FirstOrDefault(item => item.DeviceId == deviceId)?.DeviceName
        ?? (string.IsNullOrWhiteSpace(declaredName) ? deviceId : declaredName!);

    /// <summary>按 DeviceId 取 LocalSend 设备信息（重试发送时走 HTTP v2）。</summary>
    public bool TryGetLocalSendPeer(string deviceId, out LocalSendPeer peer)
    {
        var found = _localSendPeers.Get(deviceId);
        peer = found!;
        return found is not null;
    }

    /// <summary>语言切换后刷新每台设备的显示文本。</summary>
    public void RefreshLocalization()
    {
        foreach (var device in Devices)
        {
            device.RefreshDisplay();
        }

        OnPropertyChanged(nameof(DeviceCountText));
    }

    /// <summary>
    /// 设置变化时刷新设备列表中的收藏状态：
    /// 这样在「接收请求」弹窗里勾选「以后自动接收」，列表里的 ★ 会立即同步（并置顶）。
    /// </summary>
    public void RefreshFavoriteStates()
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
    }

    protected abstract TItem CreateDeviceItem(DeviceInfo device, bool isFavorite = false, bool isLocalSend = false);

    protected abstract IUiTimer CreateUiTimer();

    /// <summary>LocalSend 对端别名为空时的兜底显示名；默认保留空别名，移动端可覆盖为本地化文案。</summary>
    protected virtual string LocalSendAliasFallback => string.Empty;

    /// <summary>新发现自有协议设备后的钩子（移动端用于补探 LocalSend 端口）。</summary>
    protected virtual void OnDeviceAdded(DeviceInfo device)
    {
    }

    DeviceItemViewModelBase? IDeviceListContext.SelectedItem
    {
        get => SelectedItem;
        set => SelectedItem = value as TItem;
    }

    IReadOnlyList<DeviceItemViewModelBase> IDeviceListContext.Devices => Devices;

    public void Dispose()
    {
        _serviceManager.OnDeviceDiscovered -= OnDeviceDiscovered;
        _serviceManager.OnDeviceRemoved -= OnDeviceRemoved;
        _localSendHost?.PeerDiscovered -= OnLocalSendPeerDiscovered;
        _localSendHost?.PeerLost -= OnLocalSendPeerLost;
        _scanProgressTimer?.Stop();
        _scanProgressTimer = null;
        _scanCts?.Dispose();
        _scanCts = null;
    }
}


