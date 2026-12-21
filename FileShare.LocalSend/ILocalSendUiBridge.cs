namespace FileShare.LocalSend;

/// <summary>
/// LocalSend 适配层使用的 UI 桥（保留此别名以兼容既有注入点）。
/// 通知 / 文案 / 接收确认 / 传输列表同步的通用能力定义在 <see cref="IAppUiBridge"/>。
/// </summary>
public interface ILocalSendUiBridge : IAppUiBridge
{
    /// <summary>
    /// 发送端在接收确认前取消 / 断开：撤销该请求的等待状态，界面应变为不可交互。
    /// </summary>
    /// <param name="requestId"><see cref="ExternalReceiveRequest.RequestId"/>。</param>
    void CancelReceiveRequest(string requestId);
}
