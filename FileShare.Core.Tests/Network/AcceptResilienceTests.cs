using System.Net.Sockets;
using FileShare.Core.Network;
using Xunit;

namespace FileShare.Core.Tests.Network;

/// <summary>
/// accept 循环的错误分类：只有连接级瞬时错误可以立即重试，其余错误必须退避，
/// 避免监听器异常时空转占满 CPU（与上游 accept_resilience 对齐）。
/// </summary>
public class AcceptResilienceTests
{
    [Theory]
    [InlineData(SocketError.ConnectionAborted)]
    [InlineData(SocketError.ConnectionReset)]
    [InlineData(SocketError.Interrupted)]
    public void IsTransientAcceptError_True_ForConnectionLevelErrors(SocketError error)
    {
        Assert.True(TcpFileTransferService.IsTransientAcceptError(new SocketException((int)error)));
    }

    [Theory]
    [InlineData(SocketError.AccessDenied)]
    [InlineData(SocketError.NetworkUnreachable)]
    [InlineData(SocketError.TimedOut)]
    [InlineData(SocketError.NoBufferSpaceAvailable)]
    public void IsTransientAcceptError_False_ForResourceOrUnknownErrors(SocketError error)
    {
        Assert.False(TcpFileTransferService.IsTransientAcceptError(new SocketException((int)error)));
    }

    [Fact]
    public void IsTransientAcceptError_False_ForNonSocketException()
    {
        Assert.False(TcpFileTransferService.IsTransientAcceptError(new InvalidOperationException("boom")));
    }
}
