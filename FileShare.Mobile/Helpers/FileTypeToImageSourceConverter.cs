using FileShare.Core.Common;
using FileShare.Presentation;
using System;
using System.Globalization;
using System.IO;

namespace FileShare.Mobile.Helpers
{
    public class FileTypeToImageSourceConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            string param = parameter as string ?? string.Empty;

            if (value is HistoryItemViewModel item)
            {
                string? fullPath = item.ResolveLocalFile();
                string extension = Path.GetExtension(item.FileName).ToLower();
                bool isImageFile = FileTypeHelper.IsImageFile(extension);
                bool fileExists = fullPath is not null;

                switch (param)
                {
                    case "isImage":
                        return isImageFile && fileExists;
                    case "isIcon":
                        return !isImageFile || !fileExists;
                    default:
                        if (isImageFile && fileExists && fullPath is not null)
                        {
                            try
                            {
                                return new Microsoft.Maui.Controls.ImageSourceConverter().ConvertFrom(fullPath) ?? FluentUI.document_24_regular;
                            }
                            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException
                                                           or NotSupportedException or NotImplementedException
                                                           or IOException or UriFormatException)
                            {
                                // 图片解码失败（格式不支持/文件损坏）时退回文件类型图标
                                return GetFileIconKey(extension);
                            }
                        }
                        else
                        {
                            return GetFileIconKey(extension);
                        }
                }
            }

            return param switch
            {
                "isImage" => false,
                "isIcon" => true,
                _ => FluentUI.document_24_regular,
            };
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }

        private string GetFileIconKey(string extension)
        {
            if (FileTypeHelper.IsImageFile(extension))
            {
                return FluentUI.image_48_regular;
            }
            else if (FileTypeHelper.IsVideoFile(extension))
            {
                return FluentUI.video_48_regular;
            }
            else if (FileTypeHelper.IsAudioFile(extension))
            {
                return FluentUI.music_note_1_24_regular;
            }
            else if (FileTypeHelper.IsDocumentFile(extension))
            {
                return FluentUI.document_48_regular;
            }
            else if (FileTypeHelper.IsCompressedFile(extension))
            {
                return FluentUI.folder_zip_24_regular;
            }            
            else
            {
                return FluentUI.document_48_regular;
            }
        }
    }
}