using FileShare.Presentation;
using FileShare.Presentation.Abstractions;

namespace FileShare.Mobile.ViewModels;

/// <summary>
/// 首页外壳能力：子视图模型借此更新状态文本。
/// 由 <see cref="MainPageViewModel"/> 实现，避免子视图模型反向依赖页面视图模型。
/// <para>
/// 与桌面端一致：这里用同步接口而不是消息总线，因为这些是「子视图模型 → 页面」的
/// 一次性命令（接收方唯一、需要即时生效、进度更新频率高）；消息总线只用于广播场景
/// （<c>LocalSendTransferMessage</c>、<c>AppSelectedMessage</c>）。
/// 具体成员由共享的 <see cref="IShellStatusContext"/> 定义。
/// </para>
/// </summary>
public interface IMobileShellContext : IShellStatusContext
{
}
