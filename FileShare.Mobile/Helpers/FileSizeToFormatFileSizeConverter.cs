using FileShare.Presentation;
using System;
using System.Globalization;
using FileShare.Presentation.Helpers;

namespace FileShare.Mobile.Helpers
{
    public class FileSizeToFormatFileSizeConverter : IValueConverter
    {
        public static readonly FileSizeToFormatFileSizeConverter Instance = new();

        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is long fileSize)
            {
                return FileSizeFormatter.Format(fileSize);
            }
            return -1;
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}
