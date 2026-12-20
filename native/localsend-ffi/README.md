# LocalSend Rust FFI 桥接 PoC（桌面端最小验证）

验证「直接复用上游 [localsend/localsend](https://github.com/localsend/localsend) 的 Rust core，通过 C ABI 与 C# / NativeAOT 互操作」的可行性。
当前只提供最小协议探针（用上游 `RegisterDtoV2` 序列化一条 v2 注册报文），**未接入 `LocalSendInteropHost` 默认路径**，不影响现有互传功能与默认构建。

- 上游基线：`packages/core` @ `c9c3e3fc01fbf96a835838b067a30f51787344bc`（Apache-2.0）
- 产物：`localsend_ffi.dll`（Windows x64，`cdylib` + `staticlib`）
- C# 桥接：[FileShare.LocalSend/Native/LocalSendNativeBridge.cs](../../FileShare.LocalSend/Native/LocalSendNativeBridge.cs)

## ABI（v1）

| 导出函数 | 说明 |
|---|---|
| `ls_ffi_abi_version() -> u32` | 返回 ABI 版本（当前为 `1`），C# 侧校验后使用 |
| `ls_ffi_serialize_register(alias, port, fingerprint, https) -> *mut c_char` | 用上游 `RegisterDtoV2` 序列化 JSON；返回 UTF-8 C 字符串，失败返回 `NULL` |
| `ls_ffi_free_string(ptr)` | 释放上面的返回值 |

## 构建与验证

前置条件：Rust stable（含 MSVC 链接器，Windows 下安装 Visual Studio Build Tools 的 C++ 工作负载）与可访问 crates.io / GitHub 的网络。

```powershell
cd native\localsend-ffi
.\build.ps1
```

构建完成后 `FileShare.LocalSend.csproj` 会在存在该 DLL 时自动复制到输出/发布目录（未构建时不复制、C# 桥接自动降级返回 `false/null`，不影响 AOT 发布）。

```powershell
# 1) 托管侧测试（原生库缺失时应安全降级；存在时应返回符合上游字段的 JSON）
dotnet test FileShare.Core.Tests\FileShare.Core.Tests.csproj -c Release --filter LocalSendNativeBridgeTests

# 2) AOT 回归（参考 docs/LocalSend.Core上游同步映射.md）
dotnet publish FileShare.Desktop\FileShare.Desktop.csproj -c Release -f net10.0 -r win-x64 --self-contained true -p:PublishAot=true -p:PublishTrimmed=true -p:TrimMode=full -p:IlcDehydrate=true -p:DebugType=None -p:DebugSymbols=false -o <输出目录>
dotnet publish LocalSend.Example\LocalSend.Example.csproj -c Release -r win-x64 --self-contained true -p:PublishAot=true -p:PublishTrimmed=true -p:TrimMode=full -p:IlcDehydrate=true -p:DebugType=None -p:DebugSymbols=false -o <输出目录>
```

`LocalSend.Example` 启动时会打印 FFI ABI 探测结果：未放置 DLL 时提示跳过；放置后应输出由上游 Rust core 生成的注册报文 JSON。

## 后续扩展方向

- 将上游 HTTP server / client（tokio 异步）封装为「句柄 + 事件回调队列」的 C ABI，在 `FileShare.LocalSend` 内以 `ILocalSendBackend` 替换现有 `LocalSend.Core` 实现；
- 按平台编译原生库（win-x64 DLL、Linux `.so`、Android 各 ABI `.so`、iOS staticlib），并保持 `NativeAOT` 下 `[LibraryImport]` 源生成封送。
- 若内网无法访问 GitHub/crates.io，可先镜像上游仓库并在 `Cargo.toml` 改为 `path = "../localsend/packages/core"`，再用本地 cargo vendor 离线构建。
