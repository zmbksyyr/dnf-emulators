# 雾神版本服务端

使用 Rust 与 SQLite 的本地游戏服务端，当前提供频道目录、普通频道、幽暗岛频道和本机网页管理。目标是逐步完善雾神版本的多人玩法。默认使用一个本地账号，可在受控环境[配置第二个本地账号](文档/开发/实例配置.md#第二个本地账号)。新建存档时各账号名册为空，需要自行创建角色。

数据库结构以[迁移注册表](crates/store/src/migrations/mod.rs)为准。首次打开空库时自动建表，后续按[数据库迁移规范](文档/规范/数据与事务.md#数据库迁移)升级。此前的开发存档请单独保留，使用新路径创建正式存档。

[文档导航](文档/README.md) · [功能状态](文档/功能状态.md) · [功能规划](文档/规范/功能演进与验收.md) · [开发约定](CONTRIBUTING.md) · [安全说明](SECURITY.md)

欢迎加入 [Discord 讨论群组](https://discord.gg/R3tbsfaBar)，交流使用经验、反馈问题和讨论开发。

## 仓库与开发入口

[Cargo 工作区](Cargo.toml)由一个宿主和五个库组成。`src/` 负责启动、网络、运行时、本机管理和日志。`crates/` 下的 `application` 编排请求，`game` 持有领域规则，`resources` 动态解析 PVF，`wire` 处理协议，`store` 负责 SQLite 与事务。根 `resources/` 另存既有模板及调试样例，`tests/` 放跨层验证，`scripts/` 提供检查。

开发从[开发指导](文档/开发/开发指导.md)开始。按[目录结构与命名规范](文档/规范/目录结构与命名规范.md)定位，新增功能参照[接入示例](文档/开发/新增功能接入指南.md)。

## 第一次运行

在 Windows x64 上准备 Rust 2024 工具链、Visual Studio C++ 构建工具及 Windows SDK。在仓库根目录执行以下命令。首次构建需要获取 [Cargo.lock](Cargo.lock) 锁定的依赖。

```powershell
cargo run --locked -- check
```

这会以 Debug 内置调试数据和内存库检查初始化。输出中 `0 roles` 表示空名册，命令不会启动监听。需要独立运行时，在空闲端口和新目录下使用[最小配置](文档/示例/最小配置.json)。

```powershell
$dir = Join-Path 'data' ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $dir | Out-Null
$config = Join-Path $dir 'server.json'
Copy-Item -LiteralPath '文档/示例/最小配置.json' -Destination $config
cargo run --locked -- serve $config
```

就绪后，核对实例目录里的 `ready.json` 和进程号。最小配置的频道目录端口为 `40701`，管理页面在 [本机管理](http://127.0.0.1:40703/)。前台按 Ctrl+C 有序停止。再次启动请用同一个配置文件。后台启动和精确停服见[构建与运行](文档/开发/构建与运行.md)。

## 使用原生资源

自行准备有权使用的雾神版本 `Script.pvf`。按[实例配置](文档/开发/实例配置.md)复制 [server.example.json](server.example.json)，确认路径和端口后再检查。配置中的相对路径从配置文件所在目录解析。

```powershell
cargo run --locked --release -- check server.local.json
```

Debug 可以使用原生资源、离线调试样例或显式混合调试。Release 运行必须提供 PVF。两种构建都不会自动创建角色。调试库和正式存档请分开使用。

## Windows 玩家包

合并到 `master` 或手动运行 [Windows 构建](.github/workflows/windows.yml) 后，可在 Actions 运行页下载玩家 ZIP，保留 **3 天**。推送 `v1.2.3` 格式的新标签会自动创建 GitHub Release 并附上玩家 ZIP。正式版附件随版本长期保留。

在仓库根目录运行 `pwsh -NoProfile -File scripts/package-release.ps1` 生成玩家 ZIP。构建环境、输出目录和使用方式见[生成 Windows 玩家包](文档/开发/发布前检查.md#生成-windows-玩家包)。

## 贡献与许可

欢迎提交改进。请先阅读[提交与 PR 规范](CONTRIBUTING.md#提交与-pr-规范)，每个功能点独立提交、单独提 PR，并说明改动前后的表现和验证结果。

修改玩法前先读[模块扩展与归属](文档/规范/模块扩展与归属.md)，按[定向验证](文档/开发/定向验证.md)选择用例。提交前移除私有数据。自有源码采用 [GNU AGPL 第三版](LICENSE)（`AGPL-3.0-only`）。[第三方材料与许可](THIRD_PARTY_NOTICES.md)列出依赖及仍需确认的分发边界。
