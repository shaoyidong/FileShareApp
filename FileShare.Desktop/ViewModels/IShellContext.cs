using FileShare.Presentation;

namespace FileShare.Desktop.ViewModels;

/// <summary>
/// 主界面外壳能力：子视图模型借此更新状态栏文本、把回调切回 UI 线程、激活主窗口。
/// 由 <see cref="MainViewModel"/> 实现，避免子视图模型反向依赖具体的外壳类型。
/// <para>
/// 状态栏与 UI 线程能力来自共享的 <see cref="IShellStatusContext"/>（与移动端一致）；
/// 这里刻意用同步接口而不是消息总线：这些调用是「子视图模型 → 外壳」的一次性命令
/// （有明确的接收方、需要即时生效、传输进度场景下调用频率很高），
/// 用 <c>WeakReferenceMessenger</c> 会丢掉编译期检查、增加每次调用的分配与弱表查找，
/// 也看不出到底谁在改状态栏。消息总线仍用于真正的广播场景
/// （<c>ExternalTransferUpdate</c>、<c>LocalSendTransferMessage</c> 等）。
/// </para>
/// </summary>
public interface IShellContext : IShellStatusContext
{
    /// <summary>把主窗口唤到前台（通知卡片点击、托盘恢复共用）。</summary>
    void ActivateMainWindow();
}
