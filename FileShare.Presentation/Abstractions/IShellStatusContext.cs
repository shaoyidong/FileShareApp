namespace FileShare.Presentation.Abstractions;

/// <summary>
/// 外壳状态栏能力：桌面端 <c>IShellContext</c> 与移动端 <c>IMobileShellContext</c>
/// 的公共部分，供共享视图模型基类更新状态文本。
/// UI 线程调度由单独的 <see cref="Helpers.UiThreadDispatcher"/> 注入，不再通过外壳接口转发。
/// </summary>
public interface IShellStatusContext
{
    /// <summary>状态栏/状态文本。</summary>
    string StatusMessage { get; set; }
}
