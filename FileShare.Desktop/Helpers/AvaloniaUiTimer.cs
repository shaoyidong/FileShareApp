using System;
using Avalonia.Threading;
using FileShare.Presentation.Services;

namespace FileShare.Desktop.Helpers;

/// <summary>基于 Avalonia DispatcherTimer（Background 优先级）的共享 <see cref="IUiTimer"/> 实现。</summary>
internal sealed class AvaloniaUiTimer : IUiTimer
{
    private readonly DispatcherTimer _timer;
    private Action? _handler;

    public AvaloniaUiTimer()
    {
        _timer = new DispatcherTimer(DispatcherPriority.Background);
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