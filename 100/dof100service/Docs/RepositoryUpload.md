# 将完整源码导入仓库

当前本地主仓库为 `S9A1`，主分支为 `main`；服务端直接放在 `Server/`，测试插件源码放在 `Plugins/QuickTest100/`。本机 `origin` 指向 `https://codeberg.org/hongye/Server100.git`，远端上传另行执行。

## 应上传哪些文件

交付ZIP的`Repository/`是完整上传集合。将其中全部内容放到仓库根目录，包含`.gitignore`、`.gitattributes`和`.forgejo`等隐藏文件。不要再增加一级Repository目录，也不要把外层交付说明和Checks当作服务端源码依赖。

集合包含五项目源码与测试、README、AGENTS、CONTRIBUTING、Docs、第三方来源/许可状态、配置示例、Tool、BAT入口、ClientTools、[测试插件源码](../Plugins/QuickTest100/README.md)，以及[资源清单](../Server/Data/resource-manifest.json)明确登记的四个运行资源。PVF约300MB，是包体主要部分；未使用Git LFS或外部资源下载，不要只上传文本而漏掉Data。

不含原Git对象/私有历史、编译输出、.NET运行时、玩家数据库、个人配置、抓包、dump、客户端或启动器二进制。`SourceOrigin.json`保留初始来源和历史摘要，当前文件身份以当前 Git 提交和源码摘要为准；原包外层清单仅作为历史记录保留。后续不要整目录压缩已经运行过的仓库作为公开源包，应按Git跟踪范围导出。

## 导入新仓库

若使用全新空仓库，可将本集合复制到其检出根目录，再检查并提交：

```powershell
git status --short
git add .
git diff --cached --stat
git commit -m "[项目] 导入服务端源码与开发文档"
```

直接解压得到的目录没有Git历史，可先`git init`并在该仓库设置自己的提交身份。已有仓库先保留修改、检查历史和规则，在独立分支导入并审查差异；不要嵌套初始化、覆盖未知改动或强制推送。仓库地址、分支和推送由维护者自行配置，本包没有预设远端，也没有代为发布。

顶层许可证仍待定，见[LICENSE_STATUS](../LICENSE_STATUS.md)。这不是正式开源授权；不得从第三方子目录许可推导整个项目的许可。保留[THIRD_PARTY_NOTICES](../THIRD_PARTY_NOTICES.md)及[资源来源](BundledResources.md)，正式对外发布前由维护者落实许可与贡献授权。

## 下载者如何运行

下载者安装Git、.NET 10 SDK，使用Windows PowerShell 5.1，首次编译需要NuGet访问。完整源码已携带服务端所需资源；双击`Tool/Commands/START_SERVER.bat`会检查资源、准备本机配置、必要时创建本地Git源码快照，自动编译后独立运行服务端。源码放在其他Git仓库中时应自行明确导入或移到独立目录。日常启停用“一键启动.bat”和“一键关闭.bat”，单独服务端停止用`Tool/Commands/STOP_SERVER.bat`，细节见[README](../README.md)及[Setup](Setup.md)。

客户端是独立配套。将[ClientTools](../ClientTools/README.md)的工具复制到匹配客户端DNF.exe旁，按文档另备匹配启动器后运行START_CLIENT.bat。只启动服务端不需要本机客户端；当前客户端连接方案为本机回环，不代表已支持云端或局域网。

## 上传后的验证与协作

从远端全新检出，再运行`Tool/Commands/BUILD.bat`、`Tool/Commands/TEST.bat --suite basic`、`Tool/Commands/CHECK_RESOURCES.bat`及`python Tool/Check-PublicSource.py --root .`。在独立数据目录验证启动、停止与端口；需要游戏验收时另配匹配客户端。截图、Sent或历史通过不能替代当前身份的验收。外部原始回放另需私有证据，按[Testing](Testing.md)显式配置。

修复从[CONTRIBUTING](../CONTRIBUTING.md)、[AGENTS](../AGENTS.md)、[RepairGuide](RepairGuide.md)和所属模块开始；任务与PR模板已在Docs/Templates及.forgejo中。AGENTS只规定AI协作方法，当前没有自动AI审阅机器人或已验证远端CI；这些仓库服务需另行配置并实际验证。
