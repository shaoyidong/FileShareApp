namespace FileShare.Presentation;

/// <summary>
/// 外壳状态栏与 UI 线程切换能力：桌面端 <c>IShellContext</c> 与移动端 <c>IMobileShellContext</c>
/// 的公共部分，供共享视图模型基类使用。
/// </summary>
public interface IShellStatusContext
{
    /// <summary>状态栏/状态文本。</summary>
    string StatusMessage { get; set; }

    /// <summary>把操作投递到 UI 线程执行（异步，不阻塞调用线程）。</summary>
    void RunOnUiThread(Action action);

    /// <summary>把异步操作投递到 UI 线程执行；异常会被观察并记录。</summary>
    void RunOnUiThread(Func<Task> action);
}
