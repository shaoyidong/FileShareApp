namespace FileShare.Presentation.Helpers;

/// <summary>
/// 文件大小的显示格式化（如 <c>1.2MB</c> / <c>1MB</c>）。桌面端、移动端与历史页共用同一实现。
/// 小数位使用 <c>0.#</c>：整数不补 <c>.0</c>，非整数保留一位小数。
/// </summary>
public static class FileSizeFormatter
{
    private static readonly string[] Suffixes = { "B", "KB", "MB", "GB", "TB" };

    /// <summary>把字节数格式化为带单位的字符串。</summary>
    public static string Format(long size, bool spaceBeforeUnit = false)
    {
        var index = 0;
        double value = size;

        while (value >= 1024 && index < Suffixes.Length - 1)
        {
            value /= 1024;
            index++;
        }

        return spaceBeforeUnit
            ? $"{value:0.#} {Suffixes[index]}"
            : $"{value:0.#}{Suffixes[index]}";
    }
}
