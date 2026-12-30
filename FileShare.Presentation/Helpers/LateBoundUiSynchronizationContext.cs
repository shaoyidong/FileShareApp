using System;
using System.Collections.Generic;
using System.Threading;

namespace FileShare.Presentation.Helpers;

/// <summary>
/// 延迟绑定目标上下文的 <see cref="SynchronizationContext"/> 代理。
/// <para>
/// 某些宿主（如 MewUI）在服务容器创建时 UI 线程上下文尚未就绪，服务构造时只能先拿到代理；
/// 等主窗口加载并捕获到真正的 UI 上下文后调用 <see cref="Bind"/>，之前的投递会按顺序补发到真实上下文。
/// </para>
/// </summary>
public sealed class LateBoundUiSynchronizationContext : SynchronizationContext
{
    private readonly Lock _gate = new();
    private readonly Queue<(SendOrPostCallback Callback, object? State)> _pending = new();
    private SynchronizationContext? _target;

    /// <summary>是否已经绑定真实 UI 上下文。</summary>
    public bool IsBound
    {
        get
        {
            lock (_gate)
            {
                return _target is not null;
            }
        }
    }

    /// <summary>绑定真实 UI 上下文；绑定前排队的投递会立即补发。</summary>
    public void Bind(SynchronizationContext target)
    {
        ArgumentNullException.ThrowIfNull(target);

        (SendOrPostCallback Callback, object? State)[] pending;
        lock (_gate)
        {
            if (ReferenceEquals(_target, target))
            {
                return;
            }

            _target = target;
            pending = _pending.ToArray();
            _pending.Clear();
        }

        foreach (var (callback, state) in pending)
        {
            target.Post(callback, state);
        }
    }

    public override void Post(SendOrPostCallback d, object? state)
    {
        ArgumentNullException.ThrowIfNull(d);

        SynchronizationContext? target;
        lock (_gate)
        {
            target = _target;
            if (target is null)
            {
                _pending.Enqueue((d, state));
                return;
            }
        }

        if (SynchronizationContext.Current == target)
        {
            d(state);
            return;
        }

        target.Post(d, state);
    }

    public override void Send(SendOrPostCallback d, object? state)
    {
        ArgumentNullException.ThrowIfNull(d);

        SynchronizationContext? target;
        lock (_gate)
        {
            target = _target;
        }

        if (target is null)
        {
            throw new InvalidOperationException("UI 线程同步上下文尚未就绪");
        }

        if (SynchronizationContext.Current == target)
        {
            d(state);
            return;
        }

        target.Send(d, state);
    }
}
