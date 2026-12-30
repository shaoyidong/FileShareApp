using FileShare.Core.Common;
using FileShare.Presentation;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using FileShare.Presentation.ViewModels;

namespace FileShare.Mobile.Helpers
{
    public class FileTypeToImageSourceConverter : IValueConverter
    {
        /// <summary>
        /// 同一条历史记录在列表模板里会触发多次绑定（预览是否显示、图标是否显示、预览图源、图标字形）。
        /// 解析路径 / 检查文件存在 / 创建预览图源只做一次，避免每次筛选切换重建卡片时反复访问文件系统。
        /// 使用弱引用表，历史条目回收后缓存随之释放。
        /// </summary>
        private sealed class ItemVisualInfo
        {
            public string? FullPath { get; init; }
            public string? ContentUri { get; init; }
            public bool IsImageFile { get; init; }
            public bool HasImagePreview { get; init; }
            public string Glyph { get; init; } = string.Empty;
            public Microsoft.Maui.Controls.ImageSource? PreviewSource { get; set; }
        }

        private static readonly ConditionalWeakTable<HistoryItemViewModel, ItemVisualInfo> Cache = new();

        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is not HistoryItemViewModel item)
            {
                string param = parameter as string ?? string.Empty;
                return param switch
                {
                    "isImage" => false,
                    "isIcon" => true,
                    "glyph" => FluentUI.document_24_regular,
                    _ => null,
                };
            }

            var info = Cache.GetValue(item, CreateInfo);
            string mode = parameter as string ?? "preview";

            return mode switch
            {
                "isImage" => info.HasImagePreview,
                "isIcon" => !info.HasImagePreview,
                "glyph" => info.Glyph,
                _ => GetPreviewSource(info),
            };
        }

        private static ItemVisualInfo CreateInfo(HistoryItemViewModel item)
        {
            string? fullPath = item.ResolveLocalFile();
            string? contentUri = HistoryContentUri.IsContentUri(item.FilePath) ? item.FilePath : null;
            string extension = Path.GetExtension(item.FileName).ToLowerInvariant();
            bool isImageFile = FileTypeHelper.IsImageFile(extension);
            bool fileExists = fullPath is not null || contentUri is not null;

            return new ItemVisualInfo
            {
                FullPath = fullPath,
                ContentUri = contentUri,
                IsImageFile = isImageFile,
                HasImagePreview = isImageFile && fileExists,
                Glyph = GetFileIconKey(extension),
            };
        }

        private static Microsoft.Maui.Controls.ImageSource? GetPreviewSource(ItemVisualInfo info)
        {
            if (!info.HasImagePreview)
            {
                return null;
            }

            if (info.PreviewSource is not null)
            {
                return info.PreviewSource;
            }

            try
            {
#if ANDROID
                if (info.ContentUri is not null)
                {
                    var uri = Android.Net.Uri.Parse(info.ContentUri)!;
                    info.PreviewSource = Microsoft.Maui.Controls.ImageSource.FromStream(() =>
                        Android.App.Application.Context.ContentResolver?.OpenInputStream(uri));
                    return info.PreviewSource;
                }
#endif
                if (info.FullPath is not null)
                {
                    info.PreviewSource = Microsoft.Maui.Controls.ImageSource.FromFile(info.FullPath);
                    return info.PreviewSource;
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException
                                           or NotSupportedException or NotImplementedException
                                           or IOException or UriFormatException)
            {
                // 图片解码失败（格式不支持/文件损坏）时退回文件类型图标
            }

            info.PreviewSource = null;
            return null;
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }

        private static string GetFileIconKey(string extension)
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