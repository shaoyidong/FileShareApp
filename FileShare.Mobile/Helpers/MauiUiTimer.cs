using System;
using FileShare.Presentation.Services;
using Microsoft.Maui.Dispatching;

namespace FileShare.Mobile.Helpers;

/// <summary>基于 MAUI DispatcherTimer 的共享 <see cref="IUiTimer"/> 实现。</summary>
internal sealed class MauiUiTimer : IUiTimer
{
    private readonly IDispatcherTimer _timer;
    private Action? _handler;

    public MauiUiTimer()
    {
        var dispatcher = Dispatcher.GetForCurrentThread()
            ?? Application.Current?.Dispatcher
            ?? throw new InvalidOperationException("当前线程没有可用的 MAUI Dispatcher");
        _timer = dispatcher.CreateTimer();
        _timer.IsRepeating = true;
        _timer.Tick += (_, _) => _handler?.Invoke();
    }

    public TimeSpan Interval
    {
        get => _timer.Interval;
        set => _timer.Interval = value;
    }

    public event Action? Tick
    {
        add => _handler += value;
        remove => _handler -= value;
    }

    public void Start() => _timer.Start();

    public void Stop() => _timer.Stop();

    public void Dispose() => _timer.Stop();
}