using System;
using System.Linq;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileShare.Presentation.Services;
using Shyd.Prism.Localization;
using Shyd.Prism.Mvvm;

namespace FileShare.Presentation.ViewModels;

/// <summary>
/// 关于窗口 ViewModel 的跨端公共逻辑：版本 / 构建日期、动态内容绑定、链接打开与资源释放。
/// 平台端只需提供图片类型和对话框生命周期。
/// </summary>
public abstract partial class AboutViewModelBase<TImage, TService> : ViewModelBase, IDisposable
    where TImage : class
    where TService : IAboutContentService<TImage>
{
    protected readonly TService ContentService;
    private readonly IShellService _shellService;

    public string Title => Loc.Get("关于");

    [ObservableProperty]
    public partial string Developer { get; private set; }

    [ObservableProperty]
    public partial string Copyright { get; private set; }

    [ObservableProperty]
    public partial string Headline { get; private set; }

    [ObservableProperty]
    public partial string Subtitle { get; private set; }

    [ObservableProperty]
    public partial string LinkText { get; private set; }

    /// <summary>已校验过的链接地址（只允许 http/https），空串表示没有链接。</summary>
    [ObservableProperty]
    public partial string LinkUrl { get; private set; }

    [ObservableProperty]
    public partial TImage? QrImage { get; private set; }

    [ObservableProperty]
    public partial bool HasHeadline { get; private set; }

    [ObservableProperty]
    public partial bool HasSubtitle { get; private set; }

    [ObservableProperty]
    public partial bool HasQrImage { get; private set; }

    [ObservableProperty]
    public partial bool HasLink { get; private set; }

    /// <summary>可执行程序集的版本号（去掉编译哈希后缀，构造后不再变化）。</summary>
    public string Version { get; }

    /// <summary>构建日期：编译时由 csproj 以 AssemblyMetadata(BuildDate) 打进程序集。</summary>
    public string BuildDate { get; }

    /// <summary>打开动态链接（http/https，用系统默认浏览器）。</summary>
    public IRelayCommand OpenLinkCommand { get; }

    protected AboutViewModelBase(TService contentService, IShellService shellService)
    {
        ContentService = contentService ?? throw new ArgumentNullException(nameof(contentService));
        _shellService = shellService ?? throw new ArgumentNullException(nameof(shellService));

        Version = ReadVersion();
        BuildDate = ReadBuildDate();

        Developer = string.Empty;
        Copyright = string.Empty;
        Headline = string.Empty;
        Subtitle = string.Empty;
        LinkText = string.Empty;
        LinkUrl = string.Empty;

        OpenLinkCommand = new RelayCommand(OpenLink);

        Apply(ContentService.Current, ContentService.QrImage);

        // 远程配置刷新成功后即时重绑；服务会在 UI 线程触发事件
        ContentService.ContentChanged += OnContentChanged;

        // 每次构造（即每次打开关于窗口）都尝试拉一次最新配置：
        // 改完远程 JSON 后，用户重新打开关于窗口即可看到新内容。
        // 断网 / 超时全部由服务内部静默处理，这里 fire-and-forget 即可。
        _ = ContentService.RefreshAsync(force: true);
    }

    /// <summary>用最新内容刷新全部可绑定属性；enabled=false 时整块动态信息隐藏。</summary>
    public void Apply(AboutContent content, TImage? qrImage)
    {
        Developer = content.Developer ?? string.Empty;
        Copyright = content.Copyright ?? string.Empty;
        Headline = content.Enabled ? content.Headline ?? string.Empty : string.Empty;
        Subtitle = content.Enabled ? content.Subtitle ?? string.Empty : string.Empty;
        LinkText = content.Enabled ? content.LinkText ?? string.Empty : string.Empty;
        LinkUrl = content.Enabled ? SafeHttpUrl(content.LinkUrl) : string.Empty;
        QrImage = content.Enabled ? qrImage : null;

        HasHeadline = !string.IsNullOrWhiteSpace(Headline);
        HasSubtitle = !string.IsNullOrWhiteSpace(Subtitle);
        HasQrImage = QrImage is not null;
        HasLink = !string.IsNullOrWhiteSpace(LinkText) && !string.IsNullOrWhiteSpace(LinkUrl);
    }

    private void OnContentChanged() => Apply(ContentService.Current, ContentService.QrImage);

    public void Dispose() 
    {
        ContentService.ContentChanged -= OnContentChanged;
        GC.SuppressFinalize(this);
    }

    private void OpenLink()
    {
        if (string.IsNullOrWhiteSpace(LinkUrl))
        {
            return;
        }

        try
        {
            _shellService.OpenUrl(LinkUrl);
        }
        catch (Exception)
        {
            // 无默认浏览器 / 受限环境：忽略，链接文本本身仍可读
        }
    }

    private static string SafeHttpUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return string.Empty;
        }

        return value.Trim();
    }

    private static Assembly? ResolveAppAssembly()
    {
        var entry = Assembly.GetEntryAssembly();
        if (HasBuildDate(entry))
        {
            return entry;
        }

        // Android / MAUI 下 GetEntryAssembly() 可能为 null 或指向平台入口程序集，
        // 改为在已加载程序集中查找带有构建日期元数据的主应用程序集。
        return AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(HasBuildDate) ?? entry;
    }

    private static bool HasBuildDate(Assembly? assembly) =>
        assembly?.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Any(a => string.Equals(a.Key, "BuildDate", StringComparison.Ordinal)) == true;

    private static string ReadVersion()
    {
        var version = ResolveAppAssembly()?
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;
        if (string.IsNullOrEmpty(version))
        {
            return "-";
        }

        var plus = version.IndexOf('+');
        return plus > 0 ? version[..plus] : version;
    }

    private static string ReadBuildDate()
    {
        var date = ResolveAppAssembly()?
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => string.Equals(a.Key, "BuildDate", StringComparison.Ordinal))?.Value;
        return string.IsNullOrEmpty(date) ? "-" : date!;
    }
}
