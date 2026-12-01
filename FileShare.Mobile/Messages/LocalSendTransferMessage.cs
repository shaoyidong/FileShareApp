using CommunityToolkit.Mvvm.Messaging.Messages;
using FileShare.LocalSend;

namespace FileShare.Mobile.Messages;

/// <summary>
/// 把 LocalSend 互通层产生的传输状态变更送到主界面（由 Services/LocalSendUiBridge 发出）。
/// </summary>
public class LocalSendTransferMessage : ValueChangedMessage<ExternalTransferUpdate>
{
    public LocalSendTransferMessage(ExternalTransferUpdate update) : base(update)
    {
    }
}
