# 外网登录器

给玩家连云服用：账号密码登录 → 本机开频道转发 → 精简启动器带令牌启动游戏。和 `Console\`（本机控制台）是两套东西，互不依赖。

| 目录 | 内容 |
|---|---|
| `Core\` | 登录器 `DNF100登录器.exe`（自带 .NET 运行时的单文件，玩家不用装 .NET）：登录窗口、命令行版、频道转发（`ChannelGateway`）。精简启动器链接引用 `Console\src\MiniLauncher` 同一份源码。 |

## 规则

- **必须管理员权限**：要改客户端内存。`Core\app.manifest` 是 `requireAdministrator`，双击就弹 UAC，
  精简启动器和客户端都继承管理员令牌。不要再用批处理 `Start-Process -Verb RunAs` 提权（经常权限不够）。
- 精简启动器、ACE-PBC 监视进程都是同一个 exe 带不同参数拉起的。
- 频道转发在登录器进程里，玩的时候不能关登录器窗口。
- exe 放在客户端目录（`DNF.exe` 旁边或下一级）时自动使用该客户端；设置写在 exe 旁边的 `dnflogin.local.json`，日志 `minilauncher.log` 也在 exe 旁边。

## 编译

双击 `BUILD-登录器.bat`，产物在 `dist\登录器\DNF100登录器.exe`。或：

```
dotnet publish Login\Core\DnfLoginCore.csproj -c Release -o dist\登录器
```

## 命令行

- `DNF100登录器.exe`：登录窗口。
- `DNF100登录器.exe --login-cli <服务器> <登录端口> <账号> <客户端目录>`：无界面登录，密码取环境变量 `DNF_LOGIN_PASSWORD`。
- `--launcher <客户端目录> --ticket <令牌> --channel-port <端口>`：登录窗口内部用来拉起精简启动器。
- `--ace-watch <PID>`：精简启动器内部用的隐藏后台进程。

## 图片和音效索引加速（v3.2.0）

外网登录器和本机控制台启动 37.9.13 客户端时，会在游戏打开前分别检查图片索引 `ImagePacks2/NpkIndex.etc` 和音效索引 `SoundPacks/NpkIndex.etc`。没有 `SoundPacks` 目录时只处理图片。升级到 v3.2.0 后，仍然有效的图片索引可以继续使用。

首次生成时，登录器读取本机 NPK 的资源目录并校验包头。后续启动会检查包名、文件大小、最后修改时间和索引摘要，只自动重建有变化的目录。如果替换资源后大小和修改时间都没变，请退出游戏，选好客户端目录，点“重建资源索引”。这会重建两类已启用的索引，无需登录。

- **安装扩展包**前请先退出游戏，用下方 `clear` 命令清除 S9A1 生成的索引。装完后正常启动即可重新生成。
- **停用某类索引**时，在相应目录新建空文件 `NpkIndex.s9a1.off`。例如 `SoundPacks/NpkIndex.s9a1.off` 只停用音效索引。下次启动会移除该目录的自有索引，让客户端自行扫描。删除标记后恢复自动生成。
- **外来索引会保留**。各目录的 `NpkIndex.etc.s9a1` 记录资源包指纹和索引摘要。如果已有索引缺少匹配记录，重建、停用和清除均会保留原文件。请核对来源，避免使用其他客户端的索引。

下列命令也适用于 `DNF控制台.exe`，无需连接服务端。`prepare` 按需生成，`rebuild` 强制重建，`clear` 清除自有索引。游戏运行时仅允许 `prepare`，且保留已有索引。

~~~powershell
.\DNF100登录器.exe --npk-index prepare "客户端根目录"
.\DNF100登录器.exe --npk-index rebuild "客户端根目录"
.\DNF100登录器.exe --npk-index clear "客户端根目录"
~~~

退出码 `0` 表示所有适用目录均已完成操作。`1` 表示至少一项未完成，包括生成时遇到停用标记或外来索引。`2` 表示参数或目录无效，或游戏运行时请求了重建或清除。

## 站街崩溃（ACE-PBC）

精简启动器连上游戏后会拉起隐藏的 `DNF100登录器.exe --ace-watch <PID>` 后台进程，等 `ACE-PBC-Game64.dll` 加载后改写 `+0x190B9`，游戏退出时还原文件（详见 `Console\src\MiniLauncher\README.md`）。
日志 `minilauncher.log` 里正常会看到 `ACE-PBC watcher started` 和 `ACE-PBC callback ... patched`。
