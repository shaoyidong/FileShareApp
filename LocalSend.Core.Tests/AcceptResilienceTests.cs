using System.Net.Sockets;
using LocalSend.Core.Http.Server;
using Xunit;

namespace LocalSend.Core.Tests;

/// <summary>
/// LocalSendServer 的 accept 错误分类守卫：瞬时错误立即重试，其它错误退避。
/// </summary>
public class AcceptResilienceTests
{
    [Theory]
    [InlineData(SocketError.ConnectionAborted)]
    [InlineData(SocketError.ConnectionReset)]
    [InlineData(SocketError.Interrupted)]
    public void IsTransientAcceptError_True_ForConnectionLevelErrors(SocketError error)
    {
        Assert.True(LocalSendServer.IsTransientAcceptError(new SocketException((int)error)));
    }

    [Theory]
    [InlineData(SocketError.AccessDenied)]
    [InlineData(SocketError.NoBufferSpaceAvailable)]
    public void IsTransientAcceptError_False_ForResourceOrUnknownErrors(SocketError error)
    {
        Assert.False(LocalSendServer.IsTransientAcceptError(new SocketException((int)error)));
    }
}
