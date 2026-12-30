using FileShare.Core.Models;

namespace FileShare.Presentation.Models;

/// <summary>平台无关的 RGB 颜色三元组，供各端 UI 框架转换为原生颜色类型。</summary>
public readonly record struct RgbColor(byte R, byte G, byte B);

/// <summary>
/// 传输状态与方向的语义配色（Avalonia / MAUI / MewUI 共用同一份值，避免各端硬编码色值漂移）。
/// </summary>
public static class TransferPalette
{
    public static readonly RgbColor Completed = new(0x2E, 0xCC, 0x71);
    public static readonly RgbColor Failed = new(0xE7, 0x4C, 0x3C);
    public static readonly RgbColor Transferring = new(0x34, 0x98, 0xDB);
    public static readonly RgbColor Pending = new(0xF3, 0x9C, 0x12);
    public static readonly RgbColor Cancelled = new(0x95, 0xA5, 0xA6);
    public static readonly RgbColor Unknown = new(0x7F, 0x8C, 0x8D);
    public static readonly RgbColor Send = new(0x44, 0x9C, 0x12);
    public static readonly RgbColor Receive = new(0x34, 0x98, 0xDB);

    public static RgbColor ForStatus(TransferStatus status) => status switch
    {
        TransferStatus.Completed => Completed,
        TransferStatus.Failed => Failed,
        TransferStatus.Transferring => Transferring,
        TransferStatus.Pending => Pending,
        TransferStatus.Cancelled => Cancelled,
        _ => Unknown
    };

    public static RgbColor ForDirection(TransferDirection direction) => direction switch
    {
        TransferDirection.Send => Send,
        TransferDirection.Receive => Receive,
        _ => Unknown
    };
}