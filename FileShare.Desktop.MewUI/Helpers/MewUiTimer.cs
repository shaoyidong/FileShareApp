using System;
using Aprillz.MewUI;
using FileShare.Presentation.Services;

namespace FileShare.Desktop.MewUI.Helpers;

/// <summary>基于 MewUI DispatcherTimer 的共享 <see cref="IUiTimer"/> 实现。</summary>
internal sealed class MewUiTimer : IUiTimer
{
    private readonly DispatcherTimer _timer = new();

    public TimeSpan Interval
    {
        get => _timer.Interval;
        set => _timer.Interval = value;
    }

    public event Action? Tick
    {
        add => _timer.Tick += value;
        remove => _timer.Tick -= value;
    }

    public void Start() => _timer.Start();

    public void Stop() => _timer.Stop();

    public void Dispose() => _timer.Stop();
}