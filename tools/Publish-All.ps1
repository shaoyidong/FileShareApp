#Requires -Version 5.1
<#
.SYNOPSIS
    一键发布 FileShare 桌面端与 Android 移动端：统一编译、同步 native 库、重命名并汇总产物。

.DESCRIPTION
    覆盖以下 9 个发布目标（项目发布配置以各自 pubxml / Linux 脚本 / Android 工程配置为准）：
      Avalonia  Windows : win-x64-aot、win-x86-aot
      MewUI     Windows : win-x64-aot、win-x64-aot-gdi、win-x86-aot、win-x86-aot-gdi
      Avalonia  Linux   : tools/publish-linux-aot.sh（通过 WSL 调用）
      MewUI     Linux   : tools/publish-linux-aot-mewui.sh（通过 WSL 调用）
      Mobile    Android : Release 带签名 APK（arm64-v8a + armeabi-v7a，使用项目内 keystore）

    每次桌面端发布完成后都会用 tools/Sync-NativeLibs.ps1 比对「发布产物里的原生库」与
    runtimes/<rid>/native 中参与嵌入的副本：
      - 两者一致：当前发布产物即最终产物；
      - 两者不一致：先把发布产物里的新原生库同步回 runtimes/<rid>/native，
        再重新发布一次，确保最终 exe 真正嵌入的是最新原生库。

    原生库以嵌入资源形式打进 exe，运行时由程序自行解压到数据目录，所以最终只复制
    单个可执行文件到统一输出目录，并按平台重命名；Android 目标复制签名后的单 APK。

    运行 Android 目标需要 Android SDK 与 JDK 17+：优先读取 ANDROID_HOME / ANDROID_SDK_ROOT /
    JAVA_HOME，其次自动探测 Visual Studio 的 Android 配置及常见安装路径。

.PARAMETER OutputDir
    汇总输出目录，默认仓库根目录下的 publish（已在 .gitignore 中忽略）。

.PARAMETER Targets
    可选，仅发布指定目标 Id（逗号/空格分隔），默认全部：
      avalonia-win-x64, avalonia-win-x86,
      mewui-win-x64, mewui-win-x64-gdi, mewui-win-x86, mewui-win-x86-gdi,
      avalonia-linux-x64, mewui-linux-x64, mobile-android

.EXAMPLE
    pwsh -File tools\Publish-All.ps1

.EXAMPLE
    pwsh -File tools\Publish-All.ps1 -Targets avalonia-win-x64,mewui-linux-x64,mobile-android -OutputDir D:\out
#>
[CmdletBinding()]
param(
    [string]$OutputDir,
    [string[]]$Targets
)

$ErrorActionPreference = 'Stop'
$RepoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $RepoRoot 'publish'
}
elseif (-not [System.IO.Path]::IsPathRooted($OutputDir)) {
    $OutputDir = Join-Path (Get-Location).Path $OutputDir
}
$OutputDir = [System.IO.Path]::GetFullPath($OutputDir)

$LogDir = Join-Path $RepoRoot '.build\publish-logs'
if (-not (Test-Path -LiteralPath $LogDir)) {
    New-Item -ItemType Directory -Path $LogDir -Force | Out-Null
}
$LogPath = Join-Path $LogDir ('publish-all-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.log')
$Utf8NoBom = New-Object System.Text.UTF8Encoding($false)

$allTargets = @(
    [pscustomobject]@{
        Id              = 'avalonia-win-x64'
        Label           = 'Avalonia Windows x64'
        Kind            = 'Windows'
        Project         = 'FileShare.Desktop\FileShare.Desktop.csproj'
        Profile         = 'win-x64-aot'
        TargetFramework = 'net10.0-windows'
        Rid             = 'win-x64'
        PublishDir      = 'FileShare.Desktop\bin\Release\net10.0\publish\win-x64'
        NativeDir       = 'FileShare.Desktop\runtimes\win-x64\native'
        Executable      = 'FileShare.Desktop.exe'
        OutputName      = 'FileShare.Desktop_win_x64.exe'
    },
    [pscustomobject]@{
        Id              = 'avalonia-win-x86'
        Label           = 'Avalonia Windows x86'
        Kind            = 'Windows'
        Project         = 'FileShare.Desktop\FileShare.Desktop.csproj'
        Profile         = 'win-x86-aot'
        TargetFramework = 'net10.0-windows'
        Rid             = 'win-x86'
        PublishDir      = 'FileShare.Desktop\bin\Release\net10.0\publish\win-x86'
        NativeDir       = 'FileShare.Desktop\runtimes\win-x86\native'
        Executable      = 'FileShare.Desktop.exe'
        OutputName      = 'FileShare.Desktop_win_x86.exe'
    },
    [pscustomobject]@{
        Id              = 'mewui-win-x64'
        Label           = 'MewUI Windows x64 (Direct2D)'
        Kind            = 'Windows'
        Project         = 'FileShare.Desktop.MewUI\FileShare.Desktop.MewUI.csproj'
        Profile         = 'win-x64-aot'
        TargetFramework = 'net10.0-windows'
        Rid             = 'win-x64'
        PublishDir      = 'FileShare.Desktop.MewUI\bin\Release\net10.0\publish\win-x64'
        NativeDir       = 'FileShare.Desktop.MewUI\runtimes\win-x64\native'
        Executable      = 'FileShare.Desktop.MewUI.exe'
        OutputName      = 'FileShare.Desktop.MewUI_win_x64.exe'
    },
    [pscustomobject]@{
        Id              = 'mewui-win-x64-gdi'
        Label           = 'MewUI Windows x64 (GDI)'
        Kind            = 'Windows'
        Project         = 'FileShare.Desktop.MewUI\FileShare.Desktop.MewUI.csproj'
        Profile         = 'win-x64-aot-gdi'
        TargetFramework = 'net10.0-windows'
        Rid             = 'win-x64'
        PublishDir      = 'FileShare.Desktop.MewUI\bin\Release\net10.0\publish\win-x64-gdi'
        NativeDir       = 'FileShare.Desktop.MewUI\runtimes\win-x64\native'
        Executable      = 'FileShare.Desktop.MewUI.exe'
        OutputName      = 'FileShare.Desktop.MewUI_win_x64_gdi.exe'
    },
    [pscustomobject]@{
        Id              = 'mewui-win-x86'
        Label           = 'MewUI Windows x86 (Direct2D)'
        Kind            = 'Windows'
        Project         = 'FileShare.Desktop.MewUI\FileShare.Desktop.MewUI.csproj'
        Profile         = 'win-x86-aot'
        TargetFramework = 'net10.0-windows'
        Rid             = 'win-x86'
        PublishDir      = 'FileShare.Desktop.MewUI\bin\Release\net10.0\publish\win-x86'
        NativeDir       = 'FileShare.Desktop.MewUI\runtimes\win-x86\native'
        Executable      = 'FileShare.Desktop.MewUI.exe'
        OutputName      = 'FileShare.Desktop.MewUI_win_x86.exe'
    },
    [pscustomobject]@{
        Id              = 'mewui-win-x86-gdi'
        Label           = 'MewUI Windows x86 (GDI)'
        Kind            = 'Windows'
        Project         = 'FileShare.Desktop.MewUI\FileShare.Desktop.MewUI.csproj'
        Profile         = 'win-x86-aot-gdi'
        TargetFramework = 'net10.0-windows'
        Rid             = 'win-x86'
        PublishDir      = 'FileShare.Desktop.MewUI\bin\Release\net10.0\publish\win-x86-gdi'
        NativeDir       = 'FileShare.Desktop.MewUI\runtimes\win-x86\native'
        Executable      = 'FileShare.Desktop.MewUI.exe'
        OutputName      = 'FileShare.Desktop.MewUI_win_x86_gdi.exe'
    },
    [pscustomobject]@{
        Id              = 'avalonia-linux-x64'
        Label           = 'Avalonia Linux x64'
        Kind            = 'Linux'
        Project         = 'FileShare.Desktop\FileShare.Desktop.csproj'
        BashScript      = 'tools/publish-linux-aot.sh'
        Rid             = 'linux-x64'
        PublishDir      = 'FileShare.Desktop\bin\Release\net10.0\publish\linux-x64'
        NativeDir       = 'FileShare.Desktop\runtimes\linux-x64\native'
        Executable      = 'FileShare.Desktop'
        OutputName      = 'FileShare.Desktop_linux_x64_glibc2_27'
    },
    [pscustomobject]@{
        Id              = 'mewui-linux-x64'
        Label           = 'MewUI Linux x64'
        Kind            = 'Linux'
        Project         = 'FileShare.Desktop.MewUI\FileShare.Desktop.MewUI.csproj'
        BashScript      = 'tools/publish-linux-aot-mewui.sh'
        Rid             = 'linux-x64'
        PublishDir      = 'FileShare.Desktop.MewUI\bin\Release\net10.0\publish\linux-x64'
        NativeDir       = 'FileShare.Desktop.MewUI\runtimes\linux-x64\native'
        Executable      = 'FileShare.Desktop.MewUI'
        OutputName      = 'FileShare.Desktop.MewUI_linux_x64_glibc2_27'
    },
    [pscustomobject]@{
        Id              = 'mobile-android'
        Label           = 'Mobile Android (signed APK)'
        Kind            = 'Android'
        Project         = 'FileShare.Mobile\FileShare.Mobile.csproj'
        TargetFramework = 'net10.0-android'
        PublishDir      = 'FileShare.Mobile\bin\Release\net10.0-android\publish'
        Executable      = 'com.yidongshao.fileshare-Signed.apk'
        OutputName      = 'fileshare.mobile_android_arm_arm64.apk'
        RequiredAbis    = @('arm64-v8a', 'armeabi-v7a')
    }
)

function Write-Log {
    param(
        [string]$Message,
        [string]$Level = 'INFO'
    )
    $line = '[{0}] [{1}] {2}' -f (Get-Date -Format 'HH:mm:ss'), $Level, $Message
    Write-Host $line
    [System.IO.File]::AppendAllText($LogPath, $line + [Environment]::NewLine, $Utf8NoBom)
}

function Resolve-RepoPath {
    param([string]$RelativePath)
    return [System.IO.Path]::GetFullPath((Join-Path $RepoRoot $RelativePath))
}

function Get-FileSha256 {
    param([string]$Path)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $stream = [System.IO.File]::Open($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
        try {
            return ([BitConverter]::ToString($sha.ComputeHash($stream))).Replace('-', '')
        }
        finally {
            $stream.Dispose()
        }
    }
    finally {
        $sha.Dispose()
    }
}

function Get-DirectoryHash {
    param([string]$Directory)
    if (-not (Test-Path -LiteralPath $Directory)) {
        return ''
    }
    $parts = @()
    foreach ($file in (Get-ChildItem -LiteralPath $Directory -File | Sort-Object Name)) {
        $parts += ($file.Name.ToLowerInvariant() + '=' + (Get-FileSha256 $file.FullName))
    }
    return ($parts -join ';')
}

function Invoke-Native {
    param(
        [string]$Exe,
        [string[]]$Arguments,
        [string]$Activity
    )
    $display = $Exe + ' ' + (($Arguments | ForEach-Object {
        if ($_ -match '\s') { '"' + $_ + '"' } else { $_ }
    }) -join ' ')
    Write-Log "开始: $Activity"
    Write-Log "命令: $display"

    $previousEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    $writer = [System.IO.StreamWriter]::new($LogPath, $true, $Utf8NoBom)
    $exitCode = 0
    try {
        & $Exe @Arguments 2>&1 | ForEach-Object {
            $line = if ($_ -is [System.Management.Automation.ErrorRecord]) { $_.ToString() } else { [string]$_ }
            Write-Host $line
            $writer.WriteLine($line)
        }
        $exitCode = $LASTEXITCODE
    }
    finally {
        $writer.Dispose()
        $ErrorActionPreference = $previousEap
    }
    Write-Log "$Activity 结束，退出码 $exitCode"
    return $exitCode
}

function Reset-PublishDir {
    param([string]$Path)
    if (Test-Path -LiteralPath $Path) {
        try {
            Remove-Item -LiteralPath $Path -Recurse -Force -ErrorAction Stop
        }
        catch {
            throw "无法清理发布目录（可能有程序正在运行占用文件）: $Path`n$($_.Exception.Message)"
        }
    }
    New-Item -ItemType Directory -Path $Path -Force | Out-Null
}

$script:WslRepoRoot = $null
function Get-WslRepoRoot {
    if (-not $script:WslRepoRoot) {
        $previousEap = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'
        try {
            # WSL 传递含反斜杠的参数会把 \ 当转义吃掉，这里先统一成正斜杠。
            $repoForWsl = $RepoRoot -replace '\\', '/'
            $raw = & wsl.exe wslpath -a $repoForWsl 2>&1
            $code = $LASTEXITCODE
        }
        finally {
            $ErrorActionPreference = $previousEap
        }
        if ($code -ne 0 -or -not $raw) {
            throw "无法通过 WSL 访问仓库目录（wslpath 失败，退出码 $code）。请确认 WSL 与 Ubuntu 发行版可用。"
        }
        $script:WslRepoRoot = ([string]($raw | Select-Object -First 1)).Trim().TrimEnd('/')
    }
    return $script:WslRepoRoot
}

function Get-VsAndroidSetting {
    param([string]$PropertyName)
    $root = 'HKCU:\Software\Xamarin\VisualStudio'
    if (-not (Test-Path -LiteralPath $root)) {
        return $null
    }
    $found = @()
    foreach ($key in (Get-ChildItem -LiteralPath $root -ErrorAction SilentlyContinue)) {
        $androidKey = Join-Path (Join-Path $root $key.PSChildName) 'Android'
        if (-not (Test-Path -LiteralPath $androidKey)) {
            continue
        }
        $value = (Get-ItemProperty -LiteralPath $androidKey -Name $PropertyName -ErrorAction SilentlyContinue).$PropertyName
        if (-not [string]::IsNullOrWhiteSpace($value)) {
            $found += [pscustomobject]@{ Value = $value; Name = $key.PSChildName }
        }
    }
    if ($found.Count -eq 0) {
        return $null
    }
    return ($found | Sort-Object Name -Descending | Select-Object -First 1).Value
}

function Resolve-AndroidSdkDirectory {
    $candidates = @()
    if ($env:ANDROID_SDK_ROOT) { $candidates += $env:ANDROID_SDK_ROOT }
    if ($env:ANDROID_HOME) { $candidates += $env:ANDROID_HOME }
    $vsSdk = Get-VsAndroidSetting 'AndroidSdkDirectory'
    if ($vsSdk) { $candidates += $vsSdk }
    if ($env:LOCALAPPDATA) { $candidates += (Join-Path $env:LOCALAPPDATA 'Android\Sdk') }
    $candidates += @(
        'D:\Android\android-sdk',
        'C:\Program Files (x86)\Android\android-sdk',
        'C:\Android\Sdk'
    )
    foreach ($candidate in $candidates) {
        if ([string]::IsNullOrWhiteSpace($candidate)) { continue }
        $full = [System.IO.Path]::GetFullPath($candidate)
        if ((Test-Path -LiteralPath (Join-Path $full 'platforms')) -and
            (Test-Path -LiteralPath (Join-Path $full 'build-tools'))) {
            return $full
        }
    }
    throw "找不到 Android SDK。请安装 Android SDK，或设置 ANDROID_HOME / ANDROID_SDK_ROOT 后重试。"
}

function Resolve-JavaSdkDirectory {
    $candidates = @()
    if ($env:JAVA_HOME) { $candidates += $env:JAVA_HOME }
    $vsJdk = Get-VsAndroidSetting 'JavaSdkDirectory'
    if ($vsJdk) { $candidates += $vsJdk }
    $candidates += @('D:\Android\jdk17')
    foreach ($root in @($env:ProgramFiles, ${env:ProgramFiles(x86)})) {
        if ([string]::IsNullOrWhiteSpace($root)) { continue }
        $candidates += (Join-Path $root 'Android\Android Studio\jbr')
        $candidates += (Join-Path $root 'Microsoft\jdk-17')
        foreach ($pattern in @(
            (Join-Path $root 'Microsoft\jdk-17*'),
            (Join-Path $root 'Eclipse Adoptium\jdk-17*'),
            (Join-Path $root 'Java\jdk-17*'))) {
            $candidates += @(Get-ChildItem -Path $pattern -Directory -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName })
        }
    }
    foreach ($candidate in $candidates) {
        if ([string]::IsNullOrWhiteSpace($candidate)) { continue }
        $full = [System.IO.Path]::GetFullPath($candidate)
        if (-not (Test-Path -LiteralPath (Join-Path $full 'bin\java.exe'))) { continue }
        $release = Join-Path $full 'release'
        if (Test-Path -LiteralPath $release) {
            $match = [regex]::Match((Get-Content -LiteralPath $release -Raw), 'JAVA_VERSION="(\d+)')
            if ($match.Success -and [int]$match.Groups[1].Value -lt 17) { continue }
        }
        return $full
    }
    return $null
}

function Find-ApkSigner {
    param([string]$AndroidSdk)
    $buildToolsDir = Join-Path $AndroidSdk 'build-tools'
    if (-not (Test-Path -LiteralPath $buildToolsDir)) { return $null }
    foreach ($dir in @(Get-ChildItem -LiteralPath $buildToolsDir -Directory -ErrorAction SilentlyContinue | Sort-Object Name -Descending)) {
        foreach ($name in @('apksigner.bat', 'apksigner.exe', 'apksigner')) {
            $path = Join-Path $dir.FullName $name
            if (Test-Path -LiteralPath $path) { return $path }
        }
    }
    return $null
}

function Assert-ApkNativeAbis {
    param(
        [string]$ApkPath,
        [string[]]$RequiredAbis
    )
    Add-Type -AssemblyName System.IO.Compression.FileSystem -ErrorAction SilentlyContinue
    $zip = [System.IO.Compression.ZipFile]::OpenRead($ApkPath)
    try {
        $present = New-Object 'System.Collections.Generic.HashSet[string]'
        foreach ($entry in $zip.Entries) {
            if ($entry.FullName -match '^lib/([^/]+)/[^/]+\.so$') {
                [void]$present.Add($Matches[1])
            }
        }
        foreach ($abi in $RequiredAbis) {
            if (-not $present.Contains($abi)) {
                throw "APK 缺少预期 ABI $abi（实际: $(@($present) -join ', ')）: $ApkPath"
            }
        }
        Write-Log "APK ABI 校验通过: $(@($present | Sort-Object) -join ', ')"
    }
    finally {
        $zip.Dispose()
    }
}

function Publish-AndroidTarget {
    param([pscustomobject]$Target)

    $projectPath = Resolve-RepoPath $Target.Project
    $publishDir = Resolve-RepoPath $Target.PublishDir
    if (-not (Test-Path -LiteralPath $projectPath)) {
        throw "找不到项目文件: $projectPath"
    }

    $androidSdk = Resolve-AndroidSdkDirectory
    $javaSdk = Resolve-JavaSdkDirectory
    Write-Log "Android SDK: $androidSdk"
    if ($javaSdk) {
        Write-Log "JDK: $javaSdk"
    }
    else {
        Write-Log 'JDK: 未找到 17+ JDK，沿用环境自动探测' 'WARN'
    }

    $previousAndroidHome = $env:ANDROID_HOME
    $previousAndroidRoot = $env:ANDROID_SDK_ROOT
    $previousJavaHome = $env:JAVA_HOME
    $env:ANDROID_HOME = $androidSdk
    $env:ANDROID_SDK_ROOT = $androidSdk
    if ($javaSdk) {
        $env:JAVA_HOME = $javaSdk
    }

    try {
        Write-Log "==== $($Target.Label) ===="
        Reset-PublishDir $publishDir

        $dotnetArgs = @(
            'publish', $projectPath,
            '-c', 'Release',
            '-f', $Target.TargetFramework,
            '-p:Platform=AnyCPU',
            ('-p:AndroidSdkDirectory=' + $androidSdk)
        )
        if ($javaSdk) {
            $dotnetArgs += ('-p:JavaSdkDirectory=' + $javaSdk)
        }
        $dotnetArgs += @('--nologo', '-v:minimal')
        $code = Invoke-Native 'dotnet' $dotnetArgs $Target.Label
        if ($code -ne 0) {
            throw "$($Target.Label) 发布失败，dotnet 退出码 $code。详见日志: $LogPath"
        }

        $sourceApk = Join-Path $publishDir $Target.Executable
        if (-not (Test-Path -LiteralPath $sourceApk)) {
            throw "发布命令已结束，但找不到签名 APK: $sourceApk"
        }

        Assert-ApkNativeAbis $sourceApk $Target.RequiredAbis

        $apksigner = Find-ApkSigner $androidSdk
        if ($apksigner) {
            Write-Log "开始: $($Target.Label) APK 签名校验"
            Write-Log "命令: $apksigner verify $sourceApk"
            $verifyOutput = & $apksigner verify $sourceApk 2>&1
            $code = $LASTEXITCODE
            # AndroidX/Kotlin 的 META-INF 版本文件未受 v1 签名保护属于已知提示，不是签名失败。
            $visibleMessages = @($verifyOutput | ForEach-Object { [string]$_ } | Where-Object {
                $_ -and ($_ -notmatch '^WARNING: META-INF/.+ not protected by signature\.')
            })
            if ($code -ne 0) {
                foreach ($line in $verifyOutput) { Write-Log ([string]$line) 'ERROR' }
                throw "$($Target.Label) APK 签名校验失败，apksigner 退出码 $code。详见日志: $LogPath"
            }
            foreach ($line in $visibleMessages) { Write-Log $line }
            Write-Log "$($Target.Label) APK 签名校验结束，退出码 0"
            Write-Log "$($Target.Label) 签名校验通过: $sourceApk"
        }
        else {
            Write-Log '未找到 apksigner，跳过 APK 签名校验' 'WARN'
        }

        return $sourceApk
    }
    finally {
        $env:ANDROID_HOME = $previousAndroidHome
        $env:ANDROID_SDK_ROOT = $previousAndroidRoot
        $env:JAVA_HOME = $previousJavaHome
    }
}

function Publish-Target {
    param([pscustomobject]$Target)

    $projectPath = Resolve-RepoPath $Target.Project
    $publishDir = Resolve-RepoPath $Target.PublishDir
    $nativeDir = Resolve-RepoPath $Target.NativeDir
    if (-not (Test-Path -LiteralPath $projectPath)) {
        throw "找不到项目文件: $projectPath"
    }
    if (-not (Test-Path -LiteralPath $nativeDir)) {
        throw "找不到 native 库目录: $nativeDir"
    }

    $syncScript = Join-Path $PSScriptRoot 'Sync-NativeLibs.ps1'
    if (-not (Test-Path -LiteralPath $syncScript)) {
        throw "找不到 native 同步脚本: $syncScript"
    }

    # 最多 3 轮：若发布产物里的原生库比仓库里的新，同步后必须再发布一次才能嵌入 exe。
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        Write-Log "==== $($Target.Label) | 第 $attempt 次发布 ===="
        Reset-PublishDir $publishDir

        if ($Target.Kind -eq 'Windows') {
            $dotnetArgs = @(
                'publish', $projectPath,
                '-c', 'Release',
                '-f', $Target.TargetFramework,
                # 必须把 -r 作为全局属性传入：pubxml 里的 RuntimeIdentifier 在项目 ItemGroup 之后才导入，
                # 否则 csproj 中 Condition="'$(RuntimeIdentifier)' != ''" 的原生库 EmbeddedResource 不会生效。
                '-r', $Target.Rid,
                ('-p:PublishProfile=' + $Target.Profile),
                '-p:SkipNativeLibCheck=true',
                '--nologo',
                '-v:minimal'
            )
            $code = Invoke-Native 'dotnet' $dotnetArgs $Target.Label
            if ($code -ne 0) {
                throw "$($Target.Label) 发布失败，dotnet 退出码 $code。详见日志: $LogPath"
            }
        }
        else {
            $wslRoot = Get-WslRepoRoot
            $wslScript = $wslRoot + '/' + ($Target.BashScript -replace '\\', '/')
            $code = Invoke-Native 'wsl.exe' @('bash', $wslScript, '--publish-only') "$($Target.Label) (WSL)"
            if ($code -ne 0) {
                throw "$($Target.Label) 发布失败，WSL 退出码 $code。详见日志: $LogPath"
            }
        }

        $exePath = Join-Path $publishDir $Target.Executable
        if (-not (Test-Path -LiteralPath $exePath)) {
            throw "发布命令已结束，但找不到预期产物: $exePath"
        }

        $before = Get-DirectoryHash $nativeDir
        $syncArgs = @(
            '-NoProfile', '-ExecutionPolicy', 'Bypass',
            '-File', $syncScript,
            '-Rid', $Target.Rid,
            '-PublishDir', $publishDir,
            '-NativeDir', $nativeDir,
            '-Sync', '-DetectExtra'
        )
        $code = Invoke-Native 'powershell.exe' $syncArgs "$($Target.Label) native 库校验/同步"
        if ($code -ne 0) {
            throw "$($Target.Label) native 库同步失败，Sync-NativeLibs 退出码 $code。详见日志: $LogPath"
        }

        $after = Get-DirectoryHash $nativeDir
        if ($before -eq $after) {
            Write-Log "$($Target.Label) native 库已是最新，产物: $exePath"
            return $exePath
        }

        if ($attempt -lt 3) {
            Write-Log "$($Target.Label) 的 runtimes\$($Target.Rid)\native 不是最新，已从发布产物同步；重新发布以嵌入最新原生库..." 'WARN'
        }
    }

    throw "$($Target.Label) native 库连续同步 3 次后仍发生变化，停止发布"
}

try {
    $selected = $allTargets
    if ($Targets -and $Targets.Count -gt 0) {
        $requested = @()
        foreach ($item in $Targets) {
            $requested += ($item -split '[,;\s]+' | Where-Object { $_ })
        }
        $selected = @($allTargets | Where-Object { $requested -contains $_.Id })
        if ($selected.Count -eq 0) {
            $valid = ($allTargets | ForEach-Object { $_.Id }) -join ', '
            throw "没有匹配的目标 Id: $($requested -join ', ')。可用 Id: $valid"
        }
        $unknown = @($requested | Where-Object { $id = $_; -not ($allTargets | Where-Object { $_.Id -eq $id }) })
        if ($unknown.Count -gt 0) {
            $valid = ($allTargets | ForEach-Object { $_.Id }) -join ', '
            throw "未知的目标 Id: $($unknown -join ', ')。可用 Id: $valid"
        }
    }

    Write-Log '================ FileShare 一键发布 ================'
    Write-Log "仓库目录: $RepoRoot"
    Write-Log "输出目录: $OutputDir"
    Write-Log "发布目标: $($selected.Count) 个 ($(($selected | ForEach-Object { $_.Id }) -join ', '))"
    Write-Log "详细日志: $LogPath"

    $built = @()
    foreach ($target in $selected) {
        if ($target.Kind -eq 'Android') {
            $sourceExe = Publish-AndroidTarget $target
        }
        else {
            $sourceExe = Publish-Target $target
        }
        $built += [pscustomobject]@{
            Target   = $target
            Source   = $sourceExe
            Dest     = (Join-Path $OutputDir $target.OutputName)
        }
    }

    if (-not (Test-Path -LiteralPath $OutputDir)) {
        New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null
    }

    Write-Log "复制并重命名单文件产物到: $OutputDir"
    foreach ($item in $built) {
        Copy-Item -LiteralPath $item.Source -Destination $item.Dest -Force
        $srcLen = (Get-Item -LiteralPath $item.Source).Length
        $dstLen = (Get-Item -LiteralPath $item.Dest).Length
        if ($srcLen -ne $dstLen) {
            throw "复制校验失败（大小不一致）: $($item.Dest)"
        }
    }

    Write-Log '================ 发布汇总 ================'
    foreach ($item in $built) {
        $length = (Get-Item -LiteralPath $item.Dest).Length
        $hash = Get-FileSha256 $item.Dest
        Write-Log ('{0}  {1:N2} MB  SHA256={2}' -f $item.Target.OutputName, ($length / 1MB), $hash.Substring(0, 16))
    }
    Write-Log '全部目标发布完成。'
    Write-Log "详细日志: $LogPath"
    exit 0
}
catch {
    Write-Log $_.Exception.Message 'ERROR'
    Write-Log "发布中断。详细日志: $LogPath" 'ERROR'
    exit 1
}