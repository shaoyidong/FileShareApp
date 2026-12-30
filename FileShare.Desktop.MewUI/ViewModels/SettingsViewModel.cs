using System;
using System.Collections.Generic;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Aprillz.MewUI;
using FileShare.Core.Services;
using FileShare.Desktop.MewUI.Helpers;
using FileShare.Desktop.MewUI.Services;
using FileShare.LocalSend;
using FileShare.Presentation;
using FileShare.Presentation.Models;
using FileShare.Presentation.Services;
using Shyd.Prism.Localization;
using FileShare.Presentation.ViewModels;

namespace FileShare.Desktop.MewUI.ViewModels;

/// <summary>
/// 设置页 ViewModel（MewUI 版）：共享逻辑位于 <see cref="SettingsViewModelBase"/>，
/// 这里只接入 MewUI 的主题模式、对话框、导航与托盘。
/// </summary>
public sealed partial class SettingsViewModel : SettingsViewModelBase
{
    private readonly IAppDialogService _dialogs;
    private readonly INavigationService _navigation;
    private readonly ITrayService _trayService;

    [ObservableProperty]
    public partial string SelectedThemeMode { get; set; } = ThemeModeHelper.SystemMode;

    /// <summary>官方内置主题模式选项（跟随系统 / 浅色 / 深色）。</summary>
    public IReadOnlyList<ThemeOption> ThemeModeOptions { get; } = new[]
    {
        new ThemeOption(ThemeModeHelper.SystemMode, Loc.Get("跟随系统")),
        new ThemeOption(ThemeModeHelper.LightMode, Loc.Get("浅色")),
        new ThemeOption(ThemeModeHelper.DarkMode, Loc.Get("深色"))
    };

    public SettingsViewModel(
        IAppSettingsService settingsService,
        IPickerService pickerService,
        IMessageBoxService messageBoxService,
        IAppDialogService dialogs,
        INavigationService navigation,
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
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _navigation = navigation ?? throw new ArgumentNullException(nameof(navigation));
        _trayService = trayService ?? throw new ArgumentNullException(nameof(trayService));

        InitializeSettings();
    }

    protected override void GoBack() => _navigation.ShowMain();

    protected override void ShowAbout() => _dialogs.ShowAbout();

    protected override void SetTrayVisible(bool visible) => _trayService.SetVisible(visible);

    protected override string ResolveInitialLanguageCode(DesktopUiPreferences? uiPreferences) =>
        // 以下拉框当前实际生效的界面语言为准（而不是偏好文件里的记录），避免两者不一致时把错误语言写回去
        Loc.LanguageCode ?? uiPreferences?.LanguageCode ?? "zh-CN";

    protected override void LoadPlatformPreferences(DesktopUiPreferences? uiPreferences) =>
        SelectedThemeMode = ThemeModeHelper.Normalize(uiPreferences?.ThemeMode);

    protected override void ApplyPlatformPreferencesOnSave()
    {
        // 官方内置主题模式：立即应用并持久化（MewUI 会把新主题同步到所有窗口）
        var themeMode = ThemeModeHelper.Normalize(SelectedThemeMode);
        Serilog.Log.Information("设置: 保存主题模式 {Mode}", themeMode);
        UiPreferences.SetThemeMode(themeMode);
        Application.Current.SetThemeMode(ThemeModeHelper.ToVariant(themeMode));
    }
}
