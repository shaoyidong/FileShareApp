using System;
using System.Globalization;
using Avalonia.Media;
using FileShare.Core.Models;
using FileShare.Presentation.Models;

namespace FileShare.Desktop.Converters
{
    public class StatusToColorConverter : Avalonia.Data.Converters.IValueConverter
    {
        public static StatusToColorConverter Instance { get; } = new StatusToColorConverter();

        // 画刷不可变且数量固定，缓存后避免每次绑定刷新都新建画刷。
        private static readonly IBrush CompletedBrush = Create(TransferPalette.Completed);
        private static readonly IBrush FailedBrush = Create(TransferPalette.Failed);
        private static readonly IBrush TransferringBrush = Create(TransferPalette.Transferring);
        private static readonly IBrush PendingBrush = Create(TransferPalette.Pending);
        private static readonly IBrush CancelledBrush = Create(TransferPalette.Cancelled);
        private static readonly IBrush UnknownBrush = Create(TransferPalette.Unknown);

        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            return value is TransferStatus status ? status switch
            {
                TransferStatus.Completed => CompletedBrush,
                TransferStatus.Failed => FailedBrush,
                TransferStatus.Transferring => TransferringBrush,
                TransferStatus.Pending => PendingBrush,
                TransferStatus.Cancelled => CancelledBrush,
                _ => UnknownBrush
            } : UnknownBrush;
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }

        private static SolidColorBrush Create(RgbColor color) => new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B));
    }
}