using System;
using System.IO;
using System.Threading;
using Aprillz.MewUI;
using FileShare.Presentation.Helpers;
using FileShare.Presentation.Services;
using Microsoft.Extensions.Logging;

namespace FileShare.Desktop.MewUI.Services;

/// <inheritdoc cref="IAboutContentServiceBase" />
public sealed class AboutContentService : AboutContentServiceBase<ImageSource>, IAboutContentService
{
    private const string BuiltinQrResourceName = "FileShare.Desktop.MewUI.Assets.qq-qr.png";

    public AboutContentService(UiThreadDispatcher uiDispatcher, ILogger<AboutContentService>? logger = null)
        : base(uiDispatcher, logger)
    {
    }

    protected override ImageSource? LoadBuiltinQr()
    {
        try
        {
            var assembly = typeof(AboutContentService).Assembly;
            return assembly.GetManifestResourceInfo(BuiltinQrResourceName) is not null
                ? ImageSource.FromResource(assembly, BuiltinQrResourceName)
                : null;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    protected override ImageSource? DecodeImage(byte[] bytes) => ImageSource.FromBytes(bytes);
}