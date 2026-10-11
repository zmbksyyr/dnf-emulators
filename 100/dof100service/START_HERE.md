# 操作入口速查

先看[README](README.md)，需要选择功能时看[Docs索引](Docs/README.md)。安装Git/.NET10 SDK并保留完整仓库，配套Data资源已经包含；源码ZIP直接双击根START_SERVER.bat，首次会自动核对资源、建立本地源码快照并编译。

资源单独检查：[CHECK_RESOURCES.bat](CHECK_RESOURCES.bat)。不必到旧项目或研究电脑寻找文件；具体见[配套资源说明](Docs/BundledResources.md)。

| 文件 | 作用 | 对应说明 |
| --- | --- | --- |
| [MENU.bat](MENU.bat) | 总菜单，保留错误及结果 | [README](README.md) |
| [INIT_CONFIG.bat](INIT_CONFIG.bat) | 从公开模板创建本机local.json，保留已有配置 | [Setup](Docs/Setup.md) |
| [CHECK_RESOURCES.bat](CHECK_RESOURCES.bat) | 核对仓库已配齐的四个运行资源 | [配套资源](Docs/BundledResources.md) |
| [BUILD.bat](BUILD.bat) | 编译五项目，默认Release | [Testing](Docs/Testing.md) |
| [TEST.bat](TEST.bat) | 基础测试；full显式外部证据 | [Testing](Docs/Testing.md) |
| [START_SERVER.bat](START_SERVER.bat) | 自动编译源码并启动服务；失败保留交互窗口 | [Setup](Docs/Setup.md) |
| [ClientTools/START_CLIENT.bat](ClientTools/START_CLIENT.bat) | 复制到DNF.exe旁边，独立启动客户端连接已运行的服务 | [ClientStartup](Docs/ClientStartup.md) |
| [LAUNCH_CLIENT.bat](LAUNCH_CLIENT.bat) | 可选历史同机研究联调，普通运行无需使用 | [ClientStartup](Docs/ClientStartup.md) |
| [STOP_SERVER.bat](STOP_SERVER.bat) | 请求正常停止本实例 | [Setup](Docs/Setup.md) |
| [CAPTURE_START.bat](CAPTURE_START.bat) | 启动现有完整帧记录服务 | [Capture](Docs/Capture.md) |
| [CAPTURE.bat](CAPTURE.bat) | 抓包菜单或应用帧快照 | [Capture](Docs/Capture.md) |
| [CAPTURE_NETWORK.bat](CAPTURE_NETWORK.bat) | 可选TShark网络抓包 | [Capture](Docs/Capture.md) |
| [CHECK.bat](CHECK.bat) | 公开范围/链接、构建及基础测试 | [Testing](Docs/Testing.md) |
| [PUBLISH.bat](PUBLISH.bat) | 自包含Windows x64程序目录 | [Distribution](Docs/Distribution.md) |
| [PRECHECK_INPUTS.bat](PRECHECK_INPUTS.bat) | 冻结研究输入专项，需原始证据 | [Testing](Docs/Testing.md) |

START.bat/STOP.bat/MANAGE.bat属于已有兼容入口，实际目标同为Next；推荐新用户使用上表明确入口。修复时先读[CONTRIBUTING](CONTRIBUTING.md)、[AGENTS](AGENTS.md)和[RepairGuide](Docs/RepairGuide.md)，不要先通读所有研究材料。
