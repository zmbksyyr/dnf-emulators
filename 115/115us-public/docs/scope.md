# 发布范围、依赖与缺件

[项目首页](../README.md) · [文件级平台差异](platforms.md) · [源码摘要](SHA256SUMS.txt)

## 来源

本次从工作目录中的现行文件制作独立快照。原开发仓库的提交历史、其他远端配置和运行环境未导入。目录映射用于查阅原工程的历史记录。

| 公开目录 | 来源工程中的位置 |
|---|---|
| windows/server | Windows 主线 115-main 下的 server/work/dfo-lan |
| linux/server | Ubuntu 22.04 数据盘分支下的同名模块 |
| windows/launcher、linux/launcher | 两个分支各自的 115us-dfolauncher-master，含 gm 子模块 |
| windows/legacy-launcher | 115-main 的 launcher 目录，含 src/gm 与 src/launcher |
| tools/cloud-manager | 云服务端控制工具的工作台源码 |
| tools/server-launcher | 115-main/tools 中的 C# 启动器与网络检查 |
| tools/cloud-sync | 云服资料同步器中的 CloudSnapshot.cs |
| tools/equipment、tools/skills | 开发资料中的装备模拟器、技能词条生成器 |
| reference | 交付与验收、合并记录、开发笔记、PVF 知识库、批次记录的整理和摘录 |

## 哪些内容需要另行准备

| 位置 | 缺件或差异 | 直接影响 |
|---|---|---|
| server/internal/game/protocol | templates 目录中的 account-options-current.bin 和 unified-charac-options-current.bin | Go 的 embed 指令在编译时需要二者 |
| launcher/gm/internal/servercompat/game/protocol | 同名的两份模板 | GM 兼容层也有独立引用 |
| server/internal/catalog/pvf 及 GM 兼容层 | 部分资源保护相关实现未收录 | 相关包缺少定义，仅供阅读 |
| server/cmd 和 internal/toolcmd | 未附带原始抓包、追踪与特定数据分析工具 | 部分调试入口及其引用不能构建 |
| launcher/internal/appui | livebg/default.webm 及部分界面图片 | 编译嵌入或页面显示依赖原资源 |
| launcher/internal/gmbridge、internal/modtool | 原始 bundle.zip 未收录 | 内置 GM 或模组工具资源包不完整 |
| launcher/third_party/go-webview2/webviewloader | sdk 下各体系结构的 WebView2Loader.dll | 仅保留源码和许可，需匹配的 SDK 文件 |
| launcher/gm/internal/dllbridge | 原生 DLL 成品 | 客户端扩展无法由当前目录直接分发 |
| launcher/build | icon.ico、编译生成的 syso 等 | 部分资源打包脚本依赖这些文件 |
| tools/cloud-manager | GroupCard.png 和实际本地配置 | 项目声明嵌入图片。构建者应使用有权分发的图片及自有配置 |
| tools/equipment、tools/skills | 大型导出数据、抓取结果和配套媒体 | 页面可供参考，不能保证直接离线展示完整数据 |
| client-patchs | 只保留选定源文件，省略部分宿主、进程诊断、历史实验和资源记录 | 不代表能直接加载或对应已经验收的客户端 |

未包含原生游戏文件、PVF/NPK、存档、活动服务器连接资料、日志、运行态缓存、工具链、完整测试夹具和安装包。历史大表、部分配置导出、生成资源与第三方二进制亦未纳入。公开副本清空旧启动器的预填管理口令及部分联系信息，并将发现的部署地址改成文档示例。请勿把历史配置当作现行生产默认值。

## 如何复核内容

[SHA256SUMS.txt](SHA256SUMS.txt) 按相对路径列出源码和配套配置的 SHA-256。它不包含首页、参考笔记、此说明及摘要文件本身。核对时应使用 Git 中保存的原始字节，自动换行转换会改变结果。

本次仅做文件筛选、敏感信息检查、来源对照和版本管理检查。没有执行构建脚本、Go 编译、vet、自动测试、游戏启动或云服部署。历史脚本中的盘符和目录是原开发环境的约定。先还原依赖和路径关系，再在隔离环境中评估适用性。

## 许可文件

- [原仓库保留的根许可证](../LICENSE)
- [服务端来源项目 GPLv3](../windows/LICENSE) · [Linux 树副本](../linux/LICENSE)
- [WebView2 Go 封装](../windows/launcher/third_party/go-webview2/LICENSE) · [SDK 许可](../windows/launcher/third_party/go-webview2/webviewloader/sdk/LICENSE.txt)
- [MinHook](../windows/client-patchs/adventure-elite/vendor/minhook/LICENSE.txt) · [Blowfish 实现许可](../windows/server/internal/game/wire/LICENSE.blowfish)

路径映射仅表示来源。各模块原有版权声明和许可条件仍应分别核对。
