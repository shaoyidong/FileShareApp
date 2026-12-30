using System;
using System.IO;
using System.Threading;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using FileShare.Presentation.Helpers;
using FileShare.Presentation.Services;
using Microsoft.Extensions.Logging;

namespace FileShare.Desktop.Services;

/// <inheritdoc cref="IAboutContentServiceBase" />
public sealed class AboutContentService : AboutContentServiceBase<IImage>, IAboutContentService
{
    public AboutContentService(UiThreadDispatcher uiDispatcher, ILogger<AboutContentService>? logger = null)
        : base(uiDispatcher, logger)
    {
    }

    protected override IImage? LoadBuiltinQr()
    {
        try
        {
            using var stream = AssetLoader.Open(new Uri("avares://FileShare.Desktop/Assets/qq-qr.png"));
            return new Bitmap(stream);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    protected override IImage? DecodeImage(byte[] bytes) => new Bitmap(new MemoryStream(bytes));
}