using System;
using System.IO;
using System.Threading;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.Controls;
using FileShare.Presentation.Helpers;
using FileShare.Presentation.Services;

namespace FileShare.Mobile.Services;

/// <summary>移动端关于内容服务契约（MAUI ImageSource）。</summary>
public interface IAboutContentService : IAboutContentService<ImageSource>
{
}

/// <summary>
/// 移动端关于内容服务：复用 <see cref="AboutContentServiceBase{TImage}"/> 的
/// 「内置默认 → 数据目录 about.json → 远程 about.json」三级加载与二维码缓存逻辑。
/// </summary>
public sealed class AboutContentService : AboutContentServiceBase<ImageSource>, IAboutContentService
{
    private const string BuiltinQrResourceName = "FileShare.Mobile.Assets.qq-qr.png";

    public AboutContentService(UiThreadDispatcher uiDispatcher, ILogger<AboutContentService>? logger = null)
        : base(uiDispatcher, logger)
    {
    }

    protected override ImageSource? LoadBuiltinQr()
    {
        var assembly = typeof(AboutContentService).Assembly;
        if (assembly.GetManifestResourceInfo(BuiltinQrResourceName) is null)
        {
            return null;
        }

        return ImageSource.FromStream(() => assembly.GetManifestResourceStream(BuiltinQrResourceName)
            ?? Stream.Null);
    }

    protected override ImageSource? DecodeImage(byte[] bytes) =>
        ImageSource.FromStream(() => new MemoryStream(bytes, writable: false));
}