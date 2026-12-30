# LocalSend.Core 与上游 LocalSend 同步映射

`LocalSend.Core` 是对 [localsend/localsend](https://github.com/localsend/localsend) 的 Rust `packages/core` 的 C# 手工移植层。
本文件固定对照的上游基线、记录本地文件与上游源码的对应关系，以及裁剪范围，供后续同步上游时按图索骥。

- 上游仓库：`https://github.com/localsend/localsend`
- 上游许可证：Apache-2.0（移植/参考代码需保留版权与许可证声明）
- 本文件固定的上游基线 commit：`c9c3e3fc01fbf96a835838b067a30f51787344bc`（2026-12-14，`main`）
- 本地程序集元数据同步写入：`LocalSend.Core.csproj` 的 `AssemblyMetadata`（`UpstreamRepository` / `UpstreamPinnedCommit` / `UpstreamLicense`）

> 同步原则：只跟随「wire 协议相关」变化（路由、JSON 字段名/语义、TLS/mTLS 与指纹校验规则、组播报文、PIN 语义）；
> 上游内部实现重构、日志文案、性能细节无需逐行同步。

## 1. 保留模块与上游对应关系

### HTTP 协议面（P0：优先同步）

| 本地文件 | 上游（`packages/core/src/...`） | 说明 |
|---|---|---|
| `Http/DtoV2/RegisterDtosV2.cs`、`PrepareUploadDtosV2.cs`、`DownloadDtosV2.cs`、`MulticastMessageV2.cs`、`ProtocolTypeV2.cs`、`DeviceTypeV2JsonConverter.cs` | `http/dto_v2.rs` | v2 注册/上传/下载/组播 DTO 与枚举转换器 |
| `Http/Dto/RegisterDto.cs`、`PrepareUploadDtos.cs`、`CommonDtos.cs`、`DtoConverters.cs`、`ProtocolType.cs` | `http/dto.rs` | v3/v1 HTTP DTO 及 v2↔v3 转换 |
| `Http/DtoV2/ProtocolVersionV2.cs` | `http/dto_v2.rs`（`PROTOCOL_VERSION_V2`） | 版本号常量，值由 `LocalSendProtocol.ServerVersion` 统一持有 |
| `Http/State/ClientInfo.cs` | `http/state.rs` | 本机设备信息 |
| `Http/StatusCodeError.cs` | `http/mod.rs` | HTTP 状态码错误 |
| `LocalSendProtocol.cs` | 无单一文件（路由/版本/端口常量） | 本地新增的常量聚合，供服务端路由与客户端共用 |

### HTTP 客户端（P1）

| 本地文件 | 上游 | 说明 |
|---|---|---|
| `Http/Client/TargetUrl.cs` | `http/client/url.rs` | URL 构造与 IPv6 scope 处理 |
| `Http/Client/LsHttpClientV2.cs` | `http/client/v2.rs` | v2 客户端（register / prepare-upload / upload / cancel / info / download） |
| `Http/Client/LsHttpClientV3.cs` | `http/client/v3.rs` | v3 客户端（nonce / register / prepare-upload / upload / cancel） |
| `Http/Client/HttpClientFactory.cs` | `http/client/mod.rs` | 共享 HttpClient、客户端证书、上传流 |
| `Http/Client/ClientError.cs`、`HttpResponseExtensions.cs`、`ResultWithPublicKey.cs` | `http/client/mod.rs` 等 | 客户端错误与响应扩展 |

### HTTP 服务端（P1）

| 本地文件 | 上游 | 说明 |
|---|---|---|
| `Http/Server/LocalSendServer.cs`、`Http/Server/HttpBodyStreams.cs` | `http/server/mod.rs`、`http/server/common/client_cert_verifier.rs`、`crypto/cert.rs`、hyper body 解码 | HTTP 监听、mTLS 客户端证书校验（自签名证书结构/有效期/自签校验，结果填入 `RequestClientInfo.Cert` 供指纹比对与 v3 标识使用）、流式请求体（Content-Length/chunked 按需解码，不整包缓冲）、请求头 64KB 上限、accept 退避与失败上限、入站连接 `NoDelay` 与 TCP keepalive（60s 空闲 / 10s 间隔，见 `AcceptedSocketConfigurator.cs`；已移除未用端点，见第 2 节） |
| `Http/Server/ConnectionLimiter.cs` | `http/server/connection_limit.rs` | 连接并发限额：全局 64 / 单 IP 8、IPv4 映射归并、回环只计总数（补齐此前遗漏的上游模块） |
| `Http/Server/AppState.cs` | `http/server/mod.rs` | 应用状态聚合（已移除 Web/Internal 状态） |
| `Http/Server/ServerConfigV2.cs` | `http/server/mod.rs` | v2 配置、TLS 配置 |
| `Http/Server/V2/V2Routes.cs`、`V2State.cs`、`SessionStateV2.cs`、`ServerEventV2.cs`、`IHttpResponse.cs` | `http/server/v2.rs`、`http/server/common/session.rs` | v2 端点与会话状态机 |
| `Http/Server/V3/V3Routes.cs` | `http/server/v3.rs` | v3 nonce / register |
| `Http/Server/Common/AppError.cs`、`FileSaver.cs`、`FileUploadTarget.cs`、`PinChecker.cs`、`QueryParser.cs` | `http/server/common/{error.rs,save.rs,pin.rs,query.rs}` | 错误、落盘、PIN、查询串工具 |

### 发现 / 模型 / 加解密 / JSON/工具（P0–P1）

| 本地文件 | 上游 | 说明 |
|---|---|---|
| `Discovery/MulticastDiscoveryService.cs`、`MulticastPeerInfo.cs` | `multicast/` | UDP 组播发现与宣告 |
| `Model/DeviceType.cs`、`FileDto.cs`、`FileMetadata.cs`、`FileContent.cs` | `model/discovery.rs`、`model/transfer.rs` | 设备类型与传输模型 |
| `Crypto/Nonce.cs` | `crypto/nonce.rs` | v3 nonce 校验/生成 |
| `Json/LsJson.cs`、`Json/LocalSendJsonContext.cs` | 对应 `serde_json` + 源生成适配 | AOT 安全 JSON 入口（已去除 union 映射逻辑） |
| `Util/LruCache.cs` | 对应 Rust `lru` crate | LRU 缓存 |
| `LsLog.cs` | 对应 `tracing` | 轻量日志开关 |

> 说明：RSA/证书/Ed25519 等加解密实现不在 `LocalSend.Core`，统一放在 `FileShare.Crypto`（与 FileShare 自有 TLS 共用）。

## 2. 已裁剪的未用模块（2026-12-20）

以下模块在 FileShare 中没有任何运行时调用（仅 `FileShare.LocalSend` 的 v2 HTTP + 组播互通被使用），
已从 `LocalSend.Core` 删除并同步清理 JSON 注册、测试与示例，后续上游同步可整块忽略：

| 已删除的本地模块 | 上游对应 | 裁剪原因 |
|---|---|---|
| `WebRtc/`（含 `Signaling/`，共 17 个文件：`RtcConnection.cs`、`RtcProtocol.cs`、`RtcMessages.cs`、`SignalingConnection.cs`、`ManagedSignalingConnection.cs`、`WsMessages.cs`、Sipsorcery/Loopback 适配等） | `src/webrtc/{webrtc.rs,signaling.rs}` | FileShare 互通只走 v2 HTTP + 组播，不启用 WebRTC / 信令；保留会持续承担大量上游同步成本 |
| `Discovery/HttpScanDiscoveryService.cs` | Dart 端 `http_scan_discovery.dart` 思路 | FileShare 已有 `DeviceProbeService` + `SubnetScanner` 承担手动直连/网段扫描，无需第二套实现 |
| `Http/Client/LsHttpClient.cs` | `http/client/mod.rs` 的版本分发枚举 | .NET 侧直接实例化 `LsHttpClientV2` / `LsHttpClientV3`，无需 v1/v3 分发壳 |
| `Http/Server/Web/*`（`WebRoutes.cs`、`WebSendConfig.cs`、`WebSendEvent.cs`）、`Http/Server/WebAssets.cs` | `src/http/server/web.rs` + `assets/web/` | FileShare 有自己的 `FileShare.Core.Web.WebShareService`；未启用 LocalSend 网页下载/分享端点 |
| `Http/Server/InternalConfig.cs` | `src/http/server/internal.rs` | 内部 show 端点未使用；`LocalSendServer` 构造参数与 `AppState` 已同步简化 |

裁剪后的行为影响：`GET /`、`/main.js`、`/i18n.json`、`/api/localsend/v2/prepare-download`、`/download`、`/show` 不再由 LocalSend.Core 提供（FileShare 此前也全部传入 `null` 未启用）；
`register` / `info` 响应中的 `download` / `hasWebInterface` 恒为 `false`，与裁剪前 FileShare 的实际行为一致。

## 3. 同步上游的操作清单

1. 取上游最新提交，查看 `packages/core/src` 相对本文件固定基线的变化：

   ```bash
   git clone --filter=blob:none https://github.com/localsend/localsend.git localsend-upstream
   git -C localsend-upstream log --oneline c9c3e3fc01fbf96a835838b067a30f51787344bc..origin/main -- packages/core/src
   ```

2. 按第 1 节表格定位本地对应文件，只同步 P0（wire 协议）与必要的 P1 行为变化；第 2 节已裁剪模块直接跳过。
3. 更新本文件的固定 commit、`LocalSend.Core.csproj` 中的 `UpstreamPinnedCommit`，以及 `ProtocolContractTests` / `LsJsonTests` 的契约断言。
4. 回归验证：
   - `dotnet test FileShareApp.CI.slnf -c Release`（含 `LocalSend.Core.Tests` 契约测试）；
   - `dotnet format style/analyzers`；
   - AOT：`FileShare.Desktop` 以 `PublishAot + PublishTrimmed + TrimMode=full` 发布并用隔离数据目录启动冒烟，确认证书/数据库/发现/HTTP 传输服务初始化正常。
