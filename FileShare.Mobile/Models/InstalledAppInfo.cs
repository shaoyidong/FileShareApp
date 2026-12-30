using System;
using FileShare.Presentation.Helpers;
using System.Collections.Generic;
using System.Text;

namespace FileShare.Mobile.Models
{
    /// <summary>
    /// 已安装应用信息
    /// </summary>
    public class InstalledAppInfo
    {
        /// <summary>
        /// 应用包名
        /// </summary>
        public string PackageName { get; set; } = string.Empty;

        /// <summary>
        /// 应用名称
        /// </summary>
        public string AppName { get; set; } = string.Empty;

        /// <summary>
        /// 应用版本
        /// </summary>
        public string VersionName { get; set; } = string.Empty;

        /// <summary>
        /// 应用图标路径
        /// </summary>
        public ImageSource? Icon { get; set; }

        /// <summary>
        /// APK文件大小
        /// </summary>
        public long ApkSize { get; set; }

        /// <summary>
        /// 是否为系统应用
        /// </summary>
        public bool IsSystemApp { get; set; }

        public string FormattedApkSize => FileSizeFormatter.Format(ApkSize);

        /// <summary>列表显示的体积文案（随界面语言变化）。</summary>
        public string ApkSizeText => Localization.L.F("大小: {0}", FormattedApkSize);

        /// <summary>列表显示的版本文案（随界面语言变化）。</summary>
        public string VersionText => Localization.L.F("版本: {0}", VersionName);
    }
}
