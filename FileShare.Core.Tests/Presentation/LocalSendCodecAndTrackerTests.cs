using System.Text;
using FileShare.LocalSend;
using Xunit;

namespace FileShare.Core.Tests.Presentation;

public class LocalSendMessageCodecTests
{
    [Theory]
    [InlineData("text/plain", "hello", true)]
    [InlineData("TEXT/HTML", "hello", true)]
    [InlineData("text/plain", null, false)]
    [InlineData("text/plain", "", false)]
    [InlineData("image/png", "preview", false)]
    [InlineData("application/octet-stream", "preview", false)]
    [InlineData(null, "preview", false)]
    public void IsTextMessage_RequiresTextTypeAndNonEmptyPreview(string? fileType, string? preview, bool expected)
    {
        Assert.Equal(expected, LocalSendMessageCodec.IsTextMessage(fileType, preview));
    }

    [Fact]
    public void DecodeMessagePreview_HandlesEmptyPlainAndBase64Utf8()
    {
        Assert.Equal(string.Empty, LocalSendMessageCodec.DecodeMessagePreview(null));
        Assert.Equal(string.Empty, LocalSendMessageCodec.DecodeMessagePreview(""));

        Assert.Equal("hello 世界", LocalSendMessageCodec.DecodeMessagePreview("hello 世界"));

        var base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("编码后的消息"));
        Assert.Equal("编码后的消息", LocalSendMessageCodec.DecodeMessagePreview(base64));
    }

    [Fact]
    public void DecodeMessagePreview_KeepsOriginal_WhenBase64DecodesToBinary()
    {
        // 8 字节二进制控制字符：解码后不是合法文本，应回退原文
        var base64 = Convert.ToBase64String(new byte[] { 0, 1, 2, 3, 4, 5, 6, 7 });

        Assert.Equal(base64, LocalSendMessageCodec.DecodeMessagePreview(base64));
    }

    [Fact]
    public void DecodeMessagePreview_KeepsOriginal_WhenNotBase64()
    {
        Assert.Equal("不是 base64 的文本!", LocalSendMessageCodec.DecodeMessagePreview("不是 base64 的文本!"));
        Assert.Equal("4411", LocalSendMessageCodec.DecodeMessagePreview("4411"));
    }

    [Fact]
    public void MessageSummary_SanitizesAndTruncates()
    {
        Assert.Equal("文本消息", LocalSendMessageCodec.MessageSummary(null));
        Assert.Equal("文本消息", LocalSendMessageCodec.MessageSummary("   "));
        Assert.Equal("hello", LocalSendMessageCodec.MessageSummary("  hello  "));

        var sanitized = LocalSendMessageCodec.MessageSummary("a/b\\c:d\r\ne\tf");
        Assert.DoesNotContain('/', sanitized);
        Assert.DoesNotContain('\\', sanitized);
        Assert.DoesNotContain(':', sanitized);
        Assert.DoesNotContain('\n', sanitized);
        Assert.DoesNotContain('\t', sanitized);

        var longText = new string('x', 40);
        var summary = LocalSendMessageCodec.MessageSummary(longText);
        Assert.EndsWith("…", summary);
        Assert.Equal(25, summary.Length);
    }
}

public class LocalSendPeerTrackerTests
{
    private static LocalSendPeer Peer(string id, string alias = "Peer") =>
        LocalSendPeer.Create(id, alias, "192.168.1.20", 53317, usesHttps: true, "fp-" + id);

    [Fact]
    public void AddAndTouch_TrackPresence()
    {
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var tracker = new LocalSendPeerTracker(() => now);
        var peer = Peer("localsend:a");

        tracker.Touch("key");
        Assert.True(tracker.Add("key", peer));
        Assert.False(tracker.Add("key", peer)); // 已存在
        Assert.True(tracker.ContainsKey("key"));
        Assert.Same(peer, Assert.Single(tracker.All));
    }

    [Fact]
    public void RemoveExpired_RemovesOnlyStalePeers_AndReportsThem()
    {
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var tracker = new LocalSendPeerTracker(() => now);
        var stale = Peer("localsend:stale");
        var fresh = Peer("localsend:fresh");
        tracker.Touch("stale");
        tracker.Add("stale", stale);
        now = now.AddSeconds(30);
        tracker.Touch("fresh");
        tracker.Add("fresh", fresh);

        now = now.AddSeconds(40); // stale 已 70 秒未出现，fresh 仅 40 秒
        var removed = tracker.RemoveExpired(TimeSpan.FromSeconds(60));

        Assert.Same(stale, Assert.Single(removed));
        Assert.False(tracker.ContainsKey("stale"));
        Assert.True(tracker.ContainsKey("fresh"));
        Assert.Same(fresh, Assert.Single(tracker.All));
    }

    [Fact]
    public void Clear_RemovesEverything()
    {
        var tracker = new LocalSendPeerTracker();
        tracker.Touch("k");
        tracker.Add("k", Peer("localsend:a"));

        tracker.Clear();

        Assert.False(tracker.ContainsKey("k"));
        Assert.Empty(tracker.All);
    }
}
