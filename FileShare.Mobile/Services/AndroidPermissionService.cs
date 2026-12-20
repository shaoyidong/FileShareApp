using FileShare.Core.Services;

using Microsoft.Maui.ApplicationModel;

namespace FileShare.Mobile.Services;

#if ANDROID
using FileShare.Mobile.Platforms.Android;
using System.Runtime.Versioning;

public class AndroidPermissionService : IPermissionService
{
    /// <summary>Android 11+ 可申请「所有文件访问权限」以直接写公共存储目录。</summary>
    public bool SupportsAllFilesAccess => OperatingSystem.IsAndroidVersionAtLeast(30);

    /// <summary>「所有文件访问权限」当前是否已开启。</summary>
    public bool IsAllFilesAccessGranted => AllFilesAccessRequest.IsGranted();

    /// <summary>跳转系统「所有文件访问权限」设置页并等待返回结果。</summary>
    public Task<bool> RequestAllFilesAccessAsync() => AllFilesAccessRequest.RequestAsync();

    public Task<bool> RequestStoragePermissionAsync()
    {
        // Android 11+ 直写公共目录由 MANAGE_EXTERNAL_STORAGE 决定，旧运行时权限已不再授予该能力
        if (SupportsAllFilesAccess)
        {
            return RequestAllFilesAccessAsync();
        }

        return RequestLegacyStoragePermissionAsync();
    }

    public Task<bool> CheckStoragePermissionAsync()
    {
        if (SupportsAllFilesAccess)
        {
            return Task.FromResult(IsAllFilesAccessGranted);
        }

        return CheckLegacyStoragePermissionAsync();
    }

    private static async Task<bool> RequestLegacyStoragePermissionAsync()
    {
        try
        {
            var status = await Permissions.RequestAsync<Permissions.StorageRead>();
            if (status != PermissionStatus.Granted)
            {
                return false;
            }

            status = await Permissions.RequestAsync<Permissions.StorageWrite>();
            if (status != PermissionStatus.Granted)
            {
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is PermissionException or NotSupportedException or InvalidOperationException)
        {
            return false;
        }
    }

    private static async Task<bool> CheckLegacyStoragePermissionAsync()
    {
        try
        {
            var status = await Permissions.CheckStatusAsync<Permissions.StorageRead>();
            if (status != PermissionStatus.Granted)
            {
                return false;
            }

            status = await Permissions.CheckStatusAsync<Permissions.StorageWrite>();
            if (status != PermissionStatus.Granted)
            {
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is PermissionException or NotSupportedException or InvalidOperationException)
        {
            return false;
        }
    }

    public Task<bool> RequestQueryAllPackagesPermissionAsync()
    {
        // QUERY_ALL_PACKAGES权限在Android 11+上需要在AndroidManifest.xml中声明
        // 并且在某些设备上可能需要特殊处理
        // 这里默认返回true，因为我们已经在AndroidManifest.xml中添加了该权限
        return Task.FromResult(true);
    }

    public Task<bool> CheckQueryAllPackagesPermissionAsync()
    {
        // 默认返回true，因为我们已经在AndroidManifest.xml中添加了该权限
        return Task.FromResult(true);
    }

    [SupportedOSPlatform("android23.0")]
    public async Task<bool> RequestInstallPackagePermissionAsync()
    {
        try
        {
            var status = await Permissions.RequestAsync<InstallPackagePermission>();
            if (status != PermissionStatus.Granted)
            {
                return false;
            }

            status = await Permissions.RequestAsync<InstallPackagePermission>();
            if (status != PermissionStatus.Granted)
            {
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is PermissionException or NotSupportedException or InvalidOperationException)
        {
            return false;
        }
    }

    [SupportedOSPlatform("android23.0")]
    public async Task<bool> CheckInstallPackagePermissionAsync()
    {
        try
        {
            var status = await Permissions.CheckStatusAsync<InstallPackagePermission>();
            if (status != PermissionStatus.Granted)
            {
                return false;
            }

            status = await Permissions.CheckStatusAsync<InstallPackagePermission>();
            if (status != PermissionStatus.Granted)
            {
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is PermissionException or NotSupportedException or InvalidOperationException)
        {
            return false;
        }
    }
}

#endif
