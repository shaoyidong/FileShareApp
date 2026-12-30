using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Shyd.Prism.Localization;

namespace FileShare.Presentation.Localization;

/// <summary>
/// 应用自带的内置语言包种子（FileShare.Presentation 的嵌入资源 <c>Localization/packs/*.json</c>）。
/// <para>
/// 桌面 Avalonia、桌面 MewUI 与移动端共享同一份语言包，避免三份翻译各自漂移；
/// 框架只提供加载 / 种子 / 合并 / 热重载机制，本类把嵌入资源转成
/// <see cref="BuiltInLanguagePack"/> 种子交给
/// <see cref="Loc.Initialize(string, IEnumerable{BuiltInLanguagePack}?, SourceLanguage?)"/>。
/// </para>
/// </summary>
public static class AppLanguagePacks
{
    /// <summary>应用内置语言包种子（启动时扫描一次）。</summary>
    public static IReadOnlyList<BuiltInLanguagePack> BuiltIn { get; } = ScanEmbeddedPacks();

    private static List<BuiltInLanguagePack> ScanEmbeddedPacks()
    {
        var packs = new List<BuiltInLanguagePack>();
        try
        {
            var assembly = typeof(AppLanguagePacks).Assembly;
            const string marker = ".Localization.packs.";
            foreach (var resource in assembly.GetManifestResourceNames())
            {
                var index = resource.LastIndexOf(marker, StringComparison.Ordinal);
                if (index < 0 || !resource.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var fileName = resource[(index + marker.Length)..];
                using var stream = assembly.GetManifestResourceStream(resource);
                if (stream is null)
                {
                    continue;
                }

                using var reader = new StreamReader(stream);
                packs.Add(new BuiltInLanguagePack(fileName, reader.ReadToEnd()));
            }
        }
        catch (Exception)
        {
            // 扫描失败视为无内置包：数据目录里已有的语言包仍可用
        }

        return packs;
    }
}