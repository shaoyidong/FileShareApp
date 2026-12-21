using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text;
using FileShare.Core.Services;

namespace FileShare.Desktop.Helpers
{
    /// <summary>
    /// 启动早期的原生库引导：把内嵌在程序集里的原生库解压到数据目录 native/ 并逐个加载。
    /// 必须在 DI、日志与 Avalonia 初始化之前调用。
    /// </summary>
    internal static class NativeLibraryBootstrapper
    {
        /// <summary>
        /// 提取并加载当前平台的全部原生库；个别库加载失败只记录到 load_log.txt，不阻断启动。
        /// </summary>
        public static void ExtractAndLoad()
        {
            var dataDirectory = AppPaths.GetDataDirectory();

            // 原生库加载的日志统一记在这一个文件里（含异常），不再单独生成 NativeLibError.txt
            var logPath = Path.Combine(dataDirectory, "load_log.txt");

            try
            {
                // 原生库是应用每次启动都要用的运行时依赖，不是临时文件：
                // 统一放在应用自己的数据目录下（Windows 为 %APPDATA%\<应用名>，
                // Linux 为 ~/.config/<应用名>），既不会被系统清理临时目录时删掉，
                // 也不会把一堆 .so 散落在程序安装目录里。
                var nativeDir = Path.Combine(dataDirectory, "native");
                Directory.CreateDirectory(nativeDir);

                var assembly = Assembly.GetExecutingAssembly();

                // 获取所有嵌入式资源
                var allResourceNames = assembly.GetManifestResourceNames();

                // 查找当前平台的Native库
                var nativeResources = allResourceNames
                    .Where(name => name.EndsWith(".dll") || name.EndsWith(".so") || name.EndsWith(".dylib"))
                    .ToList();

                // 定义在Linux上需要排除提取的库（使用纯文件名）
                var excludedOnLinux = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "libe_sqlite3.so"   // 走系统 libsqlite3，解压自带版本反而会和系统库冲突
                };

                var allLoaded = TryExtractAndLoadInto(
                    nativeDir, logPath, assembly, allResourceNames, nativeResources, excludedOnLinux);

                if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                {
                    // native/ 不在 .NET 默认探测路径里，P/Invoke 按名找库会落空，
                    // 挂一个兜底解析器把它们指过去。
                    RegisterUnixNativeLibraryFallback(nativeDir);
                }

                if (!allLoaded)
                {
                    Console.Error.WriteLine($"[Native] 部分原生库加载失败，详见 {logPath}");
                }
            }
            catch (Exception ex)
            {
                AppendNativeErrorToLoadLog(logPath, ex);
                throw;
            }
        }

        /// <summary>
        /// 把原生库加载异常追加到 <c>load_log.txt</c> 末尾——不单独生成 NativeLibError.txt，
        /// 排查时只需要看这一个文件。
        /// </summary>
        /// <remarks>
        /// 这里发生在 Serilog 初始化之前，所以不能用应用日志；数据目录都写不了时退到 stderr，
        /// 至少让控制台/终端能看到原因。
        /// </remarks>
        private static void AppendNativeErrorToLoadLog(string logPath, Exception ex)
        {
            var content = $"\n===== FAILED at {DateTime.Now:yyyy-MM-dd HH:mm:ss} =====\n" +
                          $"{ex}\n{ex.StackTrace}\n";

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
                File.AppendAllText(logPath, content);
            }
            catch (Exception logEx) when (logEx is IOException or UnauthorizedAccessException or ArgumentException
                                              or NotSupportedException or System.Security.SecurityException)
            {
                try
                {
                    Console.Error.WriteLine(content);
                }
                catch (Exception stderrEx) when (stderrEx is IOException or ObjectDisposedException)
                {
                    // 连 stderr 都写不了就没别的办法了
                }
            }
        }

        /// <summary>
        /// 把嵌入式原生库解压到 <paramref name="nativeDir"/> 并逐个按全路径加载，
        /// 过程写进 <paramref name="logPath"/>。
        /// </summary>
        /// <returns>全部加载成功返回 true；有库加载失败返回 false（应用仍会继续启动，交由上层回退软件渲染）。</returns>
        private static bool TryExtractAndLoadInto(
            string nativeDir,
            string logPath,
            Assembly assembly,
            string[] allResourceNames,
            List<string> nativeResources,
            HashSet<string> excludedOnLinux)
        {
            File.WriteAllText(logPath, $"Starting extraction at {DateTime.Now}\n");
            File.AppendAllText(logPath, $"Native dir: {nativeDir}\n");
            File.AppendAllText(logPath, $"Total embedded resources: {allResourceNames.Length}\n");

            foreach (var name in allResourceNames)
            {
                File.AppendAllText(logPath, $"Resource: {name}\n");
            }

            File.AppendAllText(logPath, $"Found {nativeResources.Count} native resources\n");

            // Linux 上 SQLite 用系统库：先建好软链，后面跳过解压时才有可加载的目标
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                SqliteLibraryLinker.EnsureSystemSqliteLink(nativeDir);
            }

            var extractionTimer = Stopwatch.StartNew();
            int written = 0, skipped = 0;
            var allLoaded = true;

            // 先取每个内嵌库的长度（只读资源长度，不读内容，开销可忽略）。
            var resourceLengths = new List<(string Name, long Length)>(nativeResources.Count);
            foreach (var resourceName in nativeResources)
            {
                using var stream = assembly.GetManifestResourceStream(resourceName);
                if (stream == null)
                {
                    File.AppendAllText(logPath, $"ERROR: Stream is null for {resourceName}\n");
                    allLoaded = false;
                    continue;
                }

                resourceLengths.Add((resourceName, stream.Length));
            }

            // 版本戳 = 构建身份（程序集 MVID）+ 每个内嵌库的名字/长度。
            // 命中且磁盘文件长度都对得上时跳过逐字节比对——那是冷启动里最大的一笔纯 I/O。
            // 重新构建 exe 或替换内嵌库都会改变签名，从而回落到完整校验/重新解压，
            // 不会出现「换了库还在用旧文件」的老问题。
            var stampPath = Path.Combine(nativeDir, ".native_stamp");
            var stamp = BuildNativeStamp(assembly, resourceLengths);
            var stampHit = IsStampHit(stampPath, stamp, nativeDir, resourceLengths, excludedOnLinux, logPath);

            foreach (var resourceName in nativeResources)
            {
                var fileName = resourceName;
                var targetPath = Path.Combine(nativeDir, fileName);

                File.AppendAllText(logPath, $"Processing: {fileName}\n");

                bool shouldSkipExtract = false;
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux) && excludedOnLinux.Contains(fileName))
                {
                    shouldSkipExtract = true;
                    File.AppendAllText(logPath, $"Skipping extraction for {fileName} on Linux, expecting system-provided library.\n");
                }

                // 提取文件：先比对，只有内容不一致才写。
                // - 不能像早先那样「目标存在就跳过」：升级后目录里会留着旧版本，
                //   明明换了原生库却仍按旧行为运行（曾因此把 ANGLE 的问题排查带偏）。
                // - 也不必每次盲目覆盖：长度先比（O(1)），长度相同再按 64KB 分块比内容。
                //   读比写便宜（写要建文件、落脏页、还可能被杀软扫一遍），内容一致时连一次写都不做。
                if (stampHit)
                {
                    // 版本戳已确认过磁盘文件，直接进入加载，省掉读取/比对
                    skipped++;
                    File.AppendAllText(logPath, $"Stamp hit, verify skipped: {fileName}\n");
                }
                else if (!shouldSkipExtract)
                {
                    using var stream = assembly.GetManifestResourceStream(resourceName);
                    if (stream == null)
                    {
                        File.AppendAllText(logPath, $"ERROR: Stream is null for {resourceName}\n");
                        allLoaded = false;
                        continue;
                    }

                    if (HasSameContent(stream, targetPath))
                    {
                        skipped++;
                        File.AppendAllText(logPath, $"Up-to-date, skipped: {fileName}\n");
                    }
                    else
                    {
                        try
                        {
                            stream.Position = 0;
                            using (var fileStream = File.Create(targetPath))
                            {
                                stream.CopyTo(fileStream);
                            }

                            written++;
                            File.AppendAllText(logPath, $"Extracted: {fileName} ({stream.Length} bytes)\n");
                        }
                        catch (IOException ex)
                        {
                            // 常见原因：文件被另一个进程（或上一次没退干净的实例）占用。
                            // 这时不展开终止启动，继续尝试用磁盘上已有的那份。
                            File.AppendAllText(logPath, $"WARN cannot overwrite {fileName}: {ex.Message}\n");
                        }
                    }
                }

                // 尝试加载DLL
                if (fileName.EndsWith(".dll") || fileName.EndsWith(".so") || fileName.EndsWith(".dylib"))
                {
                    try
                    {
                        NativeLibrary.Load(targetPath);
                        File.AppendAllText(logPath, $"Successfully loaded: {fileName}\n");
                    }
                    catch (Exception ex)
                    {
                        allLoaded = false;
                        File.AppendAllText(logPath, $"ERROR loading {fileName}: {ex.Message}\n");
                    }
                }
            }

            // 只有完整校验通过才写戳；命中但加载失败则删掉旧戳，下次强制重新校验。
            if (!stampHit)
            {
                if (allLoaded)
                {
                    TryWriteStamp(stampPath, stamp, logPath);
                }
            }
            else if (!allLoaded)
            {
                try { File.Delete(stampPath); } catch { /* 下次重新校验即可 */ }
            }

            extractionTimer.Stop();
            File.AppendAllText(logPath,
                $"Extraction finished in {extractionTimer.ElapsedMilliseconds} ms " +
                $"(written={written}, skipped={skipped}, stampHit={stampHit})\n");
            File.AppendAllText(logPath,
                allLoaded ? "All native libraries loaded\n" : "Some native libraries FAILED to load\n");

            return allLoaded;
        }

        /// <summary>
        /// 生成原生库版本戳：构建身份（程序集 MVID）+ 每个内嵌库的名字与长度。
        /// 重新构建 exe 或替换内嵌库都会改变签名，从而让旧的原生库目录失效。
        /// </summary>
        private static string BuildNativeStamp(Assembly assembly, List<(string Name, long Length)> resources)
        {
            var sb = new StringBuilder();
            sb.Append("v1|").Append(assembly.ManifestModule.ModuleVersionId);
            foreach (var (Name, Length) in resources.OrderBy(x => x.Name, StringComparer.Ordinal))
            {
                sb.Append('|').Append(Name).Append(':').Append(Length);
            }
            return sb.ToString();
        }

        /// <summary>
        /// 判断版本戳是否可命中：戳内容一致，且每个应解压的库都还在、长度也对得上。
        /// Linux 上走系统 SQLite 的库不参与长度校验。
        /// </summary>
        private static bool IsStampHit(
            string stampPath,
            string stamp,
            string nativeDir,
            List<(string Name, long Length)> resources,
            HashSet<string> excludedOnLinux,
            string logPath)
        {
            try
            {
                if (!File.Exists(stampPath) || !string.Equals(File.ReadAllText(stampPath), stamp, StringComparison.Ordinal))
                {
                    return false;
                }

                foreach (var (Name, Length) in resources)
                {
                    if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux) && excludedOnLinux.Contains(Name))
                    {
                        continue;
                    }

                    var info = new FileInfo(Path.Combine(nativeDir, Name));
                    if (!info.Exists || info.Length != Length)
                    {
                        return false;
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                File.AppendAllText(logPath, $"WARN cannot read stamp: {ex.Message}\n");
                return false;
            }
        }

        /// <summary>写入版本戳；写失败不影响启动，下次仍会走完整校验。</summary>
        private static void TryWriteStamp(string stampPath, string stamp, string logPath)
        {
            try
            {
                File.WriteAllText(stampPath, stamp);
            }
            catch (Exception ex)
            {
                File.AppendAllText(logPath, $"WARN cannot write stamp: {ex.Message}\n");
            }
        }

        /// <summary>
        /// 判断磁盘上的文件与嵌入资源内容是否完全一致。
        /// <para>先比长度（O(1)，最常见的「换了新版本」和「文件不完整」都会在这一步判定），
        /// 长度相同才按 64KB 分块比内容，一旦发现差异立刻返回。</para>
        /// <para>为什么不直接覆盖：读比写便宜得多，写要建文件、落脏页、还可能被杀软扫一遍；
        /// 绝大多数启动场景内容都没变，省掉写入能少一次全量 I/O，也避免无谓地刷新文件时间戳。</para>
        /// </summary>
        private static bool HasSameContent(Stream source, string targetPath)
        {
            try
            {
                var info = new FileInfo(targetPath);
                if (!info.Exists || info.Length != source.Length)
                    return false;

                // 长度已经对上，逐块比对。顺序读 + 64KB 缓冲，命中页缓存时开销很小。
                const int BufferSize = 64 * 1024;
                using var file = new FileStream(
                    targetPath, FileMode.Open, FileAccess.Read, System.IO.FileShare.Read,
                    BufferSize, FileOptions.SequentialScan);

                var sourceBuffer = ArrayPool<byte>.Shared.Rent(BufferSize);
                var fileBuffer = ArrayPool<byte>.Shared.Rent(BufferSize);
                try
                {
                    while (true)
                    {
                        var read = source.Read(sourceBuffer, 0, BufferSize);
                        if (read == 0)
                            return true;   // 源读完了，长度又一致 → 内容一致

                        var fileRead = 0;
                        while (fileRead < read)
                        {
                            var n = file.Read(fileBuffer, fileRead, read - fileRead);
                            if (n == 0)
                                return false;

                            fileRead += n;
                        }

                        if (!sourceBuffer.AsSpan(0, read).SequenceEqual(fileBuffer.AsSpan(0, read)))
                            return false;
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(sourceBuffer);
                    ArrayPool<byte>.Shared.Return(fileBuffer);
                }
            }
            catch (IOException)
            {
                // 读不了（被占用 / 权限）就当作不一致，交给后续写入逻辑处理并记录 WARN。
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>
        /// Linux 上给原生库解析兜底。
        /// <para>库被放在 <c>&lt;应用目录&gt;/native</c> 而不是应用根目录，.NET 的默认探测路径
        /// （应用目录 + deps.json 里登记的位置）不会包含它，托管代码里的
        /// <c>[DllImport("libSkiaSharp")]</c> 这类按名加载会落空。这里挂
        /// <see cref="AssemblyLoadContext.ResolvingUnmanagedDll"/>，在默认解析失败后按
        /// 「原名 / 加 .so / 加 lib 前缀」三种形式到该目录里找，找到就按全路径加载。</para>
        /// <para>只在 Linux 注册；Windows 上原生库仍然放在应用目录，走系统默认解析。</para>
        /// </summary>
        private static void RegisterUnixNativeLibraryFallback(string nativeDir)
        {
            // 同一个库名只会解析一次，把句柄缓存下来：
            // 运行时对每个 P/Invoke 桩都会问一次，不缓存会重复做文件探测（SQLite 有上百个入口）。
            var resolved = new Dictionary<string, IntPtr>(StringComparer.Ordinal);

            AssemblyLoadContext.Default.ResolvingUnmanagedDll += (_, libraryName) =>
            {
                lock (resolved)
                {
                    if (resolved.TryGetValue(libraryName, out var cached))
                        return cached;
                }

                foreach (var candidate in EnumerateNativeNameCandidates(libraryName))
                {
                    var path = Path.Combine(nativeDir, candidate);
                    if (!File.Exists(path))
                        continue;

                    if (!NativeLibrary.TryLoad(path, out var handle))
                        continue;

                    lock (resolved)
                    {
                        resolved[libraryName] = handle;
                    }

                    Console.WriteLine($"[Native] {libraryName} -> {path}");
                    return handle;
                }

                // 交给运行时按默认逻辑报错
                return IntPtr.Zero;
            };
        }

        /// <summary>按 P/Invoke 里写的名字推出可能的文件名（Unix 的 .so 命名习惯）。</summary>
        private static IEnumerable<string> EnumerateNativeNameCandidates(string libraryName)
        {
            yield return libraryName;

            if (libraryName.EndsWith(".so", StringComparison.Ordinal))
                yield break;

            yield return libraryName + ".so";
            yield return "lib" + libraryName + ".so";
        }
    }
}
