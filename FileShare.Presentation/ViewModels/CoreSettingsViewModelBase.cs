using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileShare.Core.Models;
using FileShare.Core.Services;
using FileShare.LocalSend;
using FileShare.Presentation.Models;
using FileShare.Presentation.Services;
using Shyd.Prism.Localization;
using Shyd.Prism.Mvvm;

namespace FileShare.Presentation.ViewModels;

/// <summary>
/// 设置页的跨三端核心基类（桌面 Avalonia / MewUI / 移动端共用）：
/// 承载设备名、加密、保存目录、同名策略、发现方式、并行传输数、LocalSend 互通等公共设置的
/// 读取、校验与保存，以及清除信任记录的公共命令。
/// <para>
/// 平台专属能力通过 <c>protected virtual</c> 钩子留给派生类按需覆盖：
/// 例如是否支持自定义保存目录（Android 固定归类到公共目录）、清除信任记录前的确认文案、
/// 清除后的界面刷新等；移动端不依赖桌面专属的端口 / 网页分享 / 托盘 / 网段过滤等类型。
/// </para>
/// </summary>
public abstract partial class CoreSettingsViewModelBase : ViewModelBase
{
    private readonly IAppSettingsService _settingsService;
    private readonly IFileShareServiceManager _serviceManager;
    private readonly ILocalSendInteropHost? _localSendHost;
    private readonly IMessageBoxService? _messageBoxService;

    [ObservableProperty]
    public partial string DeviceName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool TlsEnabled { get; set; }

    [ObservableProperty]
    public partial string SaveDirectory { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool OverwriteExisting { get; set; }

    /// <summary>自动接收「收藏设备」发来的文件（Quick Save）。</summary>
    [ObservableProperty]
    public partial bool AutoAcceptFromFavorites { get; set; }

    [ObservableProperty]
    public partial DeviceTypeOption? SelectedDeviceType { get; set; }

    [ObservableProperty]
    public partial bool EnableMdns { get; set; }

    [ObservableProperty]
    public partial bool EnableMulticast { get; set; }

    [ObservableProperty]
    public partial bool EnableBroadcast { get; set; }

    [ObservableProperty]
    public partial string ParallelTransfersText { get; set; } = "1";

    [ObservableProperty]
    public partial bool LocalSendEnabled { get; set; }

    [ObservableProperty]
    public partial string LocalSendPortText { get; set; } = "53317";

    [ObservableProperty]
    public partial string LocalSendPinText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string LocalSendEndpointText { get; set; } = Loc.Get("（未启用）");

    [ObservableProperty]
    public partial string TrustedDeviceCountText { get; set; } = Loc.Get("未启用加密");

    /// <summary>可选设备类型。</summary>
    public IReadOnlyList<DeviceTypeOption> DeviceTypeOptions { get; } = new[]
    {
        new DeviceTypeOption(DeviceType.Desktop, Loc.Get("桌面电脑 / 笔记本")),
        new DeviceTypeOption(DeviceType.Mobile, Loc.Get("手机")),
        new DeviceTypeOption(DeviceType.Tablet, Loc.Get("平板"))
    };

    /// <summary>清除全部信任记录（各端确认文案与清空后的反馈由虚钩子定制）。</summary>
    public ICommand ClearTrustedDevicesCommand { get; }

    /// <summary>刷新信任设备数量。</summary>
    public ICommand RefreshTrustedDevicesCommand { get; }

    protected IAppSettingsService SettingsService => _settingsService;

    protected IFileShareServiceManager ServiceManager => _serviceManager;

    protected ILocalSendInteropHost? LocalSendHost => _localSendHost;

    /// <summary>是否允许用户自定义保存目录；Android 端覆盖为 false，接收时固定按类型归类到公共目录。</summary>
    protected virtual bool SupportsCustomSaveDirectory => true;

    protected CoreSettingsViewModelBase(
        IAppSettingsService settingsService,
        IFileShareServiceManager serviceManager,
        ILocalSendInteropHost? localSendHost = null,
        IMessageBoxService? messageBoxService = null)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _serviceManager = serviceManager ?? throw new ArgumentNullException(nameof(serviceManager));
        _localSendHost = localSendHost;
        _messageBoxService = messageBoxService;

        ClearTrustedDevicesCommand = new AsyncRelayCommand(ClearTrustedDevicesAsync);
        RefreshTrustedDevicesCommand = new RelayCommand(RefreshTrustedDevices);
    }

    partial void OnSaveDirectoryChanged(string value) => OnSaveDirectoryChangedCore(value);

    /// <summary>保存目录变化后的平台钩子（移动端用来刷新“按类型自动归类”展示文案）。</summary>
    protected virtual void OnSaveDirectoryChangedCore(string value)
    {
    }

    partial void OnOverwriteExistingChanged(bool value) => OnOverwriteExistingChangedCore(value);

    /// <summary>同名覆盖开关变化后的平台钩子（移动端 Picker 用索引绑定，需要同步通知）。</summary>
    protected virtual void OnOverwriteExistingChangedCore(bool value)
    {
    }

    /// <summary>把公共设置从当前 <see cref="AppSettings"/> 读入可绑定属性。</summary>
    protected void LoadCoreSettings()
    {
        var settings = _settingsService.Current;
        DeviceName = settings.DeviceName;
        TlsEnabled = settings.TlsEnabled;
        SaveDirectory = SupportsCustomSaveDirectory ? settings.SaveDirectory ?? string.Empty : string.Empty;
        OverwriteExisting = settings.ConflictPolicy == FileNameConflictPolicy.Overwrite;
        AutoAcceptFromFavorites = settings.AutoAcceptFromFavorites;
        SelectedDeviceType = FindOption(settings.DeviceType);
        EnableMdns = settings.EnableMdns;
        EnableMulticast = settings.EnableMulticast;
        EnableBroadcast = settings.EnableBroadcast;
        ParallelTransfersText = settings.ParallelTransfers.ToString();
        LocalSendEnabled = settings.LocalSendEnabled;
        LocalSendPortText = settings.LocalSendPort.ToString();
        LocalSendPinText = settings.LocalSendPin;
        RefreshLocalSendStatus();
    }

    private DeviceTypeOption FindOption(DeviceType deviceType)
    {
        foreach (var option in DeviceTypeOptions)
        {
            if (option.Value == deviceType)
            {
                return option;
            }
        }

        return DeviceTypeOptions[0];
    }

    /// <summary>按 LocalSend 互通宿主当前状态刷新本机端点文案。</summary>
    protected void RefreshLocalSendStatus()
    {
        LocalSendEndpointText = LocalSendHost is { IsRunning: true, Endpoint: { } endpoint }
            ? endpoint
            : Loc.Get("（未启用）");
    }

    /// <summary>刷新信任设备数量文案。</summary>
    protected void RefreshTrustedDevices()
    {
        try
        {
            var count = ServiceManager.GetTrustedDevices().Count;
            TrustedDeviceCountText = count == 0 ? Loc.Get("暂无信任记录") : Loc.F("已信任 {0} 台设备", count);
        }
        catch (Exception)
        {
            TrustedDeviceCountText = Loc.Get("读取失败");
        }
    }

    protected string? ValidateDeviceName() =>
        string.IsNullOrWhiteSpace(DeviceName) ? Loc.Get("设备名称不能为空") : null;

    protected string? ValidateParallelTransfers(out int parallelism)
    {
        if (!int.TryParse(ParallelTransfersText?.Trim(), out parallelism) || parallelism is < 1 or > 4)
        {
            parallelism = 1;
            return Loc.Get("并发发送数必须是 1~4 之间的整数");
        }

        return null;
    }

    protected string? ValidateLocalSendPort(out int localSendPort)
    {
        if (!int.TryParse(LocalSendPortText?.Trim(), out localSendPort) || localSendPort is < 1024 or > 65535)
        {
            localSendPort = 53317;
            return Loc.Get("LocalSend 端口必须是 1024~65535 之间的整数");
        }

        return null;
    }

    /// <summary>把公共设置字段写入 <see cref="AppSettings"/>（供桌面端与自身专属字段一起提交）。</summary>
    protected void WriteCoreSettings(AppSettings settings, int parallelism, int localSendPort)
    {
        settings.DeviceName = DeviceName.Trim();
        settings.TlsEnabled = TlsEnabled;
        settings.SaveDirectory = SupportsCustomSaveDirectory && !string.IsNullOrWhiteSpace(SaveDirectory)
            ? SaveDirectory.Trim()
            : null;
        settings.ConflictPolicy = OverwriteExisting ? FileNameConflictPolicy.Overwrite : FileNameConflictPolicy.Rename;
        settings.AutoAcceptFromFavorites = AutoAcceptFromFavorites;
        settings.DeviceType = SelectedDeviceType?.Value ?? settings.DeviceType;
        settings.EnableMdns = EnableMdns;
        settings.EnableMulticast = EnableMulticast;
        settings.EnableBroadcast = EnableBroadcast;
        settings.ParallelTransfers = parallelism;
        settings.LocalSendEnabled = LocalSendEnabled;
        settings.LocalSendPort = localSendPort;
        settings.LocalSendPin = LocalSendPinText?.Trim() ?? string.Empty;
    }

    /// <summary>仅保存公共字段（移动端使用）。</summary>
    protected void SaveCoreSettings(int parallelism, int localSendPort) =>
        _settingsService.Update(settings => WriteCoreSettings(settings, parallelism, localSendPort));

    /// <summary>LocalSend 互通配置热应用；异常交给平台钩子记录，不阻断保存。</summary>
    protected void ApplyLocalSendHost()
    {
        if (_localSendHost is null)
        {
            return;
        }

        try
        {
            _localSendHost.Apply();
        }
        catch (Exception ex)
        {
            OnLocalSendApplyFailed(ex);
        }
    }

    protected virtual void OnLocalSendApplyFailed(Exception ex)
    {
    }

    private async Task ClearTrustedDevicesAsync()
    {
        var confirmed = await ConfirmClearTrustedDevicesAsync();
        if (!confirmed)
        {
            return;
        }

        _serviceManager.ClearTrustedDevices();
        await OnTrustedDevicesClearedAsync();
    }

    /// <summary>清除信任记录前的确认框；桌面端默认使用共享消息框，移动端可覆盖为带自定义按钮文案的确认框。</summary>
    protected virtual Task<bool> ConfirmClearTrustedDevicesAsync() =>
        _messageBoxService is null
            ? Task.FromResult(false)
            : _messageBoxService.ShowConfirmationAsync(
                Loc.Get("清除信任记录"),
                Loc.Get("清除后，所有设备下次连接都会重新记录证书指纹（相当于重新 TOFU）。确定继续吗？"),
                MessageBoxIcon.Warning);

    /// <summary>信任记录已清空后的平台钩子（默认刷新数量；桌面/移动端可追加提示或清理 LocalSend 信任对端）。</summary>
    protected virtual Task OnTrustedDevicesClearedAsync()
    {
        RefreshTrustedDevices();
        return Task.CompletedTask;
    }
}