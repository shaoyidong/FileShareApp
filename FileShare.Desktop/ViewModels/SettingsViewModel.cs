using FileShare.Presentation.Dialogs;
using ITrayService = FileShare.Desktop.Services.ITrayService;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileShare.Core.Services;
using FileShare.Desktop.Helpers;
using FileShare.Desktop.Services;
using FileShare.LocalSend;
using FileShare.Presentation;
using FileShare.Presentation.Models;
using FileShare.Presentation.Services;
using Shyd.Prism.Dialogs;
using Shyd.Prism.Localization;
using Shyd.Prism.Regions;
using FileShare.Presentation.ViewModels;
using FileShare.Presentation.Helpers;

namespace FileShare.Desktop.ViewModels;

/// <summary>
/// Avalonia 端设置页 ViewModel：共享逻辑位于 <see cref="SettingsViewModelBase"/>，
/// 这里只接入主题包、托盘、对话框与 Prism 区域导航。
/// </summary>
public sealed partial class SettingsViewModel : SettingsViewModelBase
{
    private readonly IThemeService _themeService;
    private readonly IDialogService _dialogs;
    private readonly IRegionManager _regionManager;
    private readonly ITrayService _trayService;

    /// <summary>当前主题 id。</summary>
    [ObservableProperty]
    public partial string SelectedThemeId { get; set; } = "win7";

    /// <summary>可选主题：从已注册的主题包动态生成（重载主题后可刷新）。</summary>
    [ObservableProperty]
    public partial IReadOnlyList<ThemeOption> ThemeOptions { get; set; } = Array.Empty<ThemeOption>();

    public ICommand ReloadThemesCommand { get; }

    /// <summary>下拉框选中项变化时立即应用主题（保存按钮不需要管主题）。</summary>
    partial void OnSelectedThemeIdChanged(string value) => ApplyTheme(value);

    public SettingsViewModel(
        IAppSettingsService settingsService,
        IThemeService themeService,
        IPickerService pickerService,
        IMessageBoxService messageBoxService,
        IDialogService dialogs,
        IRegionManager regionManager,
        IFileShareServiceManager serviceManager,
        ILocalSendInteropHost localSendHost,
        IUiPreferencesService uiPreferences,
        IWebShareHost webShareHost,
        ITrayService trayService,
        IShellService shellService)
        : base(
            settingsService,
            pickerService,
            messageBoxService,
            serviceManager,
            localSendHost,
            uiPreferences,
            webShareHost,
            shellService)
    {
        _themeService = themeService ?? throw new ArgumentNullException(nameof(themeService));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _regionManager = regionManager ?? throw new ArgumentNullException(nameof(regionManager));
        _trayService = trayService ?? throw new ArgumentNullException(nameof(trayService));

        ReloadThemesCommand = new RelayCommand(ReloadThemes);
        RefreshThemeOptions();
        InitializeSettings();
    }

    protected override void GoBack() => _regionManager.GoBack(NavigationPages.MainRegion);

    protected override void ShowAbout() => _dialogs.Show(DialogContracts.About.Name);

    protected override void SetTrayVisible(bool visible) => _trayService.SetVisible(visible);

    protected override void LoadPlatformPreferences(DesktopUiPreferences? uiPreferences) =>
        SelectedThemeId = uiPreferences?.SkinId ?? "win7";

    /// <summary>刷新主题下拉框（themes 目录下的 JSON 可在应用发布后修改 / 新增）。</summary>
    private void RefreshThemeOptions() =>
        ThemeOptions = _themeService.AvailableThemes
            .Select(pack => new ThemeOption(pack.Id, pack.Name))
            .ToArray();

    /// <summary>重新读取 themes 目录，立即应用改过的配色或新增加的主题。</summary>
    private void ReloadThemes()
    {
        var loaded = _themeService.ReloadThemes();
        RefreshThemeOptions();
        SelectedThemeId = _themeService.Current;
        StatusMessage = Loc.F("主题包已重载（共 {0} 个）", loaded);
    }

    private void ApplyTheme(string themeId)
    {
        if (string.IsNullOrWhiteSpace(themeId) ||
            string.Equals(_themeService.Current, themeId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // ThemeService 内部会持久化到桌面端私有配置文件（desktop-ui.json）
        _themeService.Apply(themeId);
        SelectedThemeId = _themeService.Current;

        var name = _themeService.AvailableThemes
            .FirstOrDefault(pack => string.Equals(pack.Id, SelectedThemeId, StringComparison.OrdinalIgnoreCase))
            ?.Name ?? SelectedThemeId;
        StatusMessage = Loc.F("已切换主题：{0}", name);
    }
}
