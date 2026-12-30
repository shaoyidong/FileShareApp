using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileShare.Core.Services;
using FileShare.Presentation.Services;
using FileShare.Presentation.ViewModels;
using FileShare.Mobile.Helpers;
using FileShare.Mobile.Localization;
using FileShare.Mobile.Services;
using FileShare.Mobile.Views;
using Shyd.Prism.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using Microsoft.Maui.Storage;
using System.IO;
using System.Linq;

namespace FileShare.Mobile.ViewModels;

/// <summary>
/// 移动端设置页：公共设置（设备名 / 加密 / 同名策略 / 发现方式 / 并行传输 / LocalSend 互通）
/// 复用 <see cref="CoreSettingsViewModelBase"/>；这里只保留移动端专属的保存目录展示、主题、
/// 语言重启生效提示、日志导出与关于页导航。
/// </summary>
public partial class SettingsViewModel : CoreSettingsViewModelBase
{
    private readonly IAlertService _alertService;
    private readonly IPickerService _pickerService;
    private readonly ILogger<SettingsViewModel> _logger;
    private readonly IWebShareHost? _webShareHost;

    public SettingsViewModel(
        IAppSettingsService settingsService,
        IFileShareServiceManager serviceManager,
        IAlertService alertService,
        IPickerService pickerService,
        ILoggerFactory loggerFactory,
        FileShare.LocalSend.ILocalSendInteropHost? localSendHost = null,
        IWebShareHost? webShareHost = null)
        : base(settingsService, serviceManager, localSendHost, alertService)
    {
        _alertService = alertService ?? throw new ArgumentNullException(nameof(alertService));
        _pickerService = pickerService ?? throw new ArgumentNullException(nameof(pickerService));
        _logger = loggerFactory.CreateLogger<SettingsViewModel>();
        _webShareHost = webShareHost;

        LoadSettings();
    }

    /// <summary>设备类型名称（与公共的 DeviceTypeOptions 一一对应）。</summary>
    public string[] DeviceTypeNames => DeviceTypeOptions.Select(o => o.Text).ToArray();

    /// <summary>当前设备类型索引（Picker 以索引绑定，底层复用公共的 SelectedDeviceType）。</summary>
    public int DeviceTypeIndex
    {
        get
        {
            if (SelectedDeviceType is not null)
            {
                for (var i = 0; i < DeviceTypeOptions.Count; i++)
                {
                    if (DeviceTypeOptions[i].Value == SelectedDeviceType.Value)
                    {
                        return i;
                    }
                }
            }

            return 0;
        }
        set
        {
            if (value >= 0 && value < DeviceTypeOptions.Count)
            {
                SelectedDeviceType = DeviceTypeOptions[value];
            }
        }
    }

    [ObservableProperty]
    public partial bool WebShareEnabled { get; set; }

    [ObservableProperty]
    public partial string WebSharePortText { get; set; } = "8088";

    [ObservableProperty]
    public partial string WebShareUrlText { get; set; } = L.Get("（未启用）");

    [ObservableProperty]
    public partial string WebSharePinText { get; set; } = "-";

    /// <summary>主题选项。</summary>
    public string[] ThemeOptions { get; } = { L.Get("跟随系统"), L.Get("浅色"), L.Get("深色") };

    [ObservableProperty]
    public partial int ThemeIndex { get; set; }

    /// <summary>语言选项（语言名称本身不做翻译，始终用其母语显示）。</summary>
    public string[] LanguageOptions { get; } = { "简体中文", "English" };

    /// <summary>与 <see cref="LanguageOptions"/> 一一对应的语言代码。</summary>
    private static readonly string[] LanguageCodes = { "zh-CN", "en-US" };

    /// <summary>当前选择的语言索引。</summary>
    [ObservableProperty]
    public partial int LanguageIndex { get; set; }

    /// <summary>打开设置页时的语言代码，用于判断本次保存是否切换了语言。</summary>
    private string _initialLanguageCode = "zh-CN";

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    /// <summary>
    /// 是否支持自定义接收目录。Android 不使用「所有文件访问权限」，
    /// 接收文件固定按类型发布到公共分类目录（无需额外权限）。
    /// </summary>
#if ANDROID
    public bool CanChooseSaveDirectory => false;
#else
    public bool CanChooseSaveDirectory => true;
#endif

    protected override bool SupportsCustomSaveDirectory => CanChooseSaveDirectory;

    public string SaveDirectoryDisplay
    {
        get
        {
#if ANDROID
            return L.Get("公共目录（按文件类型自动归类）");
#else
            return string.IsNullOrWhiteSpace(SaveDirectory)
                ? L.Get("按文件类型自动归类")
                : SaveDirectory;
#endif
        }
    }

    public string VersionText => L.F("版本 {0}", AppInfo.Current.VersionString);

    protected override void OnSaveDirectoryChangedCore(string value) =>
        OnPropertyChanged(nameof(SaveDirectoryDisplay));

    partial void OnThemeIndexChanged(int value)
    {
        ThemeHelper.Current = (AppTheme)Math.Clamp(value, 0, 2);
    }

    private void LoadSettings()
    {
        LoadCoreSettings();
        OnPropertyChanged(nameof(DeviceTypeIndex));
        RefreshTrustedDevices();

        var settings = SettingsService.Current;
        WebShareEnabled = settings.WebShareEnabled;
        WebSharePortText = settings.WebSharePort.ToString();
        RefreshWebShareStatus();

        ThemeIndex = (int)ThemeHelper.Current;

        _initialLanguageCode = UiLanguagePreference.Get();
        var languageIndex = Array.IndexOf(LanguageCodes, _initialLanguageCode);
        LanguageIndex = languageIndex < 0 ? 0 : languageIndex;
    }

    private void RefreshWebShareStatus()
    {
        if (_webShareHost is null || string.IsNullOrEmpty(_webShareHost.Url))
        {
            WebShareUrlText = L.Get("（未启用）");
            WebSharePinText = "-";
            return;
        }

        WebShareUrlText = _webShareHost.Url;
        WebSharePinText = _webShareHost.Pin;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        // 移动端沿用宽松处理：端口留空或非法时回退默认 53317，而不是阻止保存。
        NormalizeLocalSendPort();

        var error = ValidateDeviceName();
        if (error is not null)
        {
            await _alertService.DisplayToastAsync(error);
            return;
        }

        error = ValidateParallelTransfers(out var parallelism);
        if (error is not null)
        {
            await _alertService.DisplayToastAsync(error);
            return;
        }

        error = ValidateLocalSendPort(out var localSendPort);
        if (error is not null)
        {
            await _alertService.DisplayToastAsync(error);
            return;
        }

        error = ValidateWebSharePort(out var webSharePort);
        if (error is not null)
        {
            await _alertService.DisplayToastAsync(error);
            return;
        }

        var languageCode = LanguageCodes[Math.Clamp(LanguageIndex, 0, LanguageCodes.Length - 1)];
        var languageChanged = !string.Equals(languageCode, _initialLanguageCode, StringComparison.OrdinalIgnoreCase);

        try
        {
            IsBusy = true;
            SaveCoreSettings(parallelism, localSendPort);
            SettingsService.Update(s =>
            {
                s.WebShareEnabled = WebShareEnabled;
                s.WebSharePort = webSharePort;
            });

            _webShareHost?.Apply();
            RefreshWebShareStatus();

            // 语言属于 UI 层偏好，单独保存，不写进 Core 的 AppSettings
            UiLanguagePreference.Set(languageCode);

            // LocalSend 互通开关/端口属于热生效配置，保存后立即应用
            if (LocalSendHost is null)
            {
                _logger.LogWarning("LocalSend 互通组件未注册，跳过应用设置");
            }
            else
            {
                ApplyLocalSendHost();
                _logger.LogInformation("LocalSend 配置已应用: Enabled={Enabled}, Port={Port}",
                    LocalSendEnabled, localSendPort);
            }

            ThemeHelper.Current = (AppTheme)Math.Clamp(ThemeIndex, 0, 2);

            // XAML 里的 {loc:Tr} 在页面加载时求值，已打开的页面无法热刷新；
            // 这里同步切换 Loc 供后续新建的页面 / C# 文案立即使用，并提示用户重启后整体生效。
            if (languageChanged)
            {
                Loc.SetLanguage(languageCode);
                _initialLanguageCode = languageCode;
                await _alertService.DisplayToastAsync(L.Get("语言将在下次启动生效"));
            }
            else
            {
                await _alertService.DisplayToastAsync(L.Get("设置已保存，设备名 / 加密 / 发现方式重启后生效"));
            }

            _logger.LogInformation("设置已保存");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "保存设置失败");
            await _alertService.DisplayToastAsync(L.F("保存失败: {0}", ex.Message));
        }
        finally
        {
            IsBusy = false;
        }
    }

    // 端口：留空或非法时回退默认 53317
    private void NormalizeLocalSendPort()
    {
        if (!int.TryParse(LocalSendPortText?.Trim(), out var port) || port is < 1024 or > 65535)
        {
            LocalSendPortText = "53317";
        }
    }

    private string? ValidateWebSharePort(out int port)
    {
        port = 8088;
        var text = WebSharePortText?.Trim();
        if (!int.TryParse(text, out port) || port is < 1024 or > 65535)
        {
            return L.Get("网页分享端口必须是 1024~65535 之间的整数");
        }

        return null;
    }

    protected override void OnLocalSendApplyFailed(Exception ex) =>
        _logger.LogWarning(ex, "应用 LocalSend 互通设置失败");

    [RelayCommand]
    private async Task OpenWebShareAsync()
    {
        var url = _webShareHost?.Url;
        if (string.IsNullOrWhiteSpace(url))
        {
            await _alertService.DisplayToastAsync(L.Get("网页分享未启用，请先勾选「启用网页分享」并保存"));
            return;
        }

        try
        {
            await Launcher.OpenAsync(url);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "打开网页分享地址失败");
            await _alertService.DisplayToastAsync(L.F("打开失败: {0}", ex.Message));
        }
    }

    [RelayCommand]
    private async Task RegenerateWebSharePinAsync()
    {
        if (_webShareHost is null)
        {
            return;
        }

        var pin = _webShareHost.RegeneratePin();
        RefreshWebShareStatus();
        await _alertService.DisplayToastAsync(WebShareEnabled
            ? L.F("已生成新 PIN：{0}（旧链接立即失效）", pin)
            : L.Get("已生成新 PIN；启用网页分享后生效"));
    }

    [RelayCommand]
    private async Task ChooseSaveDirectoryAsync()
    {
        if (!CanChooseSaveDirectory)
        {
            return;
        }

        try
        {
            var folder = await _pickerService.OpenFolderPickerAsync(L.Get("选择接收文件的保存位置"));
            if (string.IsNullOrEmpty(folder))
            {
                return;
            }

            SaveDirectory = folder;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "选择保存目录失败");
            await _alertService.DisplayToastAsync(ex.Message);
        }
    }

    [RelayCommand]
    private async Task ResetSaveDirectoryAsync()
    {
        if (!CanChooseSaveDirectory)
        {
            return;
        }

        SaveDirectory = string.Empty;
        await _alertService.DisplayToastAsync(L.Get("已改为按文件类型自动归类（保存后生效）"));
    }

    protected override Task<bool> ConfirmClearTrustedDevicesAsync() =>
        _alertService.ShowConfirmationAsync(
            L.Get("清除全部信任记录"),
            L.Get("清除后，所有设备（含 LocalSend 设备）下次连接都会重新记录证书指纹。确定继续吗？"),
            MessageBoxIcon.Warning,
            L.Get("清除"),
            L.Get("取消"));

    protected override async Task OnTrustedDevicesClearedAsync()
    {
        LocalSendHost?.ClearTrustedPeers();
        await base.OnTrustedDevicesClearedAsync();
        await _alertService.DisplayToastAsync(L.Get("已清除全部信任记录"));
    }

    /// <summary>
    /// 导出最近一天的日志文件（Android 的私有目录无法用文件管理器直接浏览，
    /// 这里复制到缓存目录后交给系统分享面板，可保存到「下载」或分享到聊天工具）。
    /// </summary>
    [RelayCommand]
    private async Task ExportLogsAsync()
    {
        try
        {
            var logDirectory = Path.Combine(FileSystem.AppDataDirectory, "logs");
            var latest = Directory.Exists(logDirectory)
                ? Directory.GetFiles(logDirectory, "*.log")
                    .OrderByDescending(File.GetLastWriteTime)
                    .FirstOrDefault()
                : null;

            if (latest is null)
            {
                await _alertService.DisplayToastAsync(L.Get("暂无日志文件"));
                return;
            }

            var target = Path.Combine(FileSystem.CacheDirectory, Path.GetFileName(latest));
            File.Copy(latest, target, overwrite: true);

            // 保留系统分享面板中的 FileShare 选项：可直接把日志发到 PC 端查看
            // （MainActivity 为 SingleTask，选中自己会回到现有实例并进入「待发送」流程）
            await Share.Default.RequestAsync(new ShareFileRequest
            {
                Title = L.Get("FileShare 日志"),
                File = new ShareFile(target)
            });

            _logger.LogInformation("已导出日志: {Path}", latest);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "导出日志失败");
            await _alertService.DisplayToastAsync(L.F("导出日志失败: {0}", ex.Message));
        }
    }

    [RelayCommand]
    private async Task OpenAboutAsync()
    {
        await Shell.Current.GoToAsync(nameof(AboutPage));
    }
}