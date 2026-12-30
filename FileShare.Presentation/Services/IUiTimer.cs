using System;

namespace FileShare.Presentation.Services;

/// <summary>UI 线程定时器抽象：共享逻辑只关心间隔与 Tick，不依赖具体 UI 框架的 DispatcherTimer。</summary>
public interface IUiTimer : IDisposable
{
    TimeSpan Interval { get; set; }

    event Action? Tick;

    void Start();

    void Stop();
}