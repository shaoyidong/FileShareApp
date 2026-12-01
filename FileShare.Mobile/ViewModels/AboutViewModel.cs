using System.Reflection;
using FileShare.Mobile.Localization;

namespace FileShare.Mobile.ViewModels;

/// <summary>关于页：版本信息与开发者署名。</summary>
public partial class AboutViewModel : ViewModelBase
{
    public string AppName => "FileShare";

    public string Tagline => L.Get("局域网文件互传");

    public string VersionText => L.F("版本 {0}", AppInfo.Current.VersionString);

    public string BuildDateText
    {
        get
        {
            var buildDate = typeof(AboutViewModel).Assembly
                .GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(attribute => attribute.Key == "BuildDate")
                ?.Value;
            return string.IsNullOrWhiteSpace(buildDate) ? L.Get("构建日期未知") : L.F("构建于 {0}", buildDate);
        }
    }

    /// <summary>保留桌面端的署名方式。</summary>
    public string Developer => "Developed by yidong.shao";

    public string Copyright => "Copyright © 2026";

    public string Description =>
        L.Get("FileShare 是一款轻量的局域网文件传输工具，支持设备自动发现、文件 / 文件夹 / 文本与应用传输，并使用 TLS 加密保护数据。");
}
