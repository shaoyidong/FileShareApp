namespace LocalSend.Core;

/// <summary>
/// LocalSend 协议公共常量（默认端口、组播组、宣告版本与 API 路径），
/// 与官方 Rust/Dart 实现保持一致，避免端口 / 版本号 / 路由字符串在多个文件里各写一份。
/// </summary>
public static class LocalSendProtocol
{
    /// <summary>官方默认 HTTP 服务与组播端口。</summary>
    public const int DefaultPort = 53317;

    /// <summary>组播发现的默认组地址（224.0.0.167）。</summary>
    public const string MulticastGroup = "224.0.0.167";

    /// <summary>
    /// FileShare 互通层在 register / 组播宣告中声明的协议版本。
    /// </summary>
    public const string AnnounceVersion = "2.3";

    /// <summary>v2 服务端实现的协议版本（与官方 v2 路由一致）。</summary>
    public const string ServerVersion = "2.1";

    /// <summary>所有 API 路径的公共前缀。</summary>
    public const string ApiPrefix = "/api/localsend";

    /// <summary>v2 API 前缀。</summary>
    public const string V2Prefix = ApiPrefix + "/v2";

    /// <summary>v3 API 前缀。</summary>
    public const string V3Prefix = ApiPrefix + "/v3";

    // ---- 客户端拼接用的相对路径（TargetUrl 会自动补 /api/localsend/{v2|v3}） ----

    public const string PathRegister = "/register";
    public const string PathInfo = "/info";
    public const string PathPrepareUpload = "/prepare-upload";
    public const string PathUpload = "/upload";
    public const string PathCancel = "/cancel";
    public const string PathPrepareDownload = "/prepare-download";
    public const string PathDownload = "/download";
    public const string PathShow = "/show";
    public const string PathNonce = "/nonce";

    // ---- 服务端路由匹配用的完整路径 ----

    public const string V2Register = V2Prefix + PathRegister;
    public const string V2Info = V2Prefix + PathInfo;
    public const string V2PrepareUpload = V2Prefix + PathPrepareUpload;
    public const string V2Upload = V2Prefix + PathUpload;
    public const string V2Cancel = V2Prefix + PathCancel;
    public const string V2PrepareDownload = V2Prefix + PathPrepareDownload;
    public const string V2Download = V2Prefix + PathDownload;
    public const string V2Show = V2Prefix + PathShow;

    public const string V3Nonce = V3Prefix + PathNonce;
    public const string V3Register = V3Prefix + PathRegister;
    public const string V3PrepareUpload = V3Prefix + PathPrepareUpload;
    public const string V3Upload = V3Prefix + PathUpload;
    public const string V3Cancel = V3Prefix + PathCancel;
}
