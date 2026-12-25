# DNF100 三合一控制台

一套代码，两个程序，共用一个版本号（[Directory.Build.props](Directory.Build.props)）：

- **控制台** `DNF控制台.exe`：单机、局域网、公网开服，进游戏，做玩家登录器，管账号，自动更新。.NET 10，自带运行库。
- **玩家登录器** `DNF100登录器.exe`：给玩家用的单个小文件（约 0.5 MB）。.NET Framework 4.8，Win7 SP1 起可用，由控制台的「制作登录器」生成。

两个程序都要管理员权限：进游戏时要改客户端内存。由仓库根目录 [BUILD.bat](../BUILD.bat) 一起编译。

## 源码

| 目录 | 内容 |
| --- | --- |
| `src/Shared/Launcher` | 游戏启动器：TCLS、回环频道、native-notify、资源索引，见[说明](src/Shared/Launcher/README.md) |
| `src/Shared/Support` | 登录接口、频道转发、更新、登录器打包、诊断包和脱敏 |
| `src/Shared/Ui` | 整窗自绘的界面底子：底图、磨砂面板、按钮、输入框、进度条、弹窗 |
| `src/Shared/Art` | 图标和底图，取自游戏客户端的觉醒立绘，由 `tools/art/art.py` 合成 |
| `src/Console` | 控制台 |
| `src/Login` | 玩家登录器 |
| `tools/Publisher` | 更新签名工具，只生成文件，不联网 |

`Shared` 会同时编进 net10 和 net48，只能用两边都有的写法（见 `Launcher/Compat.cs`）。

## 控制台怎么用

- **第一次打开**：自动在硬盘里找 100 级客户端，点「使用这个位置」。
- **单机**：输入账号，或点右边的箭头选一个，再点「进入游戏」。服务器没开会自动开，模式不对会先询问再重启。`local` 是本机账号，不用密码。
- **局域网 / 公网**：点「启动服务器」，开好后点「制作登录器」，把弹出来的文件发给别人，放进游戏文件夹就能玩。IP 自动识别（会跳过代理软件的虚拟网卡），公网 IP 也可以手动填写。开着「开服后自动进入游戏」时，进度显示在当前页，不会跳到单机页。启动时会在 Windows 防火墙里放行服务端程序；路由器和云后台的端口要自己放行，页面上可以一键复制：TCP 7000、7001、10001-10501，UDP 12311-12312、30000-30499。
- **账号角色**：注册、改密码、删除，看每个账号的角色。
- **网页 GM**：只有本机能打开。装了 GM 完整版（`dist\GM`）时多一个按钮。
- **设置**：游戏位置、底图（内置 9 张或自选，控制台和登录器分开设）、开服后自动进游戏、备份存档。更多设置里有 IP 白名单、重建索引、运行日志。
- **CDK 兑换**：只留了位置，还没做。

出错时卡片变红并说明原因。端口被本成品上次残留的服务端占用时，「关闭并重新启动」会先请它存档退出再重开；被别的程序占用时只说出名字，不替用户关。

判断“游戏开着没有”只认所选客户端目录里的 `DNF.exe`，电脑上别的版本的 DNF 不受影响。

关掉控制台时可以选“停止并关闭”或“仅关闭控制台”，后者服务器继续运行，下次打开自动接上。

## 玩家登录器

玩家可以在登录器里注册账号、改密码（要先输入原密码）。

服务器地址、名字、小标题、公告和底图追加在 exe 末尾，第一次运行时记到旁边的 `dnflogin.local.json`，所以以后自动更新换掉 exe 也不会丢。密码用当前 Windows 用户加密保存。登录走明文 HTTP；玩的时候不能关登录器，换频道靠它转发。

脚本调用：`DNF100登录器.exe --login-cli <服务器> <登录端口> <账号> <客户端目录>`，密码取环境变量 `DNF_LOGIN_PASSWORD`。

## 自动更新

更新地址和验签公钥不在仓库里。发布者在 `Console/update.local.props`（已被 .gitignore 排除）里填：

```xml
<Project>
  <PropertyGroup>
    <UpdateBaseUrl>http://更新服务器地址</UpdateBaseUrl>
    <UpdatePublicKey>公钥</UpdatePublicKey>
  </PropertyGroup>
</Project>
```

不填就不检查更新，其他功能照常。

发新版：

1. 改 `Directory.Build.props` 的版本号（只能变大）。
2. `powershell -File Tool\Build-Dist.ps1 -Root . -Package`，得到 `dist` 和 `Work\release\DNF100Console-<版本>.zip`。
3. 用 [tools/Publisher](tools/Publisher/Program.cs) 分别给登录器 exe 和控制台 zip 签名，把生成的目录原样放到更新服务器。先放 `releases`，再放 `bootstrap.json`。

登录器有新版必须更新；公网登录器查不到更新会拦住登录并自动重试，局域网登录器不拦。控制台只提醒，点「立即更新」后自动下载、校验、停服、备份存档、换文件、重开，装不上退回原版本。存档、`config\local.json`、`Script.pvf` 和控制台设置不会被改。

## 开发

Debug 版的 `DnfConsole.exe --shots <目录>` 逐页截图。设环境变量 `DNF100_TEST_ADDRESS=<本机某个 IP>` 后，Debug 版只在这个地址上开服，可以和正式服务器并排测试。
