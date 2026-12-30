namespace FileShare.Presentation.Models;

/// <summary>
/// 接收请求的返回值（由接收请求弹窗 ViewModel 产出，调用方消费）。
/// </summary>
/// <param name="Accept">是否接收。</param>
/// <param name="AlwaysAccept">是否把对方加入收藏（以后自动接收）。</param>
public sealed record ReceiveRequestResult(bool Accept, bool AlwaysAccept);