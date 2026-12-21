namespace FileShare.LocalSend;

/// <summary>
/// LocalSend 适配层使用的 UI 桥（保留此别名以兼容既有注入点）。
/// 通知 / 文案 / 接收确认 / 传输列表同步的通用能力定义在 <see cref="IAppUiBridge"/>；
/// 发送方取消待确认请求由互通层上报 <see cref="ExternalTransferUpdate"/>（Cancelled + 原因）表达，
/// 界面按各自能力呈现（移动端 toast、桌面端状态栏等）。
/// </summary>
public interface ILocalSendUiBridge : IAppUiBridge
{
}
