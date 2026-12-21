using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileShare.Core.Models;
using FileShare.Core.Services;
using FileShare.Mobile.Helpers;
using FileShare.Mobile.Localization;
using FileShare.Mobile.Services;
using FileShare.Mobile.Views;
using Shyd.Prism.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using Microsoft.Maui.Storage;

namespace FileShare.Mobile.ViewModels;

/// <summary>
/// 移动端设置页：本机信息、传输偏好、外观、关于。
/// 部分设置（设备名 / 加密 / 发现方式 / 端口）在服务启动时读取，修改后需重启应用生效。
/// </summary>
public partial class SettingsViewModel : ViewModelBase
{
    private readonly IAppSettingsService _settingsService;
    private readonly IFileShareServiceManager _serviceManager;
    private readonly IAlertService _alertService;
    private readonly IPickerService _pickerService;
    private readonly IPermissionService _permissionService;
    private readonly ILogger<SettingsViewModel> _logger;
    private readonly FileShare.LocalSend.ILocalSendInteropHost? _localSendHost;

    public SettingsViewModel(
        IAppSettingsService settingsService,
        IFileShareServiceManager serviceManager,
        IAlertService alertService,
        IPickerService pickerService,
        IPermissionService permissionService,
        ILoggerFactory loggerFactory,
        FileShare.LocalSend.ILocalSendInteropHost? localSendHost = null)
    {
        _settingsService = settingsService;
        _serviceManager = serviceManager;
        _alertService = alertService;
        _pickerService = pickerService;
        _permissionService = permissionService;
        _logger = loggerFactory.CreateLogger<SettingsViewModel>();
        _localSendHost = localSendHost;

        LoadSettings();
        RefreshStorageAccessState();
    }

    [ObservableProperty]
    public partial string DeviceName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool TlsEnabled { get; set; }

    [ObservableProperty]
    public partial string SaveDirectoryText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial int ConflictPolicyIndex { get; set; }

    [ObservableProperty]
    public partial string UploadLimitText { get; set; } = "0";

    [ObservableProperty]
    public partial bool EnableMdns { get; set; }

    [ObservableProperty]
    public partial bool EnableMulticast { get; set; }

    [ObservableProperty]
    public partial bool EnableBroadcast { get; set; }

    [ObservableProperty]
    public partial int ThemeIndex { get; set; }

    /// <summary>是否启用与官方 LocalSend 客户端互通（本机作为 LocalSend 接收端并主动发现对端）。</summary>
    [ObservableProperty]
    public partial bool LocalSendEnabled { get; set; }

    /// <summary>LocalSend 监听端口（默认 53317）。</summary>
    [ObservableProperty]
    public partial string LocalSendPortText { get; set; } = "53317";

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    /// <summary>当前平台是否支持「所有文件访问权限」（Android 11+ 才显示对应设置项）。</summary>
    [ObservableProperty]
    public partial bool IsAllFilesAccessSupported { get; set; }

    /// <summary>「所有文件访问权限」当前是否已开启。</summary>
    [ObservableProperty]
    public partial bool IsAllFilesAccessGranted { get; set; }

    /// <summary>设置页展示的权限状态说明。</summary>
    [ObservableProperty]
    public partial string AllFilesAccessStatusText { get; set; } = string.Empty;

    /// <summary>是否显示「去开启」按钮。</summary>
    public bool NeedsAllFilesAccess => IsAllFilesAccessSupported && !IsAllFilesAccessGranted;

    partial void OnIsAllFilesAccessSupportedChanged(bool value) => OnPropertyChanged(nameof(NeedsAllFilesAccess));

    partial void OnIsAllFilesAccessGrantedChanged(bool value) => OnPropertyChanged(nameof(NeedsAllFilesAccess));

    /// <summary>
    /// 重新读取权限状态。页面每次显示时调用，确保从系统设置页返回后状态立即刷新；
    /// 未开启时接收目录会回退到应用专属目录，因此无需重启应用。
    /// </summary>
    public void RefreshStorageAccessState()
    {
        IsAllFilesAccessSupported = _permissionService.SupportsAllFilesAccess;
        IsAllFilesAccessGranted = _permissionService.IsAllFilesAccessGranted;
        AllFilesAccessStatusText = !IsAllFilesAccessSupported
            ? string.Empty
            : IsAllFilesAccessGranted
                ? L.Get("已开启：接收的文件会保存到相册 / 下载等公共目录")
                : L.Get("未开启：接收的文件会保存到应用专属目录");
    }

    [RelayCommand]
    private async Task RequestAllFilesAccessAsync()
    {
        try
        {
            var granted = await _permissionService.RequestAllFilesAccessAsync();
            RefreshStorageAccessState();
            await _alertService.DisplayToastAsync(granted
                ? L.Get("已开启所有文件访问权限，接收的文件会保存到公共目录")
                : L.Get("尚未开启所有文件访问权限，接收的文件仍保存到应用专属目录"));
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            _logger.LogWarning(ex, "申请所有文件访问权限失败");
            await _alertService.DisplayToastAsync(L.Get("无法打开系统权限页面，请到系统设置中手动开启"));
        }
    }

    /// <summary>同名文件处理策略选项。</summary>
    public string[] ConflictPolicies { get; } = { L.Get("自动重命名"), L.Get("覆盖同名文件") };

    /// <summary>主题选项。</summary>
    public string[] ThemeOptions { get; } = { L.Get("跟随系统"), L.Get("浅色"), L.Get("深色") };

    /// <summary>语言选项（语言名称本身不做翻译，始终用其母语显示）。</summary>
    public string[] LanguageOptions { get; } = { "简体中文", "English" };

    /// <summary>与 <see cref="LanguageOptions"/> 一一对应的语言代码。</summary>
    private static readonly string[] LanguageCodes = { "zh-CN", "en-US" };

    /// <summary>当前选择的语言索引。</summary>
    [ObservableProperty]
    public partial int LanguageIndex { get; set; }

    /// <summary>打开设置页时的语言代码，用于判断本次保存是否切换了语言。</summary>
    private string _initialLanguageCode = "zh-CN";

    public string SaveDirectoryDisplay => string.IsNullOrWhiteSpace(SaveDirectoryText)
        ? L.Get("按类型自动归类：图片 / 视频 / 音乐 / 文档 / 下载")
        : SaveDirectoryText;

    public string VersionText => L.F("版本 {0}", AppInfo.Current.VersionString);

    partial void OnSaveDirectoryTextChanged(string value) => OnPropertyChanged(nameof(SaveDirectoryDisplay));

    partial void OnThemeIndexChanged(int value)
    {
        ThemeHelper.Current = (AppTheme)Math.Clamp(value, 0, 2);
    }

    private void LoadSettings()
    {
        var settings = _settingsService.Current;
        DeviceName = settings.DeviceName;
        TlsEnabled = settings.TlsEnabled;
        SaveDirectoryText = settings.SaveDirectory ?? string.Empty;
        ConflictPolicyIndex = (int)settings.ConflictPolicy;
        UploadLimitText = settings.UploadLimitKBps.ToString();
        EnableMdns = settings.EnableMdns;
        EnableMulticast = settings.EnableMulticast;
        EnableBroadcast = settings.EnableBroadcast;
        ThemeIndex = (int)ThemeHelper.Current;
        LocalSendEnabled = settings.LocalSendEnabled;
        LocalSendPortText = settings.LocalSendPort.ToString();

        _initialLanguageCode = UiLanguagePreference.Get();
        var languageIndex = Array.IndexOf(LanguageCodes, _initialLanguageCode);
        LanguageIndex = languageIndex < 0 ? 0 : languageIndex;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var name = DeviceName?.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            await _alertService.DisplayToastAsync(L.Get("设备名称不能为空"));
            return;
        }

        var limit = 0;
        if (!string.IsNullOrWhiteSpace(UploadLimitText))
        {
            _ = int.TryParse(UploadLimitText.Trim(), out limit);
        }

        if (limit < 0)
        {
            limit = 0;
        }

        var localSendPort = 53317;
        if (!string.IsNullOrWhiteSpace(LocalSendPortText))
        {
            _ = int.TryParse(LocalSendPortText.Trim(), out localSendPort);
        }

        if (localSendPort is < 1024 or > 65535)
        {
            localSendPort = 53317;
            LocalSendPortText = "53317";
        }

        var languageCode = LanguageCodes[Math.Clamp(LanguageIndex, 0, LanguageCodes.Length - 1)];
        var languageChanged = !string.Equals(languageCode, _initialLanguageCode, StringComparison.OrdinalIgnoreCase);

        try
        {
            IsBusy = true;
            _settingsService.Update(settings =>
            {
                settings.DeviceName = name;
                settings.TlsEnabled = TlsEnabled;
                settings.SaveDirectory = string.IsNullOrWhiteSpace(SaveDirectoryText) ? null : SaveDirectoryText.Trim();
                settings.ConflictPolicy = ConflictPolicyIndex == 1
                    ? FileNameConflictPolicy.Overwrite
                    : FileNameConflictPolicy.Rename;
                settings.UploadLimitKBps = limit;
                settings.EnableMdns = EnableMdns;
                settings.EnableMulticast = EnableMulticast;
                settings.EnableBroadcast = EnableBroadcast;
                settings.LocalSendEnabled = LocalSendEnabled;
                settings.LocalSendPort = localSendPort;
            });

            // 语言属于 UI 层偏好，单独保存，不写进 Core 的 AppSettings
            UiLanguagePreference.Set(languageCode);

            // LocalSend 互通开关/端口属于热生效配置，保存后立即应用
            try
            {
                if (_localSendHost is null)
                {
                    _logger.LogWarning("LocalSend 互通组件未注册，跳过应用设置");
                }
                else
                {
                    _localSendHost.Apply();
                    _logger.LogInformation("LocalSend 配置已应用: Enabled={Enabled}, Port={Port}",
                        LocalSendEnabled, localSendPort);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "应用 LocalSend 互通设置失败");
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

    [RelayCommand]
    private async Task ChooseSaveDirectoryAsync()
    {
        try
        {
            var folder = await _pickerService.PickFolderAsync(L.Get("选择接收文件的保存位置"), forSaving: true);
            if (string.IsNullOrEmpty(folder))
            {
                await _alertService.DisplayToastAsync(L.Get("当前平台不支持直接选择文件夹，将按文件类型自动归类"));
                return;
            }

            SaveDirectoryText = folder;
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
        SaveDirectoryText = string.Empty;
        await _alertService.DisplayToastAsync(L.Get("已改为按文件类型自动归类（保存后生效）"));
    }

    [RelayCommand]
    private async Task ClearTrustedDevicesAsync()
    {
        var confirmed = await _alertService.DisplayAlertAsync(
            L.Get("清除信任记录"),
            L.Get("清除后，所有设备（含 LocalSend 设备）下次连接都会重新记录证书指纹。确定继续吗？"),
            L.Get("清除"),
            L.Get("取消"));

        if (!confirmed)
        {
            return;
        }

        _serviceManager.ClearTrustedDevices();
        _localSendHost?.ClearTrustedPeers();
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
