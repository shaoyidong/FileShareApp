using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using FileShare.Core.Crypto;
using FileShare.Core.Network;
using FileShare.Core.Services;
using FileShare.LocalSend;
using FileShare.LocalSend.Native;
using Microsoft.Extensions.Logging;

namespace FileShare.Cli.Commands;

/// <summary>doctor：检查数据目录、设置、端口、SQLite、TLS 证书与 LocalSend 环境。</summary>
internal static class DoctorCommand
{
    public static Task<int> RunAsync(CliContext ctx)
    {
        ctx.Args.EnsurePositionalCount(0, "fileshare doctor [--port <端口>] [--localsend-port <端口>] [--json]");

        var portOverride = ctx.Args.GetInt("--port", 1, 65535);
        var localSendPortOverride = ctx.Args.GetInt("--localsend-port", 1, 65535);
        var effective = CliSettings.Load(ctx, settings =>
        {
            if (portOverride is not null)
            {
                settings.TransferPort = portOverride.Value;
            }

            if (localSendPortOverride is not null)
            {
                settings.LocalSendPort = localSendPortOverride.Value;
            }
        });
        var settings = effective.Settings;
        var checks = new List<DoctorCheck>();

        // 1. 数据目录可写
        var dataWritable = false;
        var dataMessage = ctx.DataDir;
        try
        {
            Directory.CreateDirectory(ctx.DataDir);
            var probeFile = Path.Combine(ctx.DataDir, ".doctor-write-test");
            File.WriteAllText(probeFile, "ok");
            File.Delete(probeFile);
            dataWritable = true;
            dataMessage = $"可写: {ctx.DataDir}";
        }
        catch (Exception ex)
        {
            dataMessage = $"不可写: {ex.Message}";
        }

        checks.Add(new DoctorCheck { Name = "data-dir", Status = dataWritable ? "ok" : "fail", Message = dataMessage });

        // 2. 设置加载
        checks.Add(new DoctorCheck
        {
            Name = "settings",
            Status = "ok",
            Message = $"{(File.Exists(effective.SettingsFilePath) ? "已加载" : "文件不存在，使用默认值")}: {effective.SettingsFilePath}"
        });

        // 3. SQLite 数据库与设备 ID
        string? deviceId = null;
        var databasePath = Path.Combine(ctx.DataDir, "fileshare.db");
        try
        {
            var database = new DatabaseService(databasePath, ctx.LoggerFactory);
            deviceId = database.GetOrCreateDeviceId();
            checks.Add(new DoctorCheck
            {
                Name = "database",
                Status = string.IsNullOrEmpty(deviceId) ? "fail" : "ok",
                Message = string.IsNullOrEmpty(deviceId) ? "未能读取设备 ID" : $"SQLite 可用，设备 ID: {deviceId}"
            });
        }
        catch (Exception ex)
        {
            checks.Add(new DoctorCheck { Name = "database", Status = "fail", Message = $"SQLite 初始化失败: {ex.Message}" });
        }

        // 4. TLS 证书与指纹库
        var cryptoDir = AppPaths.GetCryptoDirectory();
        try
        {
            var certificate = CryptoManager.Instance.GetX509Certificate2();
            if (certificate is null)
            {
                checks.Add(new DoctorCheck { Name = "tls", Status = "fail", Message = "无法加载或生成 TLS 证书" });
            }
            else
            {
                var fingerprint = Convert.ToHexString(SHA256.HashData(certificate.RawData)).ToLowerInvariant();
                var storePath = Path.Combine(cryptoDir, "fingerprints.txt");
                var trustedCount = new FingerprintStore(storePath).GetTrustedDevices().Count;
                checks.Add(new DoctorCheck
                {
                    Name = "tls",
                    Status = "ok",
                    Message = $"证书就绪（{certificate.Subject}，有效期至 {certificate.NotAfter:yyyy-MM-dd}，指纹 {fingerprint[..16]}…，已信任设备 {trustedCount} 台）"
                });
            }
        }
        catch (Exception ex)
        {
            checks.Add(new DoctorCheck { Name = "tls", Status = "fail", Message = $"TLS 初始化失败: {ex.Message}" });
        }

        // 5. 本机 IPv4 与首选地址
        var localIps = new List<string>();
        string? preferredIp = null;
        try
        {
            foreach (var address in LocalNetworkHelper.GetLocalIPv4Addresses())
            {
                localIps.Add(address.ToString());
            }

            preferredIp = LocalNetworkHelper.GetPreferredIPv4Address();
            checks.Add(new DoctorCheck
            {
                Name = "network",
                Status = localIps.Count > 0 ? "ok" : "warn",
                Message = localIps.Count > 0
                    ? $"本机 IPv4: {string.Join(", ", localIps)}（首选 {preferredIp}）"
                    : $"未枚举到非回环 IPv4 网卡，回退地址: {preferredIp}"
            });
        }
        catch (Exception ex)
        {
            checks.Add(new DoctorCheck { Name = "network", Status = "warn", Message = $"枚举本机网卡失败: {ex.Message}" });
        }

        // 6. 文件传输端口
        var (portOk, portError) = CliServices.CheckTcpPortAvailable(settings.TransferPort);
        checks.Add(new DoctorCheck
        {
            Name = "transfer-port",
            Status = portOk ? "ok" : "fail",
            Message = portOk ? $"TCP {settings.TransferPort} 可用" : $"TCP {settings.TransferPort} 不可用: {portError}"
        });

        // 7. LocalSend 端口与身份
        var (lsPortOk, lsPortError) = CliServices.CheckTcpPortAvailable(settings.LocalSendPort);
        checks.Add(new DoctorCheck
        {
            Name = "localsend-port",
            Status = lsPortOk ? "ok" : settings.LocalSendEnabled ? "fail" : "warn",
            Message = lsPortOk
                ? $"TCP {settings.LocalSendPort} 可用"
                : $"TCP {settings.LocalSendPort} 不可用: {lsPortError}" + (settings.LocalSendEnabled ? string.Empty : "（LocalSend 未启用）")
        });

        var identityPath = Path.Combine(ctx.DataDir, "localsend-identity.json");
        if (File.Exists(identityPath))
        {
            try
            {
                var identity = LocalSendIdentity.LoadOrCreate(identityPath);
                checks.Add(new DoctorCheck
                {
                    Name = "localsend-identity",
                    Status = "ok",
                    Message = $"身份文件有效，指纹 {identity.Fingerprint[..Math.Min(16, identity.Fingerprint.Length)]}…"
                });
            }
            catch (Exception ex)
            {
                checks.Add(new DoctorCheck { Name = "localsend-identity", Status = "warn", Message = $"身份文件损坏: {ex.Message}" });
            }
        }
        else
        {
            checks.Add(new DoctorCheck
            {
                Name = "localsend-identity",
                Status = "ok",
                Message = "尚未创建（首次启用 LocalSend 时自动生成）"
            });
        }

        // 8. Rust FFI 原生桥（可选能力）
        if (LocalSendNativeBridge.TryGetAbiVersion(out var abi))
        {
            checks.Add(new DoctorCheck { Name = "localsend-ffi", Status = "ok", Message = $"已加载 localsend_ffi ABI v{abi}" });
        }
        else
        {
            checks.Add(new DoctorCheck { Name = "localsend-ffi", Status = "ok", Message = "未加载原生库（可选能力，缺少时自动降级）" });
        }

        var ok = checks.All(check => check.Status != "fail");
        var result = new DoctorResult
        {
            Ok = ok,
            Version = CommandCatalog.Version,
            Os = RuntimeInformation.OSDescription,
            Runtime = RuntimeInformation.FrameworkDescription,
            Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            DataDir = ctx.DataDir,
            SettingsPath = effective.SettingsFilePath,
            DatabasePath = databasePath,
            CryptoDir = cryptoDir,
            DeviceId = deviceId,
            LocalIps = localIps,
            PreferredIp = preferredIp,
            Settings = SettingsDto.FromSettings(settings),
            Checks = checks
        };

        ctx.WriteResult(result, CliJsonContext.Default.DoctorResult, RenderHuman);
        return Task.FromResult(ok ? 0 : 1);
    }

    private static void RenderHuman(DoctorResult result)
    {
        Console.WriteLine($"fileshare {result.Version} 环境诊断" + (result.Ok ? "：全部就绪" : "：存在失败项"));
        Console.WriteLine($"OS: {result.Os} | 运行时: {result.Runtime} | 架构: {result.Architecture}");
        Console.WriteLine($"数据目录: {result.DataDir}");
        Console.WriteLine($"设置文件: {result.SettingsPath}");
        Console.WriteLine($"数据库: {result.DatabasePath}");
        Console.WriteLine($"证书目录: {result.CryptoDir}");
        Console.WriteLine();
        foreach (var check in result.Checks)
        {
            var tag = check.Status switch
            {
                "ok" => "OK  ",
                "warn" => "WARN",
                "fail" => "FAIL",
                _ => "INFO"
            };
            Console.WriteLine($"[{tag}] {check.Name,-22} {check.Message}");
        }

        var s = result.Settings;
        Console.WriteLine();
        Console.WriteLine(
            $"当前设置: 名称={s.DeviceName} 类型={s.DeviceType} 端口={s.TransferPort} TLS={s.TlsEnabled} " +
            $"LocalSend={s.LocalSendEnabled}({s.LocalSendPort}) 保存目录={s.SaveDirectory ?? "<按文件类型>"}");
    }
}
