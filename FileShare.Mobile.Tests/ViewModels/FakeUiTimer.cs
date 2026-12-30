using System;
using FileShare.Presentation.Services;

namespace FileShare.Mobile.Tests.ViewModels;

/// <summary>单元测试用无 UI 线程定时器：不会真正触发 Tick，只满足共享基类的构造与释放。</summary>
internal sealed partial class FakeUiTimer : IUiTimer
{
    public TimeSpan Interval { get; set; } = TimeSpan.FromMilliseconds(250);
    public event Action? Tick { add { } remove { } }
    public void Start() { }
    public void Stop() { }
    public void Dispose() { }
}