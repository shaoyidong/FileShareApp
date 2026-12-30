using System.Net;
using LocalSend.Core.Http.Server.Common;
using LocalSend.Core.Util;
using Xunit;

namespace LocalSend.Core.Tests;

public class PinCheckerTests
{
    private static readonly IPAddress Ip = IPAddress.Parse("192.168.1.5");
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly LruCache<IPAddress, uint> _attempts = new(16);

    [Fact]
    public async Task NoRequiredPin_AlwaysPasses()
    {
        await PinChecker.CheckPinAsync(null, _lock, _attempts, new Dictionary<string, string>(), Ip);

        Assert.Equal(0, _attempts.Count);
    }

    [Fact]
    public async Task MissingPin_ThrowsUnauthorized_AndCountsAttempt()
    {
        var error = await Assert.ThrowsAsync<AppError>(() =>
            PinChecker.CheckPinAsync("1234", _lock, _attempts, new Dictionary<string, string>(), Ip));

        Assert.Equal(HttpStatusCode.Unauthorized, error.Status);
        Assert.Equal("PIN required", error.Detail);
        Assert.Equal(1u, _attempts.Peek(Ip));
    }

    [Fact]
    public async Task WrongPin_ThrowsUnauthorizedWithInvalidMessage()
    {
        var query = new Dictionary<string, string> { ["pin"] = "0000" };

        var error = await Assert.ThrowsAsync<AppError>(() =>
            PinChecker.CheckPinAsync("1234", _lock, _attempts, query, Ip));

        Assert.Equal(HttpStatusCode.Unauthorized, error.Status);
        Assert.Equal("Invalid PIN", error.Detail);
        Assert.Equal(1u, _attempts.Peek(Ip));
    }

    [Fact]
    public async Task CorrectPin_Passes_AndResetsAttempts()
    {
        var wrong = new Dictionary<string, string> { ["pin"] = "0000" };
        await Assert.ThrowsAsync<AppError>(() =>
            PinChecker.CheckPinAsync("1234", _lock, _attempts, wrong, Ip));

        var correct = new Dictionary<string, string> { ["pin"] = "1234" };
        await PinChecker.CheckPinAsync("1234", _lock, _attempts, correct, Ip);

        Assert.Equal(0u, _attempts.Peek(Ip));
    }

    [Fact]
    public async Task ExceedingMaxAttempts_ReturnsTooManyRequests()
    {
        var wrong = new Dictionary<string, string> { ["pin"] = "0000" };
        for (var i = 0; i < PinChecker.MaxPinAttempts; i++)
        {
            await Assert.ThrowsAsync<AppError>(() =>
                PinChecker.CheckPinAsync("1234", _lock, _attempts, wrong, Ip));
        }

        var error = await Assert.ThrowsAsync<AppError>(() =>
            PinChecker.CheckPinAsync("1234", _lock, _attempts, new Dictionary<string, string> { ["pin"] = "1234" }, Ip));

        Assert.Equal(HttpStatusCode.TooManyRequests, error.Status);
    }
}
