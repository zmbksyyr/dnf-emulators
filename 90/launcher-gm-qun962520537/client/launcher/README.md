# 墨客登录器 1.2.3

构建前，将发行方提供的完整客户端解压到源码目录外。`-GameDirectory` 指向包含 `DNF.exe` 的根目录。保留客户端自带的 `app/K7P4.dll`、`app/V2N8.dll` 和 `app/Q6R3.dll`。构建脚本直接引用这三份本地文件，将它们与登录器一起写入发行目录并签名。仓库不提供这些文件或下载链接。


本目录提供登录器工具源码，运行时请另备有权使用的游戏本体和配套的 `Script.pvf`。登录器采用 PurpleMagic 1.2.3 的 Flutter Windows 登录器源码，适配 90 玩家网关。入口、托盘、上方公告、账号管理、目录选择、系统设置、更新和诊断界面均使用上游桌面实现。分发时保留 [PurpleMagic 许可证](LICENSE.PurpleMagic) 和对应源码。背景和公告图来自配套的 PurpleMagic 客户端素材，标志和 Windows 图标位于 `Flutter/brand` 和 `Flutter/windows/runner/resources`。

## Windows 构建

使用 Windows x64、PowerShell、支持 Dart 3.13.2 的 Flutter SDK、.NET 8 SDK 或兼容新版本、Visual Studio 2022 的 C++ 桌面开发工作负载及 Windows SDK。需要同时构建内辅时，请在[仓库根目录](../../README.md#从源码构建)使用 `-Part client`。单独构建登录器时，请在本目录运行脚本。输出应选择单独的暂存目录。

```powershell
.\Build.ps1 -GameDirectory ..\..\..\Game -OutputDirectory ..\..\..\Mo90-Launcher
```

请在 PowerShell 7.4 或以上版本中运行脚本。使用 `-Flutter`、`-DotNet`、`-CMake` 指定非默认工具，`-ArtifactsDirectory` 指定中间目录。`-Offline` 使用已缓存的 Flutter 包，.NET 离线源通过 `-NuGetConfig` 指定。

首次搭建建议从仓库根目录运行 [Build.ps1](../../Build.ps1)，附加 `-Part client`。根脚本会先准备内辅，再构建登录器。**单独构建登录器**时，`-GameDirectory` 需指向有配套 `DNF.exe` 的目录，并且已准备好 `xkr32` 四个文件。内辅若放在别处，`-AssistDirectory` 指向包含 `xkr32` 的上级目录。游戏本体和内辅文件由发布者另行提供。

完整安装布局参见[客户端操作手册](../../OPERATIONS.md#1-首次安装与目录选择)。将 `profile.json` 放在外层入口旁，或在构建时使用 `-ProfilePath`。未指定时构建结果不带这个文件。

### 更新和完整发行

以下示例在本目录执行。目录和文件名按实际位置替换。`-UpdatePackage` 只打包 `app` 内的内容，目标压缩包应尚未创建。

~~~powershell
.\Build.ps1 -GameDirectory ..\..\..\Game -OutputDirectory ..\..\..\Mo90-Release -ProfilePath ..\..\..\Public\profile.json -UpdatePackage ..\..\..\Mo90-App.zip
~~~

完整版本切换时，请使用同一发行的入口、`launcher.id`、完整 `app`、`xkr32` 和配套公开配置。把输出中的 `mo90.release.id` 单独交给服务端构建人员。外层入口和公开配置不在应用自更新范围内。换服、重建整包和回退请按[维护者构建、发布和切换](../../OPERATIONS.md#6-维护者构建发布和切换)操作。

### 公开配置

请使用 [网关部署说明](https://github.com/MoKE-S/90CN-qq962520537/blob/main/server/gateway/README.md)生成的 `hub/profile.json`，可参考[配置示例](https://github.com/MoKE-S/90CN-qq962520537/blob/main/server/gateway/config/profile.example.json)。

| 配置项 | 用途 |
| --- | --- |
| `ServerProfile` | 本版使用 `s5a3`。 |
| `ApiUrl`、`SettingsUrl` | 前者为玩家公网 HTTPS 网关根地址，后者为其下的 `/launcher/settings.json`。 |
| `GameHost`、`BootstrapPort` | 频道入口使用服务器公网 IPv4，默认引导端口 17001。 |
| `ChannelServerId` | 对应实际的频道服务器编号，默认 0。 |

更换网关地址、证书、游戏发行或资源版本后，随包提供配套的公开配置。不要将服务端配置、管理凭据、设备会话或本机 `.purplemagic` 缓存放进玩家包。供已初始化客户端手工升级的公开清单从网关直接取得。

### PVF 发布与清单校验

操作分工和手工包文件树见[PVF 升级与手动覆盖](../../OPERATIONS.md#pvf-升级与手动覆盖)。`-UpdatePackage` 只负责登录器应用。PVF 更新由同服网关发布签名清单，游戏资源使用独立的内容下载流程。

#### 管理员如何取得发布文件

1. 由维护本服的管理员完成资源发布和签名，取该次发布生成的 `hub/profile.json`。经过可信交接渠道确认 `ApiUrl`、更新公钥 `UpdatePublicKey` 和网关证书指纹 `CertificateSha256`。证书指纹按 HTTPS 站点实际叶证书的 DER 字节计算 SHA-256，同时核对主机名和有效期。不要只拿待发包中的两个文件相互证明来源。
2. 在该份配置的 `ApiUrl` 后拼接同源路径 `/launcher/v2/bootstrap.json`，通过 HTTPS GET 获取清单。将成功返回的原始响应体保存为 `bootstrap.json`，保留完整签名封装。`SettingsUrl` 指向的 `/launcher/settings.json` 用途不同。下载失败或返回错误页时暂停发包。
3. 按下表核对这批文件，另取同一发行的 `Script.pvf`。手工包只从发布产物组装，不从运行过的客户端拷贝数据目录。公开配置只含玩家需要的公开信息。签名私钥、管理令牌、个人账号、偏好与诊断记录一律留在分发包外。

| 核对项 | 合格条件 |
| --- | --- |
| 清单签名 | 登录器使用 [`Trust.Verify`](Engine/Contracts.cs) 进行验签。用可信配置中的 `UpdatePublicKey`，按 RSA-PSS 和 SHA-256 验证 Base64 解码后的 `Payload` 原始字节及同样解码的 `Signature`。不要重新序列化正文。验签通过后再读取正文。 |
| 网关与公开配置 | 正文 `profile` 的 `ApiUrl`、证书指纹、更新公钥和客户端类型须与本服公开配置相符。自动更新使用签名清单内的资源版本。准备手工包时，随包的公开配置也要来自本次发布。 |
| 发布序号 | 签名正文的 `sequence` 从正整数开始。与上一份已接受清单比较，正文改变时须递增。同序号只允许同一份 `Payload`。同一 `content.sourceId` 和 `content.channel` 下，`content.sourceSequence` 不得倒退。`content.sourcePayloadSha256` 改变时也必须递增内容序号。即使手工覆盖，也要在发包前做此次比较。 |
| 核心文件 | `profile.ExeSha256` 和 `profile.PvfSha256` 分别对应 `DNF.exe` 与 `Script.pvf` 的实际 SHA-256。`content.files` 中两个条目的 `Length` 和 `Sha256` 应与原文件字节数和摘要相符。压缩下载的 `BlobSha256` 指压缩传输文件，不能用它代替解压后摘要。 |
| 下载策略 | 仅升级 PVF 时，把 `DNF.exe` 条目设为 `Downloadable=false`，只校验已有文件。把 `Script.pvf` 条目设为 `Downloadable=true`，并准备对应的下载文件。仅提供本地校验时不会自动下载缺失文件。 |

核对原文件时，可在配套客户端的游戏目录运行以下只读 PowerShell 命令。它们只输出文件名、字节数和摘要，签名仍由登录器核对。

~~~powershell
Get-Item -LiteralPath '.\DNF.exe', '.\Script.pvf' | ForEach-Object {
    [pscustomobject]@{
        File   = $_.Name
        Length = $_.Length
        SHA256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
    }
}
~~~

#### 漏签或发布不完整时的表现

- 已经有缓存时，[登录器引擎](Engine/LauncherEngine.cs) 启动会先验证缓存，联网后再验新响应并比较序号。若网关仍返回旧清单，客户端可能发现不了新版，或把手动替换的 PVF 判为不匹配。修改签名正文但未重新签名时会验签失败。只替换外层 `profile.json` 无法改写旧清单。
- 首次获取清单返回 `404` 且没有本地清单时，登录器可继续按已有兼容配置登录，不会据此取得新版资源。已有清单时遇到同样的响应会报更新错误。签名清单若缺少 `content`，登录器只校验核心文件。
- 「请先完成客户端资源更新」也可能仅表示仍有待安装项目。先确认游戏目录和网关实际返回的版本，再判断是否漏签。修复发布或回退资源都应按新序号签发，避免手工修改清单、关闭校验或清空个人状态。

### 状态目录与首次启动

标准便携发行把外层入口、`launcher.id` 和 `profile.json` 放在同一目录。默认状态目录为 `<登录器根目录>/.purplemagic/state/standard/`，签名缓存为该目录内的 `bootstrap.json`。`Script.pvf` 始终跟随玩家选中的游戏目录。两者可能位于不同位置。

- **首次安装**只放配套公开配置和完整游戏资源。先从外层入口正常启动，交给登录器在 `.purplemagic` 下创建 `.data-root.json`。预先放入清单会使数据目录非空，若归属标记尚未生成，程序将拒绝使用。优先让登录器自动拉取清单。
- **已初始化的客户端**可在退出游戏和托盘登录器后，单独替换同服的 `bootstrap.json`。保留本地的归属标记、偏好和其他文件。不要把整个 `.purplemagic` 压进玩家包。
- **不同目录布局**依据 [`LauncherPaths.ResolveFromAppDirectory`](Engine/LauncherPaths.cs) 确定登录器根目录。在 `.purplemagic/rt/standard/<运行版本>/app` 运行的便携布局，状态仍在外层数据目录的 `state/standard`，不要写进运行版本的 `app`。若实际宿主已指定独立的状态目录，[宿主](Host/Program.cs) 直接将该目录交给引擎，使用 `<实际状态目录>/bootstrap.json`，不再拼接第二层 `.purplemagic/state/standard`。这只影响状态文件，公开配置仍按 [`OpenProfile.Load`](Core/OpenProfile.cs) 定位。仅在 `app` 的父目录有 `launcher.id` 时读取父目录配置，否则从应用目录读取。

## 网关与运行流程

- 首次打开时，按提示更新登录器，再完成游戏资源更新。若出现「请先完成客户端资源更新」，等当前下载及安装结束再登录。
- 从根目录启动 `墨客登录器.exe`，用「更改」选择直接包含游戏资源的目录。旧路径、云同步占位和压缩包临时目录都可能导致启动或更新失败。注册、登录、改密和绑定使用玩家网关，绑定入口由区服配置决定。
- 游戏启动时同时启动[内辅](../plugins/README.md)。登录器观察游戏启动约 8 秒，内辅等待游戏窗口可见。即使加载较慢也不必手动打开第二个助手。进入城镇后请保持登录器运行，允许最小化到托盘。
- 进城后开源声明在游戏画面中央显示约 5 秒。独占全屏可能遮挡游戏内面板，可切换窗口化或无边框模式。
- 启动失败时保留提示中的阶段和退出码，按[故障表](../../OPERATIONS.md#7-按提示排查)区分频道、游戏和内辅故障。需要导出诊断包时先完成体检。

## 源码结构

| 目录 | 用途 |
| --- | --- |
| `Flutter` | 上游界面、系统托盘、Windows Runner 和本地资源 |
| `Bootstrap` | Windows 外层入口和应用更新恢复 |
| `Host` | Flutter 与托管核心之间的进程管道 |
| `Core` | 公开配置、频道、账号服务及更新信任根 |
| `Engine` | 登录、客户端更新、目录管理、系统设置和诊断 |

玩家网关地址或证书变更后，随客户端同步更新外层 `profile.json`。
