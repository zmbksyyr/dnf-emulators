# 构建与分发程序

仓库根目录 [BUILD.bat](../BUILD.bat)（实际逻辑在 [Tool/Build-Dist.ps1](../Tool/Build-Dist.ps1)，Windows PowerShell 5.1）一键生成成品目录 `dist\`：

```
dist\
  DNF控制台.exe   控制台，单文件，自带 .NET 运行库
  Console\        控制台设置与启动器日志（运行时生成）、登录器模板\DNF100登录器.exe
  Server\
    bin\          Serve100.Host.exe 及其依赖（自包含 win-x64）
    config\       server.json（随源码）、local.example.json、local.json（首次生成后归用户）
    GmWeb\        网页 GM 前端（从 Server/GmWeb 复制）
    Data\         channel_info.etc、resource-manifest.json、Pvf\sk.dat、Pvf\Client100Profile.json、Pvf\Script.pvf
    runtime\      存档、日志（服务端首次启动时创建）
```

## 构建机器

- Windows x64、.NET 10 SDK（脚本开头检查，缺了会提示下载地址）、首次编译需要 NuGet。
- 目标机器只需要 Windows 10/11 x64，不用装 .NET。

## 行为

- 编译后若 PVF 或服务端程序集变了（按指纹 `Server\runtime\cache\warm-stamp.txt` 判断），先在后台把服务端跑一次建好 PVF 缓存（约 2 分钟），成品第一次启动就只要约 25 秒。
- 版本号为 `日期_当天第几次编译`（例如 `20261216_3`），计数记在 `Work/build-number.txt`，写进诊断包。加 `-Package` 会另外打一个控制台更新包，见 [Console/README.md](../Console/README.md#自动更新)。
- 服务端不做单文件发布：`SqliteWindowsLoader` 按 provider 程序集位置加载 `e_sqlite3.dll`，启动时还会计算自身程序集哈希，单文件下 `Assembly.Location` 为空，所以完整放在 `Server\bin`。
- 重新编译用 robocopy 镜像程序和资源，保留 `Server\runtime`、`Server\config\local.json`、`Server\Data\Pvf\Script.pvf`（PVF 只在大小或时间变化时重新复制）。`dist\Console` 只更新登录器模板。
- 成品正在运行（`Server\bin\Serve100.Host.exe` 或 `DNF控制台.exe`）时拒绝覆盖，先在控制台停服并关闭控制台。
- 仓库没有 `Server/Data/Pvf/Script.pvf` 也能编译；成品控制台第一次启动服务端时从客户端文件夹复制。
- `dist/` 在 `.gitignore` 中，不进仓库。

原 `PUBLISH.bat` / `Build-Release.ps1` / `Publish-Original.ps1` 带 LauncherUI 和“一键启动.bat”的发布流程已归档到 `100banben/_archive/S9A1-console-20261215`。