# 墨客登录器 1.2.3

本目录提供登录器工具源码，运行时请另备有权使用的游戏本体和配套的 `Script.pvf`。登录器采用 PurpleMagic 1.2.3 的 Flutter Windows 登录器源码，适配 90 玩家网关。入口、托盘、上方公告、账号管理、目录选择、系统设置、更新和诊断界面均使用上游桌面实现。分发时保留 [PurpleMagic 许可证](LICENSE.PurpleMagic) 和对应源码。背景和公告图来自配套的 PurpleMagic 客户端素材，标志和 Windows 图标位于 `Flutter/brand` 和 `Flutter/windows/runner/resources`。

## Windows 构建

使用 Windows x64、PowerShell、支持 Dart 3.13.2 的 Flutter SDK、.NET 8 SDK 或兼容新版本、Visual Studio 2022 的 C++ 桌面开发工作负载及 Windows SDK。需要同时构建内辅时，请在[仓库根目录](../../README.md#从源码构建)使用 `-Part client`。单独构建登录器时，请在本目录运行脚本。输出应选择单独的暂存目录。

```powershell
.\Build.ps1 -GameDirectory .\Game -OutputDirectory .\build
```

请在 PowerShell 7.4 或以上版本中运行脚本。使用 `-Flutter`、`-DotNet`、`-CMake` 指定非默认工具，`-ArtifactsDirectory` 指定中间目录。`-Offline` 使用已缓存的 Flutter 包，.NET 离线源通过 `-NuGetConfig` 指定。

首次搭建建议从仓库根目录运行 [Build.ps1](../../Build.ps1)，附加 `-Part client`。根脚本会先准备内辅，再构建登录器。**单独构建登录器**时，`-GameDirectory` 需指向有配套 `DNF.exe` 的目录，并且已准备好 `xkr32` 四个文件。内辅若放在别处，`-AssistDirectory` 指向包含 `xkr32` 的上级目录。游戏本体和内辅文件由发布者另行提供。

完整安装布局参见[客户端操作手册](../../OPERATIONS.md#1-首次安装与目录选择)。将 `profile.json` 放在外层入口旁，或在构建时使用 `-ProfilePath`。未指定时构建结果不带这个文件。

### 更新和完整发行

以下示例在本目录执行。目录和文件名按实际位置替换。`-UpdatePackage` 只打包 `app` 内的内容，目标压缩包应尚未创建。

~~~powershell
.\Build.ps1 -GameDirectory 'D:\DNF90-Open' -OutputDirectory 'D:\Mo90Build\Launcher01' -ProfilePath 'D:\Mo90Public\profile.json' -UpdatePackage 'D:\Mo90Build\launcher-app.zip'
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

更换网关地址、证书、游戏发行或资源版本后，随包提供配套的公开配置。不要将服务端配置、管理凭据、设备会话或本机 `.purplemagic` 缓存放进玩家包。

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
