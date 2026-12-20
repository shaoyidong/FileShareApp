using System.Text;

namespace FileShare.LocalSend;

/// <summary>
/// LocalSend 传输层中与「文本消息」相关的编解码规则（从互通宿主拆出的纯函数，便于单测）。
/// 入参均为协议字段原始值，不向应用层暴露 LocalSend.Core 的 DTO 类型。
/// </summary>
public static class LocalSendMessageCodec
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// 判定一个文件项是不是「文本消息」。
    /// <para>
    /// 官方客户端断点实证：发文本消息时 <c>Preview</c> 非空（承载消息正文），
    /// 发文本文件时 <c>Preview</c> 为 null；图片的 Preview 也非空（缩略图），
    /// 因此必须同时满足 <c>FileType</c> 为 <c>text/*</c> 且 <c>Preview</c> 非空。
    /// </para>
    /// </summary>
    public static bool IsTextMessage(string? fileType, string? preview) =>
        !string.IsNullOrEmpty(preview) &&
        (fileType ?? string.Empty).StartsWith("text/", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 解析 Preview 正文：原文优先；仅当它明显是 base64 且解码后是合法 UTF-8 文本时，
    /// 才用 base64 解码结果（兼容个别官方版本把正文按字节编码的做法）。
    /// </summary>
    public static string DecodeMessagePreview(string? preview)
    {
        if (string.IsNullOrEmpty(preview))
        {
            return string.Empty;
        }

        try
        {
            var raw = preview;
            if (raw.Length >= 8 && raw.Length % 4 == 0 && IsBase64Alphabet(raw))
            {
                var bytes = Convert.FromBase64String(raw);
                var decoded = StrictUtf8.GetString(bytes);
                if (!string.IsNullOrWhiteSpace(decoded) &&
                    !decoded.Any(c => char.IsControl(c) && c is not '\r' and not '\n' and not '\t'))
                {
                    return decoded;
                }
            }
        }
        catch (Exception ex) when (ex is FormatException or DecoderFallbackException)
        {
            // 不是合法 base64 / 不是合法 UTF-8：按原文处理
        }

        return preview;
    }

    private static bool IsBase64Alphabet(string value)
    {
        foreach (var c in value)
        {
            if (!(c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '+' or '/' or '='))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>文本消息在传输列表 / 历史里显示的摘要（单行、无路径字符）。</summary>
    public static string MessageSummary(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "文本消息";
        }

        var singleLine = text
            .Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ')
            .Replace('/', ' ').Replace('\\', ' ').Replace(':', ' ').Replace('\0', ' ')
            .Trim();

        return singleLine.Length switch
        {
            0 => "文本消息",
            > 24 => singleLine[..24] + "…",
            _ => singleLine
        };
    }
}
