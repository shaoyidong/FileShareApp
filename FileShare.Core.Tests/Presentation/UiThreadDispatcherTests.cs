using System;
using System.Collections.Generic;
using System.Threading;
using FileShare.Presentation.Helpers;
using Xunit;

namespace FileShare.Core.Tests.Presentation;

public class UiThreadDispatcherTests
{
    [Fact]
    public void Run_ExecutesInline_WhenAlreadyOnUiContext()
    {
        var context = new RecordingSynchronizationContext();
        var previous = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(context);
            var dispatcher = new UiThreadDispatcher(context);
            var executed = false;

            dispatcher.Run(() => executed = true);

            Assert.True(executed);
            Assert.Empty(context.Pending);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [Fact]
    public void Run_PostsToContext_WhenCalledFromOtherThread()
    {
        var context = new RecordingSynchronizationContext();
        var previous = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(null);
            var dispatcher = new UiThreadDispatcher(context);
            var executed = false;

            dispatcher.Run(() => executed = true);

            Assert.False(executed);
            Assert.Single(context.Pending);
            context.Drain();
            Assert.True(executed);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [Fact]
    public async Task InvokeAsync_ReturnsValueOnUiContext()
    {
        var context = new RecordingSynchronizationContext();
        var previous = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(null);
            var dispatcher = new UiThreadDispatcher(context);
            var expected = 0;

            var task = dispatcher.InvokeAsync(() => expected = 42);
            Assert.False(task.IsCompleted);
            context.Drain();

            Assert.Equal(42, expected);
            Assert.Equal(42, await task);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [Fact]
    public void LateBoundContext_QueuesUntilBound_ThenForwardsInOrder()
    {
        var proxy = new LateBoundUiSynchronizationContext();
        var target = new RecordingSynchronizationContext();
        var order = new List<int>();

        proxy.Post(_ => order.Add(1), null);
        proxy.Post(_ => order.Add(2), null);

        Assert.False(proxy.IsBound);
        Assert.Empty(order);
        Assert.Empty(target.Pending);

        proxy.Bind(target);
        Assert.True(proxy.IsBound);
        Assert.Equal(2, target.Pending.Count);

        target.Drain();
#pragma warning disable CA1861 // 不要将常量数组作为参数
        Assert.Equal(new[] { 1, 2 }, order);
#pragma warning restore CA1861 // 不要将常量数组作为参数

        var previous = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(null);
            proxy.Post(_ => order.Add(3), null);
            Assert.Single(target.Pending);
            target.Drain();
#pragma warning disable CA1861 // 不要将常量数组作为参数
            Assert.Equal(new[] { 1, 2, 3 }, order);
#pragma warning restore CA1861 // 不要将常量数组作为参数
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [Fact]
    public void LateBoundContext_SendBeforeBind_Throws()
    {
        var proxy = new LateBoundUiSynchronizationContext();

        Assert.Throws<InvalidOperationException>(() => proxy.Send(_ => { }, null));
    }

    private sealed class RecordingSynchronizationContext : SynchronizationContext
    {
        public List<(SendOrPostCallback Callback, object? State)> Pending { get; } = new();

        public override void Post(SendOrPostCallback d, object? state)
        {
            Pending.Add((d, state));
        }

        public void Drain()
        {
            var items = Pending.ToArray();
            Pending.Clear();
            foreach (var (callback, state) in items)
            {
                callback(state);
            }
        }
    }
}
