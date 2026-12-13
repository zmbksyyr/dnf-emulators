# 服务端管理器

Windows 桌面管理工具，包含服务器监控、启停、拍卖行、GM 操作、活动管理和副本次数页面。它与仓库中的 FreshRoot 服务端配套使用。网页版 GM 位于 [GmWeb](../GmWeb)，可单独编译运行。

## 下载后编译

请下载并解压完整仓库，保留 `ServerManager`、`GmWeb`、`tools` 等目录的相对位置。四个 BAT 入口共用 `tools/Build-Module.ps1`，不需要手动输入构建命令。

| 编译内容 | 仓库根目录入口 | 模块内入口 | 构建工具 |
| --- | --- | --- | --- |
| 服务端管理器 | `一键编译服务端管理.bat` | `ServerManager/一键编译.bat` | Flutter、Visual Studio C++ 桌面工具和 Windows SDK |
| 网页版 GM | `一键编译GM.bat` | `GmWeb/一键编译.bat` | .NET 10 SDK |
| FreshRoot 服务端 | `一键编译.bat` | — | .NET 10 SDK |

Flutter 版本需要满足 [pubspec.yaml](pubspec.yaml) 中的 Dart SDK 约束。脚本优先使用 `FLUTTER_ROOT` 指定的 SDK，其次查找 PATH 中的 `flutter`，最后检查 `D:\flutter`、`C:\flutter`。其他安装位置可以配置 PATH 或 `FLUTTER_ROOT`，无需修改脚本。Visual Studio 安装器中需选中“使用 C++ 的桌面开发”及 Windows SDK。

双击对应 BAT 后，脚本会恢复依赖、构建 Release，并显示结果和输出位置。失败时窗口保留，详细错误位于该模块的 `build.log`。服务端管理器编译时会自动使用空闲的 P—Z 盘作为临时路径，兼容中文仓库路径；结束后解除映射。插件连接仅生成在项目的缓存目录内，不修改 Windows 开发者模式。

命令行或自动化调用可附加 `-NoPause`，成功退出码为 0，失败为非零：

```bat
一键编译服务端管理.bat -NoPause
一键编译GM.bat -NoPause
```

## 输出与启动

| 程序 | 默认输出目录 | 启动文件 |
| --- | --- | --- |
| 服务端管理器 | `ServerManager/build/windows/x64/runner/Release/` | `server_manager.exe` |
| 网页版 GM | `GmWeb/bin/Release/net10.0/` | `GmWeb.exe` |

发布或移动程序时，请复制整个输出目录，包含 DLL 和 `data` 等文件。单独复制 EXE 会缺少运行依赖。GM 还需要 .NET 10 运行时；管理器控制 FreshRoot 时，服务端同样需要 .NET 10 运行时。

可以直接运行构建目录中的程序。需要移动时，建议把管理器的整个 Release 目录放在服务端目录附近，首次打开后核对服务配置。网页版 GM 启动后，用浏览器访问 `http://localhost:5051/`；它与桌面管理器是两个程序。

## 首次配置服务端

1. 先通过仓库根目录 `一键编译.bat` 编译 FreshRoot。
2. 打开 `server_manager.exe`，在“服务器监控”的服务配置中检查 FreshRoot 目录。
3. 新配置会从 EXE 所在位置和当前目录向上查找仓库，或查找旁边的 `FreshRoot` 目录。自动识别失败时，手动选择包含 `config.json`、启动 BAT 和 `state` 数据目录的服务端根目录。
4. 确认 `store.json` 指向这套服务端的 `state/store.json`；不要误选其他测试目录。尚未运行的服务端可能还未生成存档文件。
5. 确认启动和停止 BAT 路径并保存。仓库默认使用根目录的 `一键启动.bat`、`停止服务器.bat`，旧目录布局也可自行选择 `Start-Server.bat`。

配置保存在管理器 EXE 旁的 `server-manager-config.json`。已有配置会继续使用保存值，移动程序或更换服务端目录后应重新核对。新配置默认连接本机 `127.0.0.1`，游戏端口 `10019`、频道端口 `7001`；实际服务地址和端口以服务端的 `config.json`、`server-ip.txt` 与启动 BAT 为准。

## 使用各模块

### 服务器监控

用于启动、停止、重启服务端，查看运行状态和 `log/server.log`。启动和停止按钮调用配置中的 BAT。编译程序不会自动启动服务端。

### GM 工具与副本次数

在线操作通过服务端 GM 命名管道执行，需要服务端正在运行，并且管理器的 `store.json` 路径与服务端一致。发放物品、修改角色、任务和次数等操作按各自界面提示执行；要求角色离线时，先退出到选角界面。

物品、任务名称搜索使用 EXE 旁的 `items.json`、`quests.json`、`strings.json`。可以通过 GmWeb 的索引工具生成后放入管理器目录。没有索引时，名称搜索不可用，其他功能按界面支持情况使用。

### 拍卖行

管理对应服务端的 `state/auction.json`。离线写入操作需要停止服务端，避免覆盖运行中的拍卖数据。先确认数据路径，再按界面提示操作。

### 活动开关与成长模式

桌面管理器的“GM 工具 → 活动管理”用于活动总开关、单项活动和时间设置。服务端运行时通过 GM 管道保存；停服时读取对应的 `state/activities.json`。

“刃影之歌／加速成长”的资源模式一键切换位于 **网页版 GmWeb 的活动管理卡片**。使用时保留仓库根目录的 `成长活动保留` 文件夹，其中包含 `profiles.json` 和两份模式数据。

切换前关闭游戏、停止服务端，并开启活动总开关。网页会检查进程、现有 PVF 和预设哈希，通过后同步修改匹配的 `Script.pvf` 与活动开关。仓库布局下，配置使用仓库根目录的 `state/activities.json`；客户端可放在仓库根目录或其上级目录附近的 `DNF_SEASON4_OB_V34.1.6.0` 文件夹中。修改过且不匹配预设哈希的 PVF 会拒绝切换，应先核实版本。切换成功后再启动服务端和客户端。

## 常见问题

| 现象 | 检查方法 |
| --- | --- |
| 找不到 Flutter | 配置 `FLUTTER_ROOT` 或 PATH，确认 SDK 的 `bin/flutter.bat` 存在。 |
| Windows 构建工具缺失 | 安装 Visual Studio C++ 桌面工具与 Windows SDK，查看 `ServerManager/build.log`。 |
| 临时构建盘符不可用 | 检查 P—Z 盘是否已全部占用，或系统是否限制 `subst`。 |
| .NET 编译失败 | 确认安装的是 .NET 10 SDK，并查看 `GmWeb/build.log`。 |
| 程序提示缺少 DLL 或资源 | 复制整个输出目录，检查 `data` 和 DLL 是否齐全。 |
| GM 连接失败 | 确认服务端运行、`store.json` 路径一致，并查看服务端日志。 |
| 移动目录后读取了旧存档 | 修改 EXE 旁保存的配置，核对实际服务端根目录和存档路径。 |
| 成长模式禁止切换 | 先关闭游戏和服务端；再检查活动总开关、模式数据和 PVF 哈希提示。 |

`build`、`bin`、`obj`、编译日志、玩家数据、索引和本机配置属于本地输出或运行数据，不需要上传仓库。
