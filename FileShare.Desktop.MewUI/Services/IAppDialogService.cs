using System.Threading.Tasks;
using FileShare.Core.Models;
using FileShare.Presentation.Models;

namespace FileShare.Desktop.MewUI.Services;

/// <summary>
/// 应用内弹窗入口：按业务语义打开 FileShare 自己的弹窗，不暴露通用弹窗参数/结果模型。
/// </summary>
public interface IAppDialogService
{
    /// <summary>显示「收到文本消息」非模态窗口。</summary>
    void ShowReceivedMessage(string senderName, string message);

    /// <summary>显示「发送文本」模态窗口；取消或关闭返回 null。</summary>
    Task<string?> ShowSendTextAsync(string targetDeviceName);

    /// <summary>显示「接收文件请求」模态确认框；直接关窗返回 null。</summary>
    Task<ReceiveRequestResult?> ShowReceiveRequestAsync(
        FileTransferInfo transfer,
        string senderName,
        string? saveDirectory);

    /// <summary>显示「关于」窗口（已打开时激活现有窗口）。</summary>
    void ShowAbout();
}
