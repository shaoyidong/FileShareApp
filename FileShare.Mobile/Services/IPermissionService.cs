namespace FileShare.Mobile.Services;

/// <summary>
/// 权限管理服务接口
/// </summary>
public interface IPermissionService
{
    /// <summary>
    /// 请求存储权限
    /// </summary>
    /// <returns>是否获得权限</returns>
    Task<bool> RequestStoragePermissionAsync();
    
    /// <summary>
    /// 检查是否有存储权限
    /// </summary>
    /// <returns>是否有权限</returns>
    Task<bool> CheckStoragePermissionAsync();

    /// <summary>
    /// 当前平台是否支持「所有文件访问权限」（Android 11+）。
    /// 该权限用于把接收文件直接写入公共相册 / 下载目录。
    /// </summary>
    bool SupportsAllFilesAccess { get; }

    /// <summary>「所有文件访问权限」当前是否已开启。</summary>
    bool IsAllFilesAccessGranted { get; }

    /// <summary>
    /// 跳转系统「所有文件访问权限」设置页并等待用户返回；返回值为返回时的真实权限状态。
    /// 不支持的平台直接返回 <c>false</c>。
    /// </summary>
    Task<bool> RequestAllFilesAccessAsync();
    
    /// <summary>
    /// 请求查询所有应用权限（Android）
    /// </summary>
    /// <returns>是否获得权限</returns>
    Task<bool> RequestQueryAllPackagesPermissionAsync();
    
    /// <summary>
    /// 检查是否有查询所有应用权限（Android）
    /// </summary>
    /// <returns>是否有权限</returns>
    Task<bool> CheckQueryAllPackagesPermissionAsync();

    /// <summary>
    /// 请求安装应用权限
    /// </summary>
    /// <returns></returns>
    Task<bool> RequestInstallPackagePermissionAsync();

    /// <summary>
    /// 检查是否有安装应用权限
    /// </summary>
    /// <returns></returns>
    Task<bool> CheckInstallPackagePermissionAsync();
}
