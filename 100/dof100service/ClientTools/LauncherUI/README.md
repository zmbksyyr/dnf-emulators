# S9A1 本地登录器 UI（试用版）

这是从复刻启动器布局迁入的独立 WebView2 宿主。它默认进入 `local` 本地单机模式，不调用远程账号接口；点击“启动游戏”时复用发布包的 `Start-Game.ps1`，因此现有服务端、客户端兼容启动器和退出监视仍由 S9A1 负责。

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

## 更新清单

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
