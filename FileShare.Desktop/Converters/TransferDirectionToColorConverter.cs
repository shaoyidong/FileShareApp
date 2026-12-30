using System;
using System.Globalization;
using Avalonia.Media;
using FileShare.Core.Models;
using FileShare.Presentation.Models;

namespace FileShare.Desktop.Converters
{
    public class TransferDirectionToColorConverter : Avalonia.Data.Converters.IValueConverter
    {
        public static TransferDirectionToColorConverter Instance { get; } = new TransferDirectionToColorConverter();

        private static readonly IBrush SendBrush = Create(TransferPalette.Send);
        private static readonly IBrush ReceiveBrush = Create(TransferPalette.Receive);
        private static readonly IBrush UnknownBrush = Create(TransferPalette.Unknown);

        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            return value is TransferDirection direction ? direction switch
            {
                TransferDirection.Send => SendBrush,
                TransferDirection.Receive => ReceiveBrush,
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