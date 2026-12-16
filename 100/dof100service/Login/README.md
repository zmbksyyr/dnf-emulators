# 外网登录器

给玩家连云服用：账号密码登录 → 本机开频道转发 → 精简启动器带令牌启动游戏。和 `Console\`（本机控制台）是两套东西，互不依赖。

| 目录 | 内容 |
|---|---|
| `Core\` | 登录器本体 `DnfLoginCore.dll`：登录窗口、命令行版、频道转发（`ChannelGateway`）。精简启动器链接引用 `Console\src\MiniLauncher` 同一份源码。 |
| `Shell\` | 单文件外壳 `DNF100登录器.exe`：内嵌本体，运行时解压到 `%LOCALAPPDATA%\DNF100Login\<哈希>\` 再用 `dotnet` 拉起。 |

## 规则

- **必须管理员权限**：要改客户端内存。外壳 `Shell\app.manifest` 是 `requireAdministrator`，双击就弹 UAC，
  `dotnet` 和客户端都继承管理员令牌。不要再用批处理 `Start-Process -Verb RunAs` 提权（经常权限不够）。
- **本体只能 `dotnet DnfLoginCore.dll` 运行**（`UseAppHost=false`）：apphost exe 拉起的启动器/客户端会 TP 540。
- 频道转发在登录器进程里，玩的时候不能关登录器窗口。
- exe 放在客户端目录（`DNF.exe` 旁边或下一级）时自动使用该客户端；设置写在 exe 旁边的 `dnflogin.local.json`。
- 玩家机器要装 .NET 10 Desktop Runtime x64。

## 编译

双击 `BUILD-登录器.bat`，产物在 `dist\登录器\DNF100登录器.exe`。或：

```
dotnet publish Login\Shell\DnfLogin.csproj -c Release -o dist\登录器
```

## 命令行

- `dotnet DnfLoginCore.dll [--login <登录器目录>]`：登录窗口。
- `dotnet DnfLoginCore.dll --login-cli <服务器> <登录端口> <账号> <客户端目录>`：无界面登录，密码取环境变量 `DNF_LOGIN_PASSWORD`。
- `--launcher <客户端目录> --ticket <令牌> --channel-port <端口>`：登录窗口内部用来拉起精简启动器。

## 站街崩溃（ACE-PBC）

精简启动器连上游戏后会拉起隐藏的 `dotnet DnfLoginCore.dll --ace-watch <PID>` 后台进程，等 `ACE-PBC-Game64.dll` 加载后改写 `+0x190B9`，游戏退出时还原文件（详见 `Console\src\MiniLauncher\README.md`）。
日志在 `%LOCALAPPDATA%\DNF100Login\<哈希>\minilauncher.log`，正常会看到 `ACE-PBC watcher started` 和 `ACE-PBC callback ... patched`。
