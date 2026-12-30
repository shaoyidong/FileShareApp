using System;
using Aprillz.MewUI;
using FileShare.Presentation.Helpers;

namespace FileShare.Desktop.MewUI.Helpers;

/// <summary>
/// 官方内置主题模式（跟随系统 / 浅色 / 深色）的字符串持久化与 MewUI <see cref="ThemeVariant"/> 映射。
/// </summary>
public static class ThemeModeHelper
{
    public const string SystemMode = DesktopThemeModes.SystemMode;
    public const string LightMode = DesktopThemeModes.LightMode;
    public const string DarkMode = DesktopThemeModes.DarkMode;

    public static string Normalize(string? mode) => DesktopThemeModes.Normalize(mode);

    public static ThemeVariant ToVariant(string? mode) =>
        Normalize(mode) switch
        {
            LightMode => ThemeVariant.Light,
            DarkMode => ThemeVariant.Dark,
            _ => ThemeVariant.System
        };
}
