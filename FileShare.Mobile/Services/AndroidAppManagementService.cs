using FileShare.Core.Services;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FileShare.Mobile.Services;

#if ANDROID
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.OS;
using FileShare.Mobile.Models;

public class AndroidAppManagementService : IAppManagementService
{
    private readonly Context? _context;
    private readonly PackageManager _packageManager;

    public AndroidAppManagementService()
    {
        _context = Android.App.Application.Context;
        _packageManager = _context?.PackageManager!;
    }

    public async Task<List<InstalledAppInfo>> GetInstalledAppsAsync()
    {
        return await Task.Run(() =>
        {
            var apps = new List<InstalledAppInfo>();
            var packages = _packageManager.GetInstalledPackages(PackageInfoFlags.MetaData);

            foreach (var packageInfo in packages)
            {
                try
                {
                    var appInfo = _packageManager.GetApplicationInfo(packageInfo?.PackageName!, 0);
                    var appName = _packageManager.GetApplicationLabel(appInfo)?.ToString() ?? packageInfo?.PackageName;
                    var isSystemApp = (appInfo.Flags & ApplicationInfoFlags.System) != 0;

                    // 获取APK文件大小
                    long apkSize = 0;
                    var apkPath = appInfo.SourceDir;
                    if (File.Exists(apkPath))
                    {
                        apkSize = new FileInfo(apkPath).Length;
                    }

                    // 获取应用图标
                    ImageSource? imageSource = null;
                    try
                    {
                        var drawable = _packageManager.GetApplicationIcon(appInfo);
                        // 将 Drawable 转换为 Bitmap
                        if (drawable is BitmapDrawable bitmapDrawable)
                        {
                            var bitmap = bitmapDrawable.Bitmap;
                            imageSource = ConvertBitmapToImageSource(bitmap!);
                        }
                        else
                        {
                            // 处理其他类型的 Drawable
                            var bitmap = Bitmap.CreateBitmap(
                                Math.Min(drawable.IntrinsicWidth, 64),
                                Math.Min(drawable.IntrinsicHeight, 64),
                                Bitmap.Config.Argb8888!);

                            var canvas = new Canvas(bitmap);
                            drawable.SetBounds(0, 0, canvas.Width, canvas.Height);
                            drawable.Draw(canvas);

                            imageSource = ConvertBitmapToImageSource(bitmap);
                        }
                    }
                    catch { /* 图标加载失败不阻塞列表：该项以默认图标展示 */ }

                    apps.Add(new InstalledAppInfo
                    {
                        PackageName = packageInfo?.PackageName!,
                        AppName = appName!,
                        VersionName = packageInfo?.VersionName ?? "",
                        ApkSize = apkSize,
                        IsSystemApp = isSystemApp,
                        Icon = imageSource
                    });
                }
                catch { /* 单个应用读取失败（权限受限/包被卸载）时跳过，不影响其余应用 */ }
            }

            // 按应用名称排序
            return apps.OrderBy(a => a.AppName).ToList();
        });
    }

    private ImageSource ConvertBitmapToImageSource(Bitmap bitmap)
    {
        // 保存 bitmap 数据到 byte[]
        byte[] imageData;
        using (var stream = new MemoryStream())
        {
            bitmap.Compress(Bitmap.CompressFormat.Png!, 100, stream);
            imageData = stream.ToArray();
        }

        // 回收 Bitmap 内存
        if (!bitmap.IsRecycled)
        {
            bitmap.Recycle();
        }

        // 在委托内部创建新的 MemoryStream
        return ImageSource.FromStream(() => new MemoryStream(imageData));
    }

    public async Task<string?> GetApkFilePathAsync(string packageName)
    {
        return await Task.Run(() =>
        {
            try
            {
                var appInfo = _packageManager.GetApplicationInfo(packageName, 0);
                return appInfo.SourceDir;
            }
            catch (PackageManager.NameNotFoundException)
            {
                return null;
            }
            catch (Java.Lang.SecurityException)
            {
                return null;
            }
        });
    }

    public async Task<bool> ExtractApkAsync(string packageName, string destinationPath)
    {
        var apkPath = await GetApkFilePathAsync(packageName).ConfigureAwait(false);
        if (string.IsNullOrEmpty(apkPath) || !File.Exists(apkPath))
        {
            return false;
        }

        try
        {
            await Task.Run(() => File.Copy(apkPath, destinationPath, true)).ConfigureAwait(false);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}

#endif
