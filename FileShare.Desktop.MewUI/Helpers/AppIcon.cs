using System;
using Aprillz.MewUI;

namespace FileShare.Desktop.MewUI.Helpers;

/// <summary>
/// 应用图标（作为嵌入资源打进程序集）：窗口图标与托盘图标共用。
/// AOT 单文件发布后程序目录里不再有 Assets\logo.ico，图标统一从程序集资源读取。
/// </summary>
internal static class AppIcon
{
    /// <summary>嵌入的窗口/托盘图标（.ico）资源名。</summary>
    public const string LogoIcoResourceName = "FileShare.Desktop.MewUI.Assets.logo.ico";

    /// <summary>嵌入的 Logo 位图（.png）资源名（关于窗口使用）。</summary>
    public const string LogoPngResourceName = "FileShare.Desktop.MewUI.Assets.logo.png";

    private static readonly Lazy<IconSource?> CachedIcon = new(() =>
    {
        try
        {
            return IconSource.FromResource(typeof(AppIcon).Assembly, LogoIcoResourceName);
        }
        catch (Exception)
        {
            return null;
        }
    });

    /// <summary>窗口 / 托盘图标（读取失败时为 null，由系统回退到 exe 自带图标）。</summary>
    public static IconSource? WindowIcon => CachedIcon.Value;
}