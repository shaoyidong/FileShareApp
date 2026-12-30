namespace FileShare.Presentation.Dialogs;

/// <summary>
/// 弹窗契约：按弹窗聚合名称与入参/出参键常量，独立于具体 ViewModel；
/// 只引用共享契约层的项目也能按名称注册和打开弹窗，不需要引用弹窗 ViewModel 所在项目或类型。
/// </summary>
public static class DialogContracts
{
    /// <summary>「发送文本」弹窗。</summary>
    public static class SendText
    {
        /// <summary>弹窗注册 / 打开名称。</summary>
        public const string Name = "SendText";

        /// <summary>入参：接收方设备名。</summary>
        public const string TargetDeviceName = "targetDeviceName";

        /// <summary>出参：用户输入的文本（取消时不存在）。</summary>
        public const string Text = "text";
    }

    /// <summary>「接收文件请求」弹窗。</summary>
    public static class ReceiveRequest
    {
        /// <summary>弹窗注册 / 打开名称。</summary>
        public const string Name = "ReceiveRequest";

        /// <summary>入参：传输信息。</summary>
        public const string Transfer = "transfer";

        /// <summary>入参：保存目录（空表示按类型自动归类）。</summary>
        public const string SaveDirectory = "saveDirectory";

        /// <summary>入参：发送者名称。</summary>
        public const string SenderName = "senderName";

        /// <summary>出参：用户选择结果（<see cref="Models.ReceiveRequestResult"/>）。</summary>
        public const string Result = "result";
    }

    /// <summary>「收到文本消息」弹窗。</summary>
    public static class MessageReceived
    {
        /// <summary>弹窗注册 / 打开名称。</summary>
        public const string Name = "MessageReceived";

        /// <summary>入参：发送者名称。</summary>
        public const string SenderName = "senderName";

        /// <summary>入参：消息全文。</summary>
        public const string Message = "message";
    }

    /// <summary>「关于」窗口。</summary>
    public static class About
    {
        /// <summary>弹窗注册 / 打开名称。</summary>
        public const string Name = "About";
    }
}