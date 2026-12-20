using FileShare.Core.Models;
using FileShare.Core.Models.Entities;
using FileShare.Core.Services;
using FileShare.LocalSend;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace FileShare.Core.Tests.Presentation;

public class LocalSendHistoryRecorderTests
{
    private static readonly LocalSendPeer Peer = LocalSendPeer.Create(
        "localsend:peer", "Phone", "192.168.1.20", 53317, usesHttps: true, "fp");

    private readonly Mock<IDatabaseService> _database = new();
    private readonly List<ReceiveHistoryEntity> _entities = new();
    private readonly LocalSendHistoryRecorder _recorder;

    public LocalSendHistoryRecorderTests()
    {
        _database
            .Setup(db => db.AddSingleReceiveHistoryAsync(It.IsAny<ReceiveHistoryEntity>()))
            .Callback<ReceiveHistoryEntity>(entity => _entities.Add(entity))
            .ReturnsAsync(true);
        _recorder = new LocalSendHistoryRecorder(
            _database.Object, () => "My Device", NullLogger.Instance, key => "译:" + key);
    }

    [Fact]
    public async Task RecordFileSendAsync_Failure_KeepsSourcePathAndError()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ls-hist-{Guid.NewGuid():N}.jpg");
        await File.WriteAllTextAsync(path, "12345", TestContext.Current.CancellationToken);
        try
        {
            await _recorder.RecordFileSendAsync(path, Peer, TransferStatus.Failed, "连接超时");

            var entity = Assert.Single(_entities);
            Assert.Equal("local-device", entity.SenderId);
            Assert.Equal("My Device", entity.SenderDeviceName);
            Assert.Equal(Peer.DeviceId, entity.PeerId);
            Assert.Equal(Peer.Alias, entity.PeerName);
            Assert.Equal(Path.GetFileName(path), entity.FileName);
            Assert.Equal(5, entity.FileSize);
            Assert.Equal(path, entity.FilePath);
            Assert.Equal(TransferStatus.Failed, entity.Status);
            Assert.Equal("连接超时", entity.ErrorMessage);
            Assert.Equal(TransferDirection.Send, entity.Direction);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task RecordFileSendAsync_Success_HasNoErrorMessage()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ls-hist-{Guid.NewGuid():N}.bin");
        await File.WriteAllTextAsync(path, "abc", TestContext.Current.CancellationToken);
        try
        {
            await _recorder.RecordFileSendAsync(path, Peer, TransferStatus.Completed, "ignored");

            var entity = Assert.Single(_entities);
            Assert.Equal(TransferStatus.Completed, entity.Status);
            Assert.Null(entity.ErrorMessage);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task RecordMessageSendAsync_ReplacesFileSemanticsError_AndClearsOnSuccess()
    {
        await _recorder.RecordMessageSendAsync("hello", Peer, TransferStatus.Failed, "对方拒绝了该文件");
        await _recorder.RecordMessageSendAsync("hello", Peer, TransferStatus.Completed, "不应保留");

        Assert.Equal(2, _entities.Count);
        Assert.Equal("译:文本消息发送失败", _entities[0].ErrorMessage);
        Assert.Equal("hello", _entities[0].Message);
        Assert.Equal(TransferDirection.Send, _entities[0].Direction);
        Assert.Equal(5, _entities[0].FileSize);

        Assert.Null(_entities[1].ErrorMessage);
        Assert.Equal("hello", _entities[1].Message);
    }

    [Fact]
    public async Task RecordIncomingMessageAsync_WritesReceiveEntity()
    {
        await _recorder.RecordIncomingMessageAsync("localsend:sender", "Sender", "你好", "摘要", 6);

        var entity = Assert.Single(_entities);
        Assert.Equal("localsend:sender", entity.PeerId);
        Assert.Equal("Sender", entity.PeerName);
        Assert.Equal("摘要", entity.FileName);
        Assert.Equal(6, entity.FileSize);
        Assert.Equal("你好", entity.Message);
        Assert.Equal(TransferDirection.Receive, entity.Direction);
        Assert.Equal(TransferStatus.Completed, entity.Status);
    }

    [Fact]
    public async Task RecordReceivedFileAsync_WritesReceiveEntity()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"ls-recv-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "photo.png");
        await File.WriteAllTextAsync(path, "123456", TestContext.Current.CancellationToken);
        try
        {
            await _recorder.RecordReceivedFileAsync("localsend:sender", "Sender", dir, path);

            var entity = Assert.Single(_entities);
            Assert.Equal("photo.png", entity.FileName);
            Assert.Equal(6, entity.FileSize);
            Assert.Equal(dir, entity.SavePath);
            Assert.Equal(path, entity.FilePath);
            Assert.Equal(TransferDirection.Receive, entity.Direction);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task DatabaseFailure_IsSwallowed()
    {
        var failing = new Mock<IDatabaseService>();
        failing
            .Setup(db => db.AddSingleReceiveHistoryAsync(It.IsAny<ReceiveHistoryEntity>()))
            .ThrowsAsync(new InvalidOperationException("db down"));
        var recorder = new LocalSendHistoryRecorder(failing.Object, () => "Device", NullLogger.Instance);

        await recorder.RecordIncomingMessageAsync("s", "S", "text", "summary", 4);
        await recorder.RecordMessageSendAsync("text", Peer, TransferStatus.Failed, "err");

        // 不抛异常即通过
        Assert.True(true);
    }

    [Fact]
    public async Task NullDatabase_IsNoOp()
    {
        var recorder = new LocalSendHistoryRecorder(null, () => "Device", NullLogger.Instance);

        await recorder.RecordFileSendAsync("/tmp/none.bin", Peer, TransferStatus.Completed, null);
        await recorder.RecordMessageSendAsync("text", Peer, TransferStatus.Completed, null);
    }
}
