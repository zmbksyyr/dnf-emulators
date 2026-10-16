# S9A1 / Server100

面向匹配 DNF100 客户端的本地服务端，包含 **C# / .NET 10 服务端、SQLite 存储、抓包工具、启动器、资源兼容工具和客户端测试插件源码**。

已接入账号、角色、城镇、技能、任务、资产、商店、邮件及格兰之森、天空之城和后续主线资源副本流程。当前支持范围和未完成项见[功能状态](Docs/Features.md)。

## 启动

需要 Windows x64、Git、.NET 10 SDK、Windows PowerShell 5.1，以及匹配的完整客户端。启动器和资源兼容工具可从本仓库编译，首次编译需要访问 NuGet。

Git 仓库不提供 `Script.pvf`，需自行提供与客户端一致的 PVF 文件（支持自行修改）。一键启动可从客户端准备服务端副本，也可手动放到 `Server/Data/Pvf/Script.pvf` 后按[Setup](Docs/Setup.md)检查资源；服务端将其作为本地只读输入。

首次使用可直接双击“一键启动”或“编译并启动”：尚未保存客户端路径时会弹窗选择 `DNF.exe`，即使自动发现附近的客户端也需首次选择；脚本从同目录读取 `Script.pvf`。显式传入 `-ClientDirectory` 时使用指定目录，非交互和仅服务端模式保留各自行为。服务端缺少 PVF 时，从所选客户端准备非空 PVF 的本地副本，不限制固定大小或 SHA256；缺少启动器或资源兼容工具时，自动成对编译并安装。已有工具齐全时复用，“编译并启动”会强制重编译工具；两个日常入口均不执行开发自测。

也可提前单独编译并安装客户端工具：

```powershell
.\Tool\Commands\BUILD_CLIENT_TOOLS.bat -ClientDirectory "D:\DNF\DNF100"
```

此入口构建 `DNF100Launcher.exe` 与配套 `ResourceCompatibility`，按实际产物哈希登记到客户端 `LocalTools/SourceBuilds`；之后使用下面的日常启动入口。安装前关闭该客户端。仅编译时省略 `-ClientDirectory`，候选留在 `Work/ClientToolsBuild`。详细步骤见[客户端工具](ClientTools/README.md)。

| 入口 | 用途 |
| --- | --- |
| [一键启动.bat](一键启动.bat) | 关闭旧会话，按需编译，启动服务端、实时抓包和客户端 |
| [编译并启动.bat](编译并启动.bat) | 强制编译后启动，不执行测试 |
| [一键关闭.bat](一键关闭.bat) | 关闭本项目的客户端、启动器、服务端和抓包窗口 |
| [工具菜单.bat](工具菜单.bat) | 配置、测试、日志、抓包和资源检查 |

找不到客户端、已保存路径失效或目录缺少必需文件时，会弹窗重新选择 `DNF.exe`。验证和准备完成后，客户端与启动器路径保存在本机 `Server/config/local.json`。取消选择或构建失败时保留原配置，停止本次启动。

也可指定客户端目录：

```powershell
.\一键启动.bat -ClientDirectory "D:\DNF\DNF100"
```

默认连接 `127.0.0.1`，频道端口 `7001`、游戏端口 `10019`。当前客户端连接方案用于本机运行。详细配置见[开始使用](开始使用.md)和[Setup](Docs/Setup.md)。

## 编译与测试

从仓库根目录执行：

```powershell
.\Tool\Commands\BUILD.bat
.\Tool\Commands\TEST.bat
.\Tool\Commands\START_SERVER.bat
```

第三条命令仅启动服务端。构建输出位于 `Server/artifacts`；TEST默认快速smoke，使用独立合成数据，不需要客户端。普通修复可用`TEST.bat --group quests`或`--case '<用例名称子串>'`运行受影响回归；`--list`查看用例，`--rerun-failed '<JSON报告路径>'`复跑失败项。源码、配置和产物哈希匹配时复用构建，源码变化自动构建，`--rebuild`强制重编译。

公共静态检查与smoke使用 `.\Tool\Commands\CHECK.bat`，另需 Python 3，也可用`--group`/`--case`选择回归。完整basic用`CHECK.bat --all`或`TEST.bat --suite basic`显式执行，完整full用`TEST.bat --suite full`；完整套件按需要选择，不是普通修复的默认门槛。开发与验证要求见[CONTRIBUTING](CONTRIBUTING.md)、[AGENTS](AGENTS.md)和[Testing](Docs/Testing.md)。

## 构建 Release 发布包

双击根目录的[构建Release.bat](构建Release.bat)，或运行 `.\Tool\Commands\PUBLISH.bat`。脚本冻结当前源码，在临时隔离目录构建 Windows x64 自包含服务端，输出到 `dist/Server100-win-x64-时间戳/`，同时生成同名 ZIP 和 `.zip.sha256`。构建完成后显示路径；双击运行时窗口保留，便于查看成功或失败信息。

构建机器需要 Git、.NET 10 SDK、NuGet 访问，以及本地 `Server/Data/Pvf/Script.pvf`。收件人无需安装 .NET，按包内 README 启停服务端。包内包含四个配套运行资源，不包含客户端、客户端工具、玩家存档、个人 `local.json` 或抓包。构建不启停现有服务，也不替换在线程序；未提交的当前源码会纳入快照并在发布身份中标记。详情见[程序包分发](Docs/Distribution.md)。

## 客户端测试插件

源码位于 [Plugins/QuickTest100](Plugins/QuickTest100/README.md)，包含原生 DLL、加载器、构建脚本和独立测试，随主仓库管理。

| 按键 | 功能 |
| --- | --- |
| 单独 Insert | 开关当前及后续房间的怪物秒杀 |
| 单独反引号（Esc 下方） | 开关城镇移速 ×5、副本移速 ×3 |

功能默认关闭。插件需匹配客户端版本；游戏内效果由用户验收。

构建需要 PowerShell 7、.NET 10 SDK 和 Zig 0.16.0：

```powershell
pwsh -NoProfile -File .\Plugins\QuickTest100\BUILD.ps1 -Compiler "<zig.exe 路径>"
```

构建结果写入 `Plugins/QuickTest100/Work`。构建不自动部署；安装、版本选择和日志见[插件说明](Plugins/QuickTest100/README.md)。

## 目录与数据

| 路径 | 内容 |
| --- | --- |
| `Server/src`、`Server/tests` | 服务端五项目源码与测试 |
| `Server/Data` | 频道脚本、sk.dat、资源解码配置及校验清单；PVF由用户在本地补齐 |
| `Plugins/QuickTest100` | 客户端测试插件源码 |
| `ClientTools` | 客户端启动与插件加载脚本 |
| `ClientTools/Launcher`、`ClientTools/ResourceCompatibility` | DNF100Launcher 与贴图、音乐、音效路径兼容工具源码及生成器 |
| `Tool` | 编译、启停、抓包和仓库检查工具 |
| `Docs` | 配置、协议、模块和开发说明 |

玩家数据库位于 `Server/runtime/data`；完整应用层原始帧和可解码明文写入 `Server/runtime/logs/frames.jsonl`，实时窗口日志位于 `Server/runtime/logs/captures/<id>/packets.log`。抓包与解码范围见[Capture](Docs/Capture.md)。

## 仓库范围

主分支为 `main`，远程地址为 [codeberg.org/hongye/S9A1](https://codeberg.org/hongye/S9A1)。服务端与测试插件位于同一仓库，服务端直接放在 `Server` 下。

仓库包含服务端、启动器、资源兼容工具、插件的源码、文档、配置示例，以及[资源清单](Server/Data/resource-manifest.json)中 `IncludedInGit=true` 的三个运行资源：频道脚本、sk.dat和资源解码配置。`Script.pvf` 保留在本地并由Git忽略，禁止重新加入跟踪；清单中的 PVF 大小与 SHA256 仅保留为来源参考，不限制本地修改。客户端、启动器二进制、编译输出、玩家数据库、本机配置和原始抓包不提交。后续上传步骤见[RepositoryUpload](Docs/RepositoryUpload.md)。

非官方研究项目，顶层许可证待定。保留[资源来源](Docs/BundledResources.md)、[许可状态](LICENSE_STATUS.md)和[第三方通知](THIRD_PARTY_NOTICES.md)。
