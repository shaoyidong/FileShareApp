# 构建 LocalSend Rust FFI 桥接 PoC（需要本机已安装 Rust stable + MSVC 链接器）。
# 产物：native/localsend-ffi/target/release/localsend_ffi.dll
# 构建完成后，FileShare.LocalSend（及引用它的 Desktop / 测试）重新构建时会自动把该 DLL 复制到输出目录。
$ErrorActionPreference = 'Stop'

Push-Location $PSScriptRoot
try {
    cargo build --release
    $dll = Join-Path $PSScriptRoot 'target\release\localsend_ffi.dll'
    if (-not (Test-Path $dll)) {
        throw "未找到编译产物: $dll"
    }

    Write-Host "已生成: $dll"
    Write-Host "验证 C# 桥接：dotnet test FileShare.Core.Tests\FileShare.Core.Tests.csproj -c Release --filter LocalSendNativeBridgeTests"
    Write-Host "AOT 验证：按 docs/LocalSend.Core上游同步映射.md 的 AOT 步骤发布 Desktop/LocalSend.Example 并运行。"
}
finally {
    Pop-Location
}
