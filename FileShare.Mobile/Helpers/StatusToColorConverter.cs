using System;
using System.Globalization;
using FileShare.Core.Models;
using FileShare.Presentation.Models;
using Microsoft.Maui.Converters;
using Microsoft.Maui.Graphics;

namespace FileShare.Mobile.Helpers;

public class StatusToColorConverter : IValueConverter
{
    private static readonly Color CompletedColor = Create(TransferPalette.Completed);
    private static readonly Color FailedColor = Create(TransferPalette.Failed);
    private static readonly Color TransferringColor = Create(TransferPalette.Transferring);
    private static readonly Color PendingColor = Create(TransferPalette.Pending);
    private static readonly Color CancelledColor = Create(TransferPalette.Cancelled);
    private static readonly Color UnknownColor = Create(TransferPalette.Unknown);

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value is TransferStatus status ? status switch
        {
            TransferStatus.Completed => CompletedColor,
            TransferStatus.Failed => FailedColor,
            TransferStatus.Transferring => TransferringColor,
            TransferStatus.Pending => PendingColor,
            TransferStatus.Cancelled => CancelledColor,
            _ => UnknownColor
        } : UnknownColor;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }

    private static Color Create(RgbColor color) => Color.FromRgb(color.R, color.G, color.B);
}