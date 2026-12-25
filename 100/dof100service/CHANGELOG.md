# Changelog

本文件按 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/) 格式记录重要改动，**最新维护在最前面**。排错过程与交接记录在项目外的 `../笔记/`。Gitee `main` 的上游合并以快照提交落地，因此部分提交号来自 S9A1 本地分支；下列清单分别标注，便于追溯。

## 最近维护速览

| 日期 | 主线变化 |
| --- | --- |
| 2026-12-25 | 三合一控制台 v4.0.0：控制台、精简登录器、外网登录器合成一套，界面重做，自动更新 |
| 2026-12-22 | 联机：控制台开服/连接服务器、登录限流、TCP 中继校验、团本小队与半团本多人、黑名单（未双机实测） |
| 2026-12-16 | 控制台 v4 重构（原生 WinForms，左菜单右内容）；BUILD.bat 一键生成成品 dist；旧控制台、旧发布流程、Local-Run 启动链归档 |
| 2026-12-15 | 控制台 v2.5.0 内置精简启动器；native-notify 内嵌，彻底移除成品 Kernel DLL 依赖；控制台 v2.3.0→v2.4.0→v2.5.0；合并上游并同步资源 |
| 2026-12-14 | 100 原生客户端/协议/入口/资产对齐；原生 codec；DNF 控制台并入；初始装备、城镇/任务/仓库协议修正；资源清单更新 |

## 2026-12-25

### 公会大厅设施升级与契约续约

- 新增 `LocalGuildHallRules` / `LocalGuildFacility`，公会保存 8 个大厅设施的等级、升级截止、契约截止；按成品服实抓接入 `C1762` action 1（设施升级）和 action 2（契约续约），补发 `0/1818/1819/1821/1822` 大厅状态。
- 100 版 C1762 为 69B：`+13 U32 action`、`+17 U32 npcId`、`+21 U32 arg0`。契约实抓确认客户端把 7 天选项发成 `arg0=1`、15 天选项发成 `2`；成品服本身将 7 天当 1 天、15 天回错误 14。S9A1 按 `0/1→1天、2/7→7天、3/15→15天` 映射，并按设施等级扣公共资金、从当前到期起累计至多 90 天。
- 按成品服 2026-12-25 18:14 实抓校正 N70：公会名后的 U8 是品阶等级码（1/10/11 对应初级 Lv1、初级 Lv10、中级 Lv1），不是会长标记；真正的会长标记在公告串后，尾部依次为创建时间、品阶、等级、经验、今日经验、公共资金、公会结晶、升级中标记。
- 参考 `REHomeGOD/DNF100CN-Perfect` 的公会修复提交后，补上 `C1498`（已加入公会排行摘要）与 `C1499`（4B 榜单查询）处理（非 4B 的 1499 保留原生登录查询回显/错误）。1498 为 117B，1499 为成功+85B（行80B，100版分值为 U32 100 不是 F32）；本地按成员数降序、ID升序给名次，非月榜结算。`C1498`/`C1499` 回包既有与成品服实抓一致的 SHA-256 回归（`678C5657…375F` / `21F8368A…D176`）。
- 接入 `C1762 action 3`（购买非制作类大厅福利）与 `action 6`（保存训练官启用槽位）：成员新增 `GuildCoin/Benefits/TrainerBuffStates`，公会新增 `CommonBenefits`；公共 Buff 扣公共资金，个人 Buff/训练官扣个人公会硬币，`N1821` 按 40公共+50个人×12B 填实际条目，`N1822` 填16槽状态；福利配置表、价格、时长按110CN 对照，制作类（action3 购买 craft benefit）拒绝10。制作开始/取消（action4/5）与真实物品交付仍未实现，成员的正常 `GuildCoin` 来源也尚未接入。
- 验证：`LocalGuildLifecycleTests` 21/21，702 断言（含新增大厅升级/续约/持久化、N70 与 1498/1499 实抓哈希、公共/个人福利与训练官槽位用例）；`Build-Dist.ps1` 已重建 `dist` 为 **v20261225_12**，未启动该版本做游戏内验收。

### 一键真 16:9 宽屏（控制台配置 + 成品增强模块）

- 控制台「设置 → 更多设置」新增「真16:9宽屏」开关（`Settings.TrueWidescreen`）。开启后，`Core.Play` 在游戏未运行时把 `%USERPROFILE%\AppData\LocalLow\DNF\DNF.cfg` 的 `[DNF COMMON]` 段写成 16:9 窗口（`CONFIG_COMMON_SCREEN_MODE=13`、`CONFIG_ORG_SCREEN_MODE=13`、`CONFIG_COMMON_RESIZE_WIDTH=1067`、`HEIGHT=600`），并把 `<客户端>\ClientEnhancement\true_widescreen.txt` 写成 1；共享启动器仍按原固定哈希加载成品增强模块。关掉或游戏正在运行时不改配置。
- 实测：把状态改回 16:10 960×600、`true_widescreen=0` 后点控制台「进入游戏」，配置被自动改回 1067×600/13/1，新 DNF 窗口 1067×600，模块日志 `saved_enabled=1, ratio=1`、`startup persisted true_widescreen=1 detected in ratio=1 (1067x600)`，进城后保持宽屏。截图与日志在 `_work/wideport-20261225/evidence`。
- 边界：真正的宽屏渲染仍是成品 `DNF100CN.ClientEnhancement.dll`（51 个调用点 / 29 个钩子），这次自力实现的是开关、16:9 分辨率和启动前自动写入；不含其渲染代码。`DNF.cfg` 的其他段按字节保留。

### 更多设置：过滤 TP 助手开关、宽屏与 TP 入口

- 控制台「设置 → 更多设置」新增「过滤 TP 助手」开关（`Settings.FilterTpHelper`，默认开）。开启时仍是原来的进程内 `CreateProcessW` 过滤：阻止 `TPHelper.exe` / `TP3Helper.exe` / `TPHelper.Installer.exe`；**不关闭 ACE/TenProtect 本体**。关掉时共享启动器收 `--no-tp-helper-filter`，不再安装这条钩子，其余 TCLS/回环/native-notify/宽屏照常。
- 设置主页面底部的链接改为「更多设置（宽屏 / TP 助手 / 网络）」；更多设置页用紧凑行高，一行显示一个开关，两项都能在同页看到（截图 `_work\wideport-20261225\evidence\07_console_more_settings_widescreen_and_tp.png`）。
- `Settings`、`GameRun`、`Core.Play` 三处串起开关；`GameRun` 的默认值仍为 filter=true，玩家登录器/旧调用方不受影响。
- dist 控制台更新到 **v20261225_8**（`DNF控制台.exe` SHA-256 `FDB9BD4B4DF39753C88ACF6A38CB4B51CD04638E9C3CF49ACCD9B7B0B0E852FB`），本机 `dist\Console\console.json` 已写 `TrueWidescreen=true`、`FilterTpHelper=true`。完整 Build-Dist 仍可能被当时并行的服务端改动挡住；本轮只发布控制台单文件。

### 宽屏源码核对与 ClientEnhancement 二改通道

- `ClientEnhancement.cs`：新增仅用于本地研究的 `S9A1_CLIENT_ENHANCEMENT_ALLOW_MODIFIED=1`，哈希不符时可加载改过的副本（日志明确写 dev override）；未设置时仍只接受原版固定哈希。
- 核对了公开的 `REHomeGOD/DNF100CN-Perfect`：确有可读、可改的 C++ 宽屏源码（`client_runtime/wide_*.h`），但面向 DNF 38.9.12.0（timestamp `0x628B6D7A`），我们的是 37.9.13.0（`0x61655C0D`），不能直接编译替换；本轮已做 IDA 地址/函数核对，尚未移植。原 `service100` 的 `DNF100CN.ClientEnhancement.dll` 仍是 VMP 原生二进制，无源码。详见 `../笔记/交接记录/DNF100-宽屏源码核对与二改通道-20261225.md`。

### 成品便利功能、TP 助手过滤与启动提速

- 启动器：固定客户端三文件的 SHA256 校验改为并行 + `verify-cache.json` 缓存（大小/修改时间/哈希不变就复用）；游戏连接检测改为 `GetExtendedTcpTable` 直读（100ms），不再起 `netstat.exe`。删除对当前 37.9.13 已失效的音效包检查补丁。
- 账号模式也边开服边启动客户端：控制台开服前把一次性的预签票据写入 `Server/runtime/login-preissue.txt`，服务端启动时收下，客户端在服务端加载期间就拉起（原来要等服务端就绪、HTTP 登录拿票后才启动）。缓存已热时提前到约 8-10 秒开始拉客户端（阈值 6→12 秒）。实测 `duokai_a` 点击到连上游戏 42 秒（改前同流程 50 秒；不等服务端直启约 60 秒），服务端 26 秒就绪。
- 移植旧 ClientTools 启动器的 TP 助手过滤：只在本次 DNF 进程内给 `kernelbase!CreateProcessW` 装钩子，阻止 `TPHelper.exe` / `TP3Helper.exe` / `TPHelper.Installer.exe` 启动；实测游戏正常进城、没有 TPHelper 进程。注意这不是“不加载 TP/ACE”——成品服也没有这项，DNF 本体仍加载 ACE/TenProtect 模块。
- 修复内辅服务端 `LocalShortcutService`：后台线程不在会话异步上下文里，原来用 `LocalEntryRules.Owns(a, s.Id)` 查 `LocalAccountContext.Current` 永远为空，`Serve100.Shortcut` 管道总回“没有找到本机登录的角色”。改成显式 `Owns(a, s.Id, a.Account)`，一键拾取/出售/分解/顺图与已选的品质掩码现在可用。
- 把 `Plugins/DnfDebug` 的 `DnfAssist.dll`（同一份源码 `DNF_ASSIST` 编译）部署到客户端的 `DnfDebug\`：`Ctrl+F5` 一键拾取当前房间、`Ctrl+F7` 出售、`Ctrl+F8` 分解、`Alt+方向键` 顺图、`End` 面板；启动器连上游戏后自动加载并写日志。它是一次按键的“内辅”，不是成品服的自动拾取，也不是 UID 一键分解窗口；卡赞锁血解除仍未实现。

### 三合一控制台 v4.0.0

- 控制台、精简登录器、外网登录器合成一套源码：公共部分在 `Console/src/Shared`，控制台在 `Console/src/Console`，玩家登录器在 `Console/src/Login`。顶层 `Login\` 删除。
- 界面重做：单机、局域网、公网各一页，每页一个主按钮；启动和进游戏有真实进度；出错说明原因，能自动处理的给按钮。底图用觉醒立绘，可换可自选。
- 「制作登录器」：把服务器地址、名字、公告、底图写进登录器，直接发给玩家。登录器是约 0.5 MB 的单文件，Win7 可用。
- 自动更新：签名校验、控制台整包更新前备份存档、失败退回。更新地址和公钥不进仓库，不填就不检查。
- 服务端登录端口新增 `/api/change-password`，玩家可以自己改密码。
- 只认所选客户端目录里的 DNF.exe，不会误关电脑上别的版本的 DNF。登录请求直连服务器，不走系统代理。
- 去掉决斗陪练占位页和旧的壁纸生成脚本。
- 单机页的账号可以直接输入，也可以下拉选择；账号或密码不对时在输入框下面提示。
- 局域网、公网开服后停留在当前页，自动进入游戏的进度也显示在这一页。
- 识别 IP 时跳过代理软件的虚拟网卡（198.18.0.0/15），避免做出连不上的登录器。
- 控制台和登录器的提示文字全部重写。

## 2026-12-23

### 内辅与秒杀拆成两个插件（未进游戏实测）

- `DnfAssist.dll` 是拾取、出售、分解、顺图；`DnfDebug.dll` 是三种秒杀、无敌、速度、无CD、四维。客户端里有哪个就加载哪个，外网客户端不放 `DnfDebug.dll`。
- GM 工具新增“内辅管理”：打开或关闭内辅，立即生效。

### 启动提速（隔离测速通过，未真实进游戏验证）

- 服务端：时装属性目录改为一次建索引，不再逐件重扫整个 `abilitydatas.dat`；互不依赖的目录与资源包校验改为并行，校验项不减。隔离同机对比约快 3.5~4.5 秒。
- 控制台：勾选“服务器启动后自动进游戏”且为本机 local 方式时，在服务端加载的同时拉起客户端；解析缓存为空、服务端偏慢、账号 / 开服方式仍按原顺序。
- 启动器（控制台与外网登录器共用）：内存补丁跳过客户端读音效表时的逐条音效包大小检查，预计省约 2 秒。

## 2026-12-16

### 外网登录器恢复为独立项目 `Login\`

- 控制台 v4 重构时外网登录器源码（登录窗口、命令行版、频道转发）随旧控制台一起删掉了，恢复到 `Login\Core`，发布为自带 .NET 运行时的单文件 `DNF100登录器.exe`（玩家不用装 .NET），不改动 `Console\`。
- 精简启动器链接引用 `Console\src\MiniLauncher`，两边共用一份源码。
- 权限修复：exe 带 `requireAdministrator` manifest，双击即 UAC 提权，不再依赖批处理 `-Verb RunAs`。
- 编译：`Login\BUILD-登录器.bat` → `dist\登录器\DNF100登录器.exe`。

### 控制台 v5.1 个性化

- 背景学 Win10 个性化：默认纯色（#744DA9），设置页可选 Win10 色板 24 色、自定义颜色或改用图片（内置原创壁纸 / 本机自选图）；新增玻璃透明度滑块（30%~95%），改动立即生效并存入 `console.json`。浅色背景时页面标题自动换深色字。

### 控制台 v5 外观与账号

- 外观改为毛玻璃：整窗原创紫金壁纸（蒙白纱），菜单 / 卡片 / 状态栏 / 日志都是模糊壁纸 + 半透明白；主按钮玫红；新原创图标（紫色玻璃 + 金色宝石）。设置页可换成自己的壁纸（只存在本机）。
- 日志改为右边缘小签 + 浮层抽屉，默认收起，鼠标离开、切页面、窗口失焦自动收起；小签显示未读数。
- 首页新增“重启服务器”。
- 账号页：左列全部账号与角色数，右列选中账号的角色（职业、等级、创建时间）；“设为默认”决定进游戏用哪个账号。非 local 默认账号时服务端以本机账号登录方式启动（7000 仅回环），控制台自动登录取令牌后进游戏。
- BUILD.bat 编译后预热 PVF 缓存（约 2 分钟，只在缓存缺失或 PVF 更新时做），成品第一次启动服务端从约 112 秒降到约 25 秒。
- 验证：dist 启动服务端 25 秒就绪；本机账号登录方式下 `/api/register`、`/api/login` 返回 32 位令牌；控制台界面截图检查首页、日志抽屉、账号页。真实客户端用非 local 账号进游戏未验证。
### 控制台 v4 与一键成品

- 新增根目录 `BUILD.bat` → `Tool/Build-Dist.ps1`：生成 `dist\DNF控制台.exe` + `Console\` + `Server\`（`bin\` 自包含服务端，网页 GM 在 `Server\GmWeb`）；版本号 `日期_当天第几次编译`；重新编译保留存档、`local.json`、`Script.pvf`。
- 控制台重写为 .NET 10 原生 WinForms 单文件 exe（深色，左菜单：首页 / 账号 / 日志 / 工具占位 / 设置 / 公网占位）。只做本机模式；服务端路径按 exe 位置推出；客户端只需选文件夹，自动找 `DNF.exe`；进游戏、开 GM 时服务端未开会先询问；“停止服务器”与“停止游戏进程”分开；可勾选服务器就绪后自动进游戏。精简启动器和账号库代码沿用 v3。
- `Server/config/local.example.json` 补上本机方案必需的 `Server:AliasAddresses/ChannelAddressWidth/NativeGameCodec` 与 `StrictContentPins=false`。
- 归档到 `100banben/_archive/S9A1-console-20261215`：旧 `Console/`、根 `DNF控制台.bat`、`PUBLISH.bat` 及 `Build-Release`/`Publish-Original`/`Write-ReleaseArchive`/`Publish-QuickTest`/`Test-Release*`/`Tool/Release`、`Local-Run`/`Launcher-UI`/`Sync-Origin`/`Docs-Menu` 及其测试；`DiagnosticLifecycleTests` 去掉依赖 `Local-Run.ps1` 的 3 个用例。
- 验证：服务端解决方案编译 0 警告 0 错误；BUILD.bat 生成 `20261216_1`；从 `dist` 空存档启动服务端约 2 分钟就绪（索引建好后约 25 秒），7001/10019 与网页 GM 可用，`--request-stop` 1 秒内退出；控制台界面启动/停止服务器按钮实测可用。真实客户端进游戏未在本轮验证。
## 2026-12-15

> 维护重点：把启动器收进控制台，彻底去掉成品 Kernel DLL；补齐上游合并和 Gitee 资源同步。

### Added

- **城镇互见与普通组队（外网多账号）**：新增 `LocalPartyWorld`（跨会话在线世界与 2–4 人队伍 owner）、`LocalPartyWorldModule`（C2S 1/10/11/14/121/166/17/2 路由与 BodyProbe）、`LocalPartyUdp`（每对成员独立 UDP 中继端口、NoPack 探测端口、来源 IP 校验与端口迁移）、`LocalPartyWorldPackets`（N7/N8/N10/N11/N12/N26/N153/C10/C11/C17/路径回报）及 `LocalPartyPackets.Roster` 多人 N9 布局。`LocalEntryModule` 接入互见/移动/切区/进副本隐藏/回城重入/断线清理与 C13 多人退队；`LocalOculusModule` 让 C12 建队登记到世界并支持邀请扩队；`TcpServer` 增加连接内出站串行化与 `RemoteEndPoint`；`LocalDeathLifecycle` 连接时钟上限由 2 提升到 128。`CHANNELINFO` 追加 UDP 探测字段，`ACK1` 城镇频道写入每连接非零路由键（`Party:DynamicRoutingKey` 可回退）；控制台防火墙入口追加 UDP 规则；`README`/`Docs/Modules/Entry.md`/`Docs/Protocols/Entry.md` 补充配置、协议与边界。新增 `PartyWorldTests` 4/4，通过 Oculus/原生填充回归 24/24；真实双账号 UI 与共享副本仍待验收。
- `DnfConsole` v2.5.0 内置精简启动器：源码和 `native-notify-blocks.bin` 位于 `DnfConsole/MiniLauncher/`，由 `DnfConsole.csproj` 作为嵌入资源编入。
- 新增 `DnfConsole/MiniLauncher/README.md`，记录 TCLS 调用点、回环频道、11 个 native-notify 块、39 处改写、固定客户端哈希和验证记录。
- 控制台 `--launcher <客户端目录>` 隐藏模式：启动游戏时用同一份 `DnfConsole.dll` 在独立子进程执行启动器逻辑，由控制台转发 stdout/stderr 并判断退出码。
- 控制台日志识别内置补丁前缀 `Native-notify:`；启动失败时提示 `minilauncher.log` 位置。
- 根 README 重写：补充当前控制台/内置启动器流程、最近维护、配置要求、资源边界和旧登录器扩展能力说明。
- 本更新日志整理 2026-12-14~15 的维护内容、验证和提交清单。

### Changed

- `DNF控制台` 版本链：v2.3.0（改用外部精简启动器）→ v2.4.0（移除成品 Kernel 工具依赖）→ v2.5.0（启动器源码直接编入控制台，不再需要外部 `MiniLauncher.dll`）。
- 控制台“路径设置”删除“精简版启动器 DLL”行，只保留服务端目录和客户端目录；`Settings` 删除 `MiniLauncher` 字段。
- `DNF控制台.bat` 的源码变更检查改为递归扫描 `DnfConsole` 子目录（排除 `bin`/`obj`），覆盖 `MiniLauncher/` 下的 `.cs`、`.csproj` 和 `.manifest`。
- Gitee `main` 合并上游 B 小队 100 原生客户端对齐、原生 codec、协议/入口/资产修正等内容；公共主线的服务端和文档保持合并后状态。
- 资源同步：`sk.dat` 更新为资源清单登记的 1024 字节、SHA256 `9AFB865E56D5AC5436EA9077327B985D83C92F087A37BC5C41F99ABF1BF46C13`；`Client100Profile.json` 保持 1025 字节、SHA256 `24DA3749BF8802C52B6E31CEE01EDF4C34459133BA8D915982010D92CD56ACAE`。
- 服务端配置保持 `AliasAddresses=["127.0.0.2"]`、`ChannelAddressWidth=32`、`NativeGameCodec=true`；该组合与内置启动器的票据、32 字节频道地址和原生 codec 配套。
- 构建不再强制依赖 Git：`Server/Tool/BuildIdentity.ps1` 在没有 Git 或非 Git 源码目录时按源码文件内容摘要生成构建身份（有 Git 仓库时保留提交/树身份与完整性校验）；`Tool/Start-Source.ps1` 不再要求安装 Git，未装 Git 时跳过本地 Git 快照；控制台“编译服务器”和 BUILD/START_SERVER 可直接使用。

### Removed

- 仓库不再附带 `ClientTools/NativeNotifyPatch/vendor/DNF100CN.Launcher.Kernel.dll` 及 vendor 说明，`NativeNotifyPatch.csproj` 移除 vendor 复制项（Gitee main `272024f`）。
- S9A1 分支删除不再被控制台使用的 `ClientTools/NativeNotifyPatch` 工具及构建产物（`f129e5d`）；公共 `main` 按 `272024f` 保留其源码作为可选排查工具，但不再随附 DLL，日常启动不使用它。
- 控制台不再启动成品 `ClientHost`、`ClientEnhancement`、`DnfCapture` 或外部 `MiniLauncher.dll` 进程。

### Fixed

- `DnfConsole` 经 `DNF控制台.bat -WindowStyle Hidden` 启动时主窗体被隐藏；现在在 `HandleCreated` 后显式显示窗口。
- 批处理源码时间检查的 PowerShell 正则报错；改为递归枚举 `.cs`/`.csproj`/`.manifest` 并排除 `bin`/`obj`。
- 控制台对内置 native-notify 日志的颜色/分类过滤（旧前缀 `native-notify kernel` 改为 `Native-notify:`）。
- Gitee `main` 资源清单与 `sk.dat` 实际文件不一致（清单为 `9AFB...`，文件仍是旧版 `F715...`）；已补齐为清单登记版本。

### 验证

- **控制台构建**：`DnfConsole` v2.5.0 在 S9A1 和 Gitee 合并树的 `dotnet build -c Release` 均为 **0 警告 / 0 错误**。
- **内置启动器集成回归**（2026-12-15 00:57:06~00:58:06，S9A1 本机 `artifacts\DnfConsole\minilauncher.log`）：
  - `00:57:06` 校验 `DNF.exe` / `DNFBase.dll` / `TenProxy.dll` 通过；启动 DNF；
  - `00:57:13` TCLS 安装成功；回环频道放行成功；
  - `00:58:06.700` 检测到 DNF 连接 `10019`；
  - `00:58:06.713` `Native-notify: built-in payload installed (no kernel DLL); blocks=11 patches=39`；
  - `00:58:06.714` `SUCCESS: TCLS, loopback and native-notify patches are installed.`，启动器退出码 0。
- **payload 对比**：同一进程内应用成品 Kernel 前后，镜像恰好变化 39 处代码字节、新增 11 个可执行块；使用内置启动器后的转储与 Kernel 结果逐字节一致，DNF 进程内未加载 `DNF100CN.Launcher.Kernel.dll`（历史转储对比，记录见内置启动器说明）。
- **资源清单**：`channel_info.etc`、`sk.dat`、`Client100Profile.json` 三个 `IncludedInGit` 文件均与清单大小/SHA256 一致；`Script.pvf` 按约定只在本地。
- **游戏内验收**：本轮未重新走完整客户端选角→城镇→传送门流程；传送门/切区链路由 B 小队同内核验证，内置 payload 与内核输出一致，建议实机再确认一次。测试插件和聊天框 GM 桥接由原登录器/客户端工具链提供，内置精简启动器不加载它们。

### 提交记录

- **S9A1 分支（`s9a1-local`）**
  - `2a190b8` `[控制台] 内置精简启动器并升级到 v2.5.0`（2026-12-15 00:58）
  - `99821dd` `[控制台] 升级到 v2.4.0`（2026-12-15 00:50）
  - `f129e5d` `[启动器] 移除成品 Kernel 工具依赖`（2026-12-15 00:47）
  - `0dea850` `[控制台] 改用精简版启动器启动游戏`（2026-12-15 00:27）
- **Gitee `main`**
  - `5a6684c` `[控制台] 内置精简启动器并升级到 v2.5.0`（本轮同步，来源 `2a190b8`）
  - `272024f` `[启动器] 移除 vendored Kernel DLL`（2026-12-15 00:50）
  - `8658928` `[资源] 补齐 sk.dat 以匹配资源清单`（2026-12-15 00:40）
  - `a5ba92b` `[合并] 恢复上游 vendor 内核与移植进度文档`（2026-12-15 00:40；vendor DLL 随后由 `272024f` 移除）
  - `93f56bf` `[控制台] 并入精简版启动器 v2.3.0`（2026-12-15 00:38）
  - `db9944d` `DNF100 服务端`（2026-12-15 00:34，上游合并快照）
- **本文件所在文档提交**：Gitee `main` 最新位置（README、CHANGELOG、内置启动器说明和 S9A1 文档同步）。

## 2026-12-14

> 维护重点：把客户端原生通知/协议/入口/资产对齐到 100 原生流程，并完成 S9A1 侧的 DNF 控制台并入。

### Added

- 原生 codec 移植：`Serve100.Protocol/Native`，按 `op%14` 分派 14 种分组加密。
- Cursor 插件结构：`.cursor-plugin/plugin.json`、`rules/*.mdc`（项目总览、笔记与注释规范、分层与 owner、协议依据、资源与存储、脚本编码、测试）和 `skills/*/SKILL.md`（编译运行、抓包定位、离线维护、闪退诊断）；内容摘自 AGENTS 与 Docs。
- 为缺少说明的源码文件补充类型级 `/// <summary>` 注释。
- DNF 控制台并入 S9A1；入口精简为 `DNF控制台.bat` 日常入口，其他入口集中到 `Tool/Commands`。

### Changed

- 原生客户端通知适配：修正 100 客户端接收回包后的城镇/区域切换行为，补齐传送门进入副本所依赖的 native-notify 补丁链和原生 codec/协议对齐。
- 协议修正：
  - 1/4 开场状态按成品服抓包写引导完成键并补齐 256 字节（`c46bb28`）；
  - 城镇 0/120、0/22、0/23 按成品服长度补齐（`1886acb`）；
  - 1/4 的 30 格改为进行中任务投影，教程角色补 3145（`1e18ada`）。
- 入口/资产/角色修正：
  - 重连后 C120 已就绪时重投影完整城镇场景（`ece0895`）；
  - 仓库 N13 数量字段改为 U32，对齐成品服 8 字节空仓库正文（`5309f70`）；
  - 背包 1/13 头部行数改为 U32（`1edcde9`）；
  - 按职业分支原子发放 PVF 初始装备（`b28152c`）。
- 启动与资源：
  - 客户端目录配置改写为带 BOM 的 UTF-8，避免 PowerShell 5.1 读取中文路径乱码（`4753254`）；
  - 更新配套资源清单以匹配客户端派生版：`Client100Profile.json` 1025B，`sk.dat` 与 `Script.pvf` 来源参考同步（`68049d8`）。
- `ServerOptions` 新增 `AliasAddresses`（回环别名监听）与 `ChannelAddressWidth`（频道 IPv4 字段 16/32 字节）；`TcpServer` 在别名地址上同时监听。
- `Resources:StrictContentPins` 可关闭资源固定摘要检查，适配用户本地客户端的 `sk.dat` 与 `Client100Profile.json`。
- `start-dnf.bat` 改为复用 `service100\ClientRuntime` 的 ClientHost 启动 37.9.13 客户端（GBK + CRLF）。
- 100 原生客户端对齐、DNF 控制台并入与入口精简的一次性整合提交（`e64ea28`）。

### 提交记录

- `768169b` `[启动] 补上成品登录器的客户端原生通知补丁，修复传送门不切区；并入原生codec与协议对齐改动`
- `1edcde9` `[资产] 背包1/13头部行数改为U32`
- `1e18ada` `[协议] 1/4 的30格改为进行中任务投影，教程角色补3145`
- `1886acb` `[协议] 城镇0/120、0/22、0/23按成品服长度补齐`
- `ece0895` `[入口] 重连后C120已就绪时重投影完整城镇场景`
- `5309f70` `[资产] 仓库N13数量字段改为U32，对齐成品服8字节空仓库正文`
- `c46bb28` `[协议] 1/4 开场状态按成品服抓包写引导完成键并补齐256字节`
- `4753254` `[启动] 客户端目录配置改写为带BOM的UTF-8，避免5.1读中文路径乱码`
- `b28152c` `[角色] 按职业分支原子发放 PVF 初始装备`
- `68049d8` `[资源] 更新配套资源清单以匹配客户端派生版（Client100Profile.json 1025B；sk.dat 与 Script.pvf 来源参考同步）`
- `e64ea28` `[服务端] 100 原生客户端对齐、DNF 控制台并入与入口精简`

## 2026-11-05

### Removed

- `[登录器]` 移除发布包在线更新检测与下载安装入口（基线提交 `c7e7843`）。
