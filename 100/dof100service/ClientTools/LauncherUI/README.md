# S9A1 本地登录器 UI（试用版）

这是从复刻启动器布局迁入的 WebView2 宿主。它默认进入 `local` 本地单机模式，不调用远程账号接口。源码仓库的“一键启动”和“编译并启动”已接入登录器：先关闭旧会话，按源码摘要及产物哈希准备 `Work/LauncherUI` 下的独立版本，再打开窗口。点击“启动游戏”时，源码模式调用 `Tool/Local-Run.ps1 -NonInteractive`，发布包模式调用 `Start-Game.ps1`，因此关闭、资源准备、服务端就绪与客户端兼容启动仍由原入口负责，调用不会再次打开登录器。

“编译并启动”会强制编译登录器，并把 `BuildRun` 传给后续源码启动。项目已保存目录和显式 `-ClientDirectory` 会带入窗口，超时、抓包及已停止数据备份选项继续传递；一键关闭按路径、PID、启动时间及参数核对本项目登录器后关闭。高级入口的 `-ServerOnly`、`-NonInteractive` 保留直接运行行为。

## 源码运行

从仓库根目录执行：

```powershell
dotnet run --project .\ClientTools\LauncherUI\LauncherUI.csproj -- --root (Resolve-Path .)
```

首次运行需要安装 WebView2 Runtime。客户端目录也可以预先设置：

```powershell
$env:S9A1_ROOT = (Resolve-Path .).Path
dotnet run --project .\ClientTools\LauncherUI\LauncherUI.csproj
```

## 发布试用版

```powershell
dotnet publish .\ClientTools\LauncherUI\LauncherUI.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o .\Work\LauncherUI
```

发布后运行 `Work\LauncherUI\S9A1LauncherUI.exe`。发布目录的上级目录需要包含 S9A1 发布包的 `Serve100.Host.exe`、`Start-Game.ps1`、`ClientTools` 和 `Server`；源码运行时用 `--root` 指定仓库根目录。

## GM 工具与客户端目录

左侧导航固定提供“GM 工具”和“在线同步”，不再显示空的悬浮工具箱。GM 页面显示当前客户端目录；首次打开页面时自动解析已选客户端，也可更换目录或重新解析。目录优先级为显式启动参数、项目运行配置（含环境变量覆盖）、登录器保存的目录。源码模式只将本项目的 `Server` 目录交给索引器，索引输出按项目隔离；切换客户端时清除旧目录的搜索结果和角色列表。

## 源码版在线同步

点击左侧“在线同步”：页面先读取本机 HEAD，点击“检查更新”获取 origin 的最新提交信息（不修改当前源码），查看待更新列表后点击“同步并编译启动”。每条提交显示短哈希和标题，可展开完整哈希、作者、时间及完整说明；远端新增和本地独有提交分别列出，不截断历史。更新后列表标记为“本次更新”，当前 HEAD 切换为实际应用的提交。检查后本机 HEAD、跟踪分支或远端目标变化时停止同步，要求重新检查。

同步页显示当前阶段、经过时间和 Git 实际下载进度；没有可计算的整体百分比时使用不定进度条。覆盖连接检查、下载、备份、应用源码、编译登录器/客户端工具/服务端及启动等待。网络失败保留本机 HEAD，提示检查网络、权限和 Git 代理/VPN；检查过程可取消，失败后可重新检查。源码版不读取 Release ZIP 更新清单，也不自动拉取代码；普通“启动游戏”继续使用本地代码。

同步复用 `Tool/Local-Run.ps1 -Mode BuildRun -NonInteractive -SyncOrigin`：持有现有启动锁并关闭本项目旧游戏会话，强制 fetch 当前分支跟踪的 origin 分支；没有 origin 跟踪设置时使用 origin 上的同名分支。随后保存原 HEAD 及暂存、未暂存、未跟踪文件的恢复引用，将源码对齐远端提交，编译登录器、配套工具与服务端并启动游戏。不会自动合并本地改动，也不推送远端。正在运行的登录器保留到本次启动结束，新登录器产物下次打开生效。

本机 `local.json`、忽略的 PVF 和运行存档原位保留，不执行 `git clean`。远端文件与本地保留文件冲突、远端包含运行数据、分离 HEAD、正在合并/变基或拉取失败时停止；编译或启动失败也不会报告同步启动成功。Git 单步超时三分钟后终止该子进程树。恢复及失败记录保存在 `Work/OriginSync/<时间及标识>/sync.json`，其中 `BackupRef` 保留原提交，`WorktreeRef` 保留原暂存区、工作区和未跟踪文件。恢复时先关闭游戏和服务端，从 `BackupRef` 建立恢复分支，再按需执行 `git stash apply --index <WorktreeRef>`，不要把恢复内容自动叠加到新的线上代码上。

**尚未推送到 origin 的本地修复也会进入恢复副本。** 若希望在线同步后继续包含这些修复，应先按项目发布流程将其合入 origin；登录器不会代为上传。

## 发布包更新清单

更新页面默认读取 S9A1 Release 仓库的在线清单。也可以用 `S9A1_LAUNCHER_MANIFEST_URL` 环境变量，或写入 `%LOCALAPPDATA%\S9A1\LauncherUI\settings.json` 的 `updateUrl` 覆盖默认地址。支持 HTTPS、`file://` 和本地文件路径，清单格式：

```json
{
  "version": "0.2.0",
  "packageUrl": "https://example.invalid/S9A1-win-x64-0.2.0.zip",
  "sha256": "填入 ZIP 的 SHA-256",
  "serverVersion": "0.2.0",
  "serverPackageUrl": "https://example.invalid/S9A1-server-win-x64-0.2.0.zip",
  "serverSha256": "服务端 ZIP 的 SHA-256",
  "notes": "更新说明"
}
```

登录器启动后会自动检查清单；登录器有新版本时弹出安装提示。服务端有新版本时，首页右下角按钮会变为“更新游戏”，点击后下载、校验并安装，完成重启后恢复为“启动游戏”。清单也可以使用 `server` 对象代替 `serverVersion`、`serverPackageUrl` 和 `serverSha256` 三个字段。下载后会进行 SHA-256 校验，再调用 `Updater.ps1` 等待登录器退出、解压并更新文件。`runtime`、本地配置和 `Server/Data/Pvf/Script.pvf` 会保留；服务端成功安装后会在 `runtime/server-version.json` 写入已安装版本。

发布新版本时同步修改项目文件中的 `<Version>`，登录器会从程序集版本读取当前版本，再与 `latest.json` 比较。服务端会将匹配 PVF 的已解码文本缓存到 `runtime/cache`，PVF 或解析器版本变化后自动重建；原生 `DNF100Launcher.exe` 与 `ResourceCompatibility` 必须来自同一发布构建。
