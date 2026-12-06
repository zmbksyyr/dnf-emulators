# RSFeatures 研发交付

面向接手的 AI 与研发人员，提供 95JP / ARAD 的账号统计、每日活跃度和按键连发源码、资源及接入证据。**这是源码交付，不是玩家安装包，也不是 Go 90CN 的可直接加载插件。** 不含游戏 EXE、宿主/插件 DLL、PVF CLI 或完整 Script.pvf。

## 从这里开始

1. 阅读 [DEVELOPMENT.md](DEVELOPMENT.md)：真实实现、端到端链路、模块摘要、服务端接入、构建和验收矩阵。
2. AI 接手按 [AGENTS.md](AGENTS.md) 的顺序执行；资源接入看 [PVF与NPK接入.md](PVF与NPK接入.md)。
3. 在本目录执行 `build.cmd`、`tests\verify.cmd`；输出只在 ignored `build/`，不纳入交付。

| 位置 | 内容与边界 |
| --- | --- |
| [src/](src/) | 可独立构建的 Win32 RS.dll 工程；三个功能均在 features.cpp 实现 |
| [tests/](tests/) | 从真实函数抽取的统计节流、resize 和 HUD 绑定隔离回归 |
| [resources/](resources/) | 四份磁盘面板、唯一 PVF overlay、两份新增 NPK 和三个 JSON；原目标无独立生成素材源图 |
| [host-reference/](host-reference/README.md) | GameNative、宿主及 AutoFire 参考；不承诺复现当前宿主二进制 |
| [server/](server/README.md) | C# / SQLite 接入补丁、新源码和自测，不是完整服务端 |
| [installer/](installer/README.md) | .NET 2.0 安装算法源码、仅编译入口和历史载荷契约；属于研发参考，不自含 PVF 内核或完整载荷，不可直接安装 |
| [verification/](verification/README.md) | 资源映射、历史回归/安装证据及本次研发验证；不替代实机验收 |
| [来源与授权.md](来源与授权.md) | 原始来源与授权事实，保留待核实边界 |
| [MANIFEST.sha256](MANIFEST.sha256) | 本次交付所有文件（不含清单自身和构建缓存）的 SHA256 |

源码入口只有本目录这一套；资源必须按目标客户端已有内容语义合并，不能整目录覆盖客户端。历史安装文件摘要仅表示曾有的组合，不代表相关二进制随本次交付。最新组合的游戏内显示、交互、统计和奖励仍需目标环境验收。
