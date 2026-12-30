using System;
using System.Collections.Generic;
using System.Linq;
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

namespace FileShare.Presentation.ViewModels;

/// <summary>
/// 桌面端（Avalonia / MewUI）设置页 ViewModel 的公共逻辑：在 <see cref="CoreSettingsViewModelBase"/>
/// 的公共设置之上，增加端口 / 设备类型 / 网段过滤 / 网页分享 / 托盘 / 语言包 / 主题偏好等桌面能力。
/// 托盘、主题（各端机制不同）、关于窗口与返回导航由平台端通过模板方法接入。
/// </summary>
public abstract partial class SettingsViewModelBase : CoreSettingsViewModelBase
{
    private readonly IPickerService _pickerService;
    private readonly IUiPreferencesService _uiPreferences;
    private readonly IWebShareHost _webShareHost;
    private readonly IShellService _shellService;

    /// <summary>桌面端 UI 偏好存取（供平台端应用主题等专属偏好）。</summary>
    protected IUiPreferencesService UiPreferences => _uiPreferences;

    [ObservableProperty]
    public partial string PortText { get; set; } = AppSettings.DefaultTransferPort.ToString();

    [ObservableProperty]
    public partial bool MinimizeToTray { get; set; }

    [ObservableProperty]
    public partial bool CloseToTray { get; set; }

    [ObservableProperty]
    public partial string MulticastAddress { get; set; } = "224.0.0.167";

    [ObservableProperty]
    public partial string MulticastPortText { get; set; } = "53317";

    [ObservableProperty]
    public partial string BroadcastPortText { get; set; } = "5236";

    [ObservableProperty]
    public partial string NetworkWhitelistText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NetworkBlacklistText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SelectedLanguageCode { get; set; } = "zh-CN";

    /// <summary>可选语言：从已注册的语言包动态生成（重载语言包后可刷新）。</summary>
    [ObservableProperty]
    public partial IReadOnlyList<LanguageOption> LanguageOptions { get; set; } = Array.Empty<LanguageOption>();

    [ObservableProperty]
    public partial bool WebShareEnabled { get; set; }

    [ObservableProperty]
    public partial string WebSharePortText { get; set; } = "8088";

    [ObservableProperty]
    public partial string WebShareUrlText { get; set; } = Loc.Get("（未启用）");

    [ObservableProperty]
    public partial string WebSharePinText { get; set; } = "-";

    [ObservableProperty]
    public partial string StatusMessage { get; set; } = Loc.Get("修改后点击「保存」；设备名称 / 端口 / 加密 / 发现方式 / 同名策略需要重启生效。");

    /// <summary>设置文件路径（只读展示，便于用户备份）。</summary>
    public string SettingsFilePath => string.IsNullOrEmpty(SettingsService.SettingsFilePath)
        ? Loc.Get("（内存模式，未持久化）")
        : SettingsService.SettingsFilePath;

    public ICommand BackCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand BrowseSaveDirectoryCommand { get; }
    public ICommand ClearSaveDirectoryCommand { get; }
    public ICommand RegenerateWebSharePinCommand { get; }
    public ICommand OpenWebShareCommand { get; }
    public ICommand RefreshWebShareCommand { get; }
    public ICommand ReloadLanguagesCommand { get; }
    public ICommand ShowAboutCommand { get; }

    protected SettingsViewModelBase(
        IAppSettingsService settingsService,
        IPickerService pickerService,
        IMessageBoxService messageBoxService,
        IFileShareServiceManager serviceManager,
        ILocalSendInteropHost localSendHost,
        IUiPreferencesService uiPreferences,
        IWebShareHost webShareHost,
        IShellService shellService)
        : base(settingsService, serviceManager, localSendHost, messageBoxService)
    {
        _pickerService = pickerService ?? throw new ArgumentNullException(nameof(pickerService));
        _uiPreferences = uiPreferences ?? throw new ArgumentNullException(nameof(uiPreferences));
        _webShareHost = webShareHost ?? throw new ArgumentNullException(nameof(webShareHost));
        _shellService = shellService ?? throw new ArgumentNullException(nameof(shellService));

        BackCommand = new RelayCommand(GoBack);
        SaveCommand = new RelayCommand(Save);
        BrowseSaveDirectoryCommand = new AsyncRelayCommand(BrowseSaveDirectoryAsync);
        ClearSaveDirectoryCommand = new RelayCommand(() => SaveDirectory = string.Empty);
        RegenerateWebSharePinCommand = new RelayCommand(RegenerateWebSharePin);
        OpenWebShareCommand = new RelayCommand(OpenWebShare);
        RefreshWebShareCommand = new RelayCommand(RefreshWebShareStatus);
        ReloadLanguagesCommand = new RelayCommand(ReloadLanguages);
        ShowAboutCommand = new RelayCommand(ShowAbout);
    }

    /// <summary>由派生类构造函数最后调用：装载设置并刷新下拉项 / 状态。</summary>
    protected void InitializeSettings()
    {
        RefreshLanguageOptions();
        Load();
        RefreshWebShareStatus();
        RefreshTrustedDevices();
    }

    protected abstract void GoBack();

    protected abstract void ShowAbout();

    /// <summary>托盘图标显隐（各端托盘服务实现不同）。</summary>
    protected abstract void SetTrayVisible(bool visible);

    /// <summary>语言偏好初值：默认按偏好文件，平台可覆盖为当前实际语言。</summary>
    protected virtual string ResolveInitialLanguageCode(DesktopUiPreferences? uiPreferences) =>
        uiPreferences?.LanguageCode ?? "zh-CN";

    /// <summary>装载各端专属偏好（如主题 id / 主题模式）。</summary>
    protected virtual void LoadPlatformPreferences(DesktopUiPreferences? uiPreferences)
    {
    }

    /// <summary>保存后立即应用各端专属偏好（如 MewUI 主题模式）。</summary>
    protected virtual void ApplyPlatformPreferencesOnSave()
    {
    }

    /// <summary>刷新语言下拉框（语言包文件可在应用发布后修改 / 新增）。</summary>
    protected void RefreshLanguageOptions() =>
        LanguageOptions = Loc.Packs
            .Select(pack => new LanguageOption(pack.Code, pack.DisplayName))
            .ToArray();

    /// <summary>重新读取 i18n 目录下的语言包文件，立即应用改过的译文或新增加的语言。</summary>
    private void ReloadLanguages()
    {
        Loc.ReloadPacks();
        RefreshLanguageOptions();
        StatusMessage = Loc.Get("语言包已重载");
    }

    private void Load()
    {
        LoadCoreSettings();
        var settings = SettingsService.Current;
        PortText = settings.TransferPort.ToString();

        // 托盘 / 主题 / 语言属于桌面端 UI 偏好，不再从 Core 的 AppSettings 读取
        var uiPreferences = _uiPreferences.Current;
        MinimizeToTray = uiPreferences?.MinimizeToTray ?? false;
        CloseToTray = uiPreferences?.CloseToTray ?? false;
        SelectedLanguageCode = ResolveInitialLanguageCode(uiPreferences);
        LoadPlatformPreferences(uiPreferences);

        MulticastAddress = settings.MulticastAddress;
        MulticastPortText = settings.MulticastPort.ToString();
        BroadcastPortText = settings.BroadcastPort.ToString();
        NetworkWhitelistText = settings.NetworkWhitelist;
        NetworkBlacklistText = settings.NetworkBlacklist;
        WebShareEnabled = settings.WebShareEnabled;
        WebSharePortText = settings.WebSharePort.ToString();
    }

    private void Save()
    {
        var error = ValidateDeviceName();
        if (error is not null)
        {
            StatusMessage = error;
            return;
        }

        if (!int.TryParse(PortText?.Trim(), out var port) || port is < 1024 or > 65535)
        {
            StatusMessage = Loc.Get("传输端口必须是 1024~65535 之间的整数");
            return;
        }

        if (!int.TryParse(MulticastPortText?.Trim(), out var multicastPort) || multicastPort is < 1024 or > 65535)
        {
            StatusMessage = Loc.Get("组播端口必须是 1024~65535 之间的整数");
            return;
        }

        if (!int.TryParse(BroadcastPortText?.Trim(), out var broadcastPort) || broadcastPort is < 1024 or > 65535)
        {
            StatusMessage = Loc.Get("广播端口必须是 1024~65535 之间的整数");
            return;
        }

        error = ValidateParallelTransfers(out var parallelism);
        if (error is not null)
        {
            StatusMessage = error;
            return;
        }

        error = ValidateLocalSendPort(out var localSendPort);
        if (error is not null)
        {
            StatusMessage = error;
            return;
        }

        if (!int.TryParse(WebSharePortText?.Trim(), out var webSharePort) || webSharePort is < 1024 or > 65535)
        {
            StatusMessage = Loc.Get("网页分享端口必须是 1024~65535 之间的整数");
            return;
        }

        if (!System.Net.IPAddress.TryParse(MulticastAddress?.Trim(), out var multicast) ||
            multicast.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
        {
            StatusMessage = Loc.Get("组播地址必须是合法的 IPv4 地址，例如 224.0.0.167");
            return;
        }

        SettingsService.Update(settings =>
        {
            WriteCoreSettings(settings, parallelism, localSendPort);
            settings.TransferPort = port;
            settings.MulticastAddress = MulticastAddress.Trim();
            settings.MulticastPort = multicastPort;
            settings.BroadcastPort = broadcastPort;
            settings.NetworkWhitelist = NetworkWhitelistText?.Trim() ?? string.Empty;
            settings.NetworkBlacklist = NetworkBlacklistText?.Trim() ?? string.Empty;
            settings.WebShareEnabled = WebShareEnabled;
            settings.WebSharePort = webSharePort;
        });

        // LocalSend 互通：与网页分享同一时机立即应用
        ApplyLocalSendHost();
        RefreshLocalSendStatus();

        // 托盘开关即时生效，其余（设备名/端口/加密/发现方式/同名策略）在重启后生效
        SetTrayVisible(MinimizeToTray || CloseToTray);
        _uiPreferences.SetTrayPreferences(MinimizeToTray, CloseToTray);
        ApplyPlatformPreferencesOnSave();

        // 立即生效（会触发 Loc.LanguageChanged → 区域导航重建当前页）
        Loc.SetLanguage(SelectedLanguageCode);
        _uiPreferences.SetLanguage(SelectedLanguageCode);

        _webShareHost.Apply();
        RefreshWebShareStatus();

        StatusMessage = Loc.Get("设置已保存。设备名称 / 端口 / 加密 / 发现方式 / 同名策略需要重启生效。");
    }

    private async Task BrowseSaveDirectoryAsync()
    {
        var folder = await _pickerService.OpenFolderPickerAsync(Loc.Get("选择接收文件的保存目录"));
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        SaveDirectory = folder;
    }

    private void RefreshWebShareStatus()
    {
        if (string.IsNullOrEmpty(_webShareHost.Url))
        {
            WebShareUrlText = Loc.Get("（未启用）");
            WebSharePinText = "-";
            return;
        }

        WebShareUrlText = _webShareHost.Url;
        WebSharePinText = _webShareHost.Pin;
    }

    private void RegenerateWebSharePin()
    {
        var pin = _webShareHost.RegeneratePin();
        RefreshWebShareStatus();
        StatusMessage = WebShareEnabled
            ? Loc.F("已生成新 PIN：{0}（旧链接立即失效）", pin)
            : Loc.Get("已生成新 PIN；启用网页分享后生效");
    }

    private void OpenWebShare()
    {
        var url = _webShareHost.Url;
        if (string.IsNullOrEmpty(url))
        {
            StatusMessage = Loc.Get("网页分享未启用，请先勾选「启用网页分享」并保存");
            return;
        }

        try
        {
            _shellService.OpenUrl(url);
        }
        catch (Exception ex)
        {
            StatusMessage = Loc.F("打开浏览器失败: {0}", ex.Message);
        }
    }

    protected override Task OnTrustedDevicesClearedAsync()
    {
        RefreshTrustedDevices();
        StatusMessage = Loc.Get("已清除全部信任记录。");
        return Task.CompletedTask;
    }
}