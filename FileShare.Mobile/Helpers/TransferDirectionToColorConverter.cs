using System;
using System.Globalization;
using FileShare.Core.Models;
using FileShare.Presentation.Models;

namespace FileShare.Mobile.Helpers
{
    class TransferDirectionToColorConverter : IValueConverter
    {
        private static readonly Color SendColor = Create(TransferPalette.Send);
        private static readonly Color ReceiveColor = Create(TransferPalette.Receive);
        private static readonly Color UnknownColor = Create(TransferPalette.Unknown);

        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            return value is TransferDirection direction ? direction switch
            {
                TransferDirection.Send => SendColor,
                TransferDirection.Receive => ReceiveColor,
                _ => UnknownColor
            } : UnknownColor;
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }

        private static Color Create(RgbColor color) => Color.FromRgb(color.R, color.G, color.B);
    }
}