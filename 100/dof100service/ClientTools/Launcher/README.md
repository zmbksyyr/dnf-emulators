# DNF100 启动器源码

本目录迁入同一工作区历史 `Serve100/Patch/Launcher` 的启动器源码、应用清单和 stub 生成器，生成 `DNF100Launcher.exe`。客户端补丁、固定版本校验和本机协议保持原实现。历史目录不自动同步；后续修改与构建以本仓库为准。沿用仓库的[来源与第三方通知](../../THIRD_PARTY_NOTICES.md)和[许可状态](../../LICENSE_STATUS.md)，迁入不授予额外许可。

需要 Windows x64 和 .NET 10 SDK。项目发布为依赖 .NET 10 x64 运行时的单文件启动器，首次还原需要访问 NuGet。源码已包含生成后的机器码，普通编译不需要 Python 或 keystone，也不需要从历史目录复制文件。

## 编译与安装

技能操作指令锁定持久化需要配套当前启动器：接收适配仅将3字节正文的旧场景初始化376映射到native362，516字节正文的原生锁定配置376保持原编号。更新服务端后执行根目录“编译并启动”以重新安装配套工具。`python ClientTools/Launcher/Test-SkillLockDispatch.py`使用Unicorn模拟已生成的接收机器码，验证两种格式和相邻长度互不混淆，不启动游戏。

从仓库根执行统一入口：

```powershell
.\Tool\Commands\BUILD_CLIENT_TOOLS.bat -ClientDirectory '<客户端目录>'
```

此入口先编译本启动器，再将实际生成的 `DNF100Launcher.exe` SHA256 传入 ResourceCompatibility 的 `DelegateLauncherSHA256` 编译属性，构建匹配的资源兼容工具，随后按入口说明安装并登记这一组产物。启动器和资源兼容工具必须成对使用；不能将旧启动器哈希套在新编译产物上。完整参数和部署边界见[ClientTools](../README.md)。

仅需要编译候选时，可单独发布：

```powershell
dotnet publish .\ClientTools\Launcher\DNF100Launcher.csproj -c Release -r win-x64 --self-contained false -o .\Work\ClientTools\launcher-candidate
$launcherSha = (Get-FileHash .\Work\ClientTools\launcher-candidate\DNF100Launcher.exe -Algorithm SHA256).Hash
dotnet publish .\ClientTools\ResourceCompatibility\DNF100ResourceLauncher.csproj -c Release -r win-x64 --self-contained false -p:DelegateLauncherSHA256=$launcherSha -p:DelegateResourcePathsExternal=true -o .\Work\ClientTools\resource-candidate
```

单独 `dotnet publish` 只编译，不部署、不更新本机产物登记，也不启动客户端。ResourceCompatibility 的单独编译、验证与四件套要求见[模块说明](../ResourceCompatibility/README.md)。统一入口负责关联实际启动器哈希及部署结果。

## 启动边界

回车打开主聊天框后，必须先松键，下一次回车才可提交。启动器在原生打开调用 `04065F63` 返回后，按面板实际可见位设置单字节门闩；仅在主聊天的两处提交标志读取 `04065F74`、`04069458` 消耗打开时的回车，直到映射键及数字键盘回车均释放。原生读取仍每次执行并清除一次性提交标志，后续回车、文字/GM 提交、关闭及其他编辑框继续原路径；不改写键位、全局输入事件或聊天正文。门闩随所属客户端退出回收，没有额外线程或轮询。

此兼容规则针对 Release 实例已观测的“收到回车、面板短暂可见后约一帧隐藏”：匹配原始字节显示打开路径和提交标志消费者独立，避免同次开框按键继续触发空提交；Release 与仓库入口间的具体时序差异尚未证实。安装核对三处完整 CALL、消费者及字段签名，暂停所属客户端并避开相关活动帧，失败回滚全部已触及入口及保护；无法复验回滚则终止本次所属客户端。日志 `CHAT_ENTER_RELEASE_GUARD` 是启动就绪必需项，只代表安装成功。`DNF100Launcher.exe --self-test-chat-enter` 覆盖签名拒绝、活动帧、部分写入/读回失败、原生 Win64 调用、长按、松键后再提交、数字键盘回车和异常映射。自动验证使用合成内存；打开后持续显示、普通聊天和 GM 提交由用户重开游戏验收（NOT_OBSERVED）。

聊天输入框支持原生 Ctrl+V 粘贴。本版已获焦聊天编辑对象的 `+0x589` 允许粘贴字段默认为0，导致原生函数在读取剪贴板前返回。启动器只替换聊天调用点RVA `03625160`，在调用原生 `050DC600` 期间临时置1，返回时恢复原值；登录、密码及其他编辑框不改。焦点检查、原生按键映射、按下边沿、100毫秒节流、Unicode剪贴板读取、文本校验和插入继续沿原路径，不自动发送聊天文字。当前映射为V扫描码0x2F、Ctrl0x1D，快捷键配置仍由客户端掌握。

静态原字节绑定AF映像SHA256 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`，并在匹配C1运行实例只读核对聊天字段、焦点、调用字节与键位映射；不读取用户剪贴板或聊天正文。REA/Ghidra环境检查未通过，复用匹配映像原字节及有界反汇编，未声称反编译或游戏内粘贴验收成功。

安装检查完整签名并避开活动聊天/粘贴帧，入口写入失败恢复原字节及页面保护；无法确认恢复时停止本次启动器所属客户端。日志 `CHAT_PASTE_ENABLED` 表示补丁安装成功。候选可用 `DNF100Launcher.exe --self-test-chat-paste` 验证签名拒绝、活动帧、写入/复验回滚与合成Win64调用的字段恢复、寄存器、栈和shadow space；自测不访问游戏或剪贴板。中文、英文、空剪贴板、超长文本及其他输入框行为由用户在游戏内验收（NOT_OBSERVED）。

匹配客户端在副本中点击完成战斗任务时，可能先显示“地下城中无法完成任务”，没有发出 C34。启动器在剧情按钮和两种通用任务完成窗口的局部场景读取入口补齐本地服务端既有战斗目标领取政策：任务 ID 须在 1～29999，资源须为 clear-map（原生 kind3）或 hunt-enemy（kind6）、subtype -1、item 奖励且无职业转换。按资源类型判定，覆盖 3197～3206 中的清图/击杀任务及 3210 等同类目标，不再只允许 3204/3206 两个 ID。完成 NPC 索引保持原值，3205 的 NPC308 和 3210 的 NPC595 不会被改成无 NPC；已经满足目标的任务可以打开原生完成窗口。城镇对话、材料交付、觉醒和其他资源形状保持各自入口。各调用方原有任务检查、其他场景限制及 C34 的服务端当前实例证据、奖励与防重校验继续执行；任务奖励仍由原生窗口显示并由服务端共同事务发放。不改全局场景或任务数据。

三个场景 CALL 位于 RVA03177CC4、03027723、030279AD，分别从 RSI/EBX、RBX/resource+0、RBP/resource+0 读取资源和任务 ID。研究映像 SHA256 为 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`，ImageBase 为 0x140000000。后两条路径在03027956/03027BE0先把提示40033载入EBX，再交给ECX调用文本函数；仅查ECX直接加载会漏掉这些实际弹窗入口。三处仅覆盖第一次场景3判断，后续场景读取和原生2F0窗口调用不变。2026-10-18只读现场确认旧补丁已安装，3206运行时资源为kind3/subtype -1/item0/job-change0且任务ID位于+0；失败原因是旧补丁只覆盖03177CC4。

安装核对三个入口、场景读取和资源字段对应的原字节，暂停所属客户端并避开三条活动完成调用与其栈返回地址；三个CALL及ACK34失败提示入口全部写入并复验后才标记Ready，任一写入或复验失败恢复并复验全部已尝试入口；无法确认回滚时不恢复该客户端运行。`QUEST_DUNGEON_COMPLETION_ENTRY: sites=3; feedback=ACK34/7,32513` 表示三个完成入口及失败提示安装成功。候选可运行 `DNF100Launcher.exe --self-test-quest-dungeon-completion`，验证三种寄存器入口、两类资源、前后任务 ID、现场3204/3205/3206/3210资源字段、NPC 字段保留、签名拒绝、活动帧、逐入口写入/复验失败回滚、字段边界、原生 CALL/CMP/JNE、只读资源、Win64 shadow space、栈对齐和寄存器效果；该自测不启动游戏。副本内完成窗口与实际领取仍由用户在游戏内验收。

ACK34原错误7及本服扩展0x7F01现在复用原生公告窗口显示领取失败或奖励配置异常；error4仍由客户端原生显示物品栏空间不足。入口RVA033AC1FC仅替换7字节CMP/JNE，其他错误及成功分支保持原路径。安装避开完整ACK34活动调用及栈返回地址；自测覆盖中文文本、原生分支及CALL/JMP写入回滚。字节和错误分类的唯一依据见[任务失败提示协议](../../Docs/Protocol.md#任务领取34失败提示)。服务端与启动器须同时更新，客户端弹窗效果由用户验收。

匹配客户端的普通怪物发出原生死亡报告后，启动器在每帧绘制入口将该等待确认阶段视为隐藏，避免服务端确认到达前继续显示死亡残影。此为本服显示政策：原生状态更新、死亡上报、超时恢复与 NOTI38 消费保持原路径；不提前确认死亡。只读检查 type/key/death/HP getter 与两种已核验 HP setter 的完整虚表 profile，玩家、NPC、代理及未知对象继续使用原来的可见位比较。原可见位为隐藏时也保留该结果。

在上述等待阶段之前，已核验普通怪物进入原生死亡状态（state 5）或原生 64 位 HP≤0 时即跳过独立描边层，取消死亡时的短暂轮廓白边，并覆盖致命一击后尚未切入死亡状态的过渡帧；主体倒地动画与淡出仍继续。这是本服显示政策，零 HP 的初始化、复活或形态切换阶段也不绘制该层，不改变其生命周期。描边判断额外核对 state getter 虚表入口，并调用原生受保护状态与 HP 读取，保留校验失败的原生诊断语义，不直接读取加密字段或改写角色状态。HP>0 且尚未进入死亡状态的受击描边、玩家、NPC、代理及未知 profile 保留原行为；此规则不关闭仍有 HP 时的受击闪光。

安装需核验两处绘制入口、完整 state/HP getter、死亡状态分支、死亡发送和重试入口的原字节；暂停当前启动器所属客户端，活动绘制指令或栈仍存在时延后安装，两处写入失败均恢复并复验原字节。日志 `MONSTER_DEATH_WAIT_HIDDEN` 和 `MONSTER_DEATH_OUTLINE_DISABLED` 只表示安装成功，游戏内显示仍需用户验收。候选可运行 `DNF100Launcher.exe --self-test-monster-death-visibility` 验证签名拒绝、活动帧判断、未知对象回退，以及合成 Win64 CMP/CALL 的分支、寄存器、XMM、shadow space、栈对齐与角色状态；该自测不启动游戏。

重复客户端检查按配置目录中 `DNF.exe` 的完整路径匹配；其他目录的同名进程只记录 `UNRELATED_DNF_IGNORED`，不阻止本次启动，也不附加或结束它们。路径无法核实时不认作本项目已运行客户端；同路径仍保留防止重复启动。可运行 `DNF100Launcher.exe --self-test-client-scope` 验证目录隔离和只读进程路径查询，该自测不启动游戏。

匹配客户端的 `CNAntiBotSystem::SendDataToSvr` 会将 DLL 后台数据放入 `1928` 队列。实机静置抓包曾观测到约每 100 毫秒一次；它不属于 `1715` 连接心跳，当前本地服务端也没有对应远端业务。启动器仅在已核验的本机客户端内存中整组修改三个消费者分支，正常取出、释放队列项并更新原有状态，但跳过该上报的帧构造和发送。`1715`、玩法包及 `1930` 保留原路径；不修改磁盘上的客户端或 DLL，也不伪造服务端 ACK。

安装前暂停本项目客户端并核对线程指令和栈，仍有旧 `1928` 构造过程时恢复并等待下一次安装机会，防止遗留半成品帧。三处原字节必须全部匹配，写入后逐处复验；安装异常恢复原字节，无法确认回滚时关闭本次客户端。启动日志的 `LOCAL_TELEMETRY_1928_SUPPRESSED` 表示补丁已安装，不代表游戏内验收已通过。独立候选可运行 `DNF100Launcher.exe --self-test-local-telemetry`，验证签名拒绝、活动帧判断以及合成 Win64 CALL/JMP 的构造与释放分支，不启动游戏。重开客户端后的实际抓包由用户验收。

成对源码构建时，资源兼容工具通过编译属性 `DelegateResourcePathsExternal=true` 登记资源补丁由外层统一管理，并向匹配启动器传入 `--resource-paths-external`。启动器跳过自己的 NPK/音乐安装，就绪记录注明外部管理；外层仍核对原始签名、安装贴图、音乐和音效三类补丁，确认资源就绪后才允许自动加载测试插件。两层不能重复修改同一入口，否则后安装者会等不到原始签名并超时。启动器独立使用且未收到该参数时，仍自行安装 NPK/音乐并检查完成状态。资源工具单独编译时该属性默认为 `false`，不向旧固定启动器发送新增参数。

正常使用仓库根的[一键启动](../../一键启动.bat)，或按[独立客户端说明](../README.md)启动；两条流程负责生成启动器需要的兼容配置，并传入 `--server-verified`，使启动器使用已就绪的服务端。

源码保留的 `--configure`、`--select-client`、`--client` 和自行检查、启动服务端路径依赖历史 Serve100 的 `Tool/Initialize-Instance.ps1` 与 `runtime/bin/Serve100.exe` 控制器。它们不是 S9A1 的配置或启动入口；直接双击候选 EXE 也不构成完整启动流程。启动器固定对应本机 `127.0.0.1:7001/10019` 和匹配的完整客户端，修改地址尚需另行实现与验证。应用清单要求管理员权限。

`--server-verified` 只跳过旧控制器就绪检查；兼容配置、客户端版本和完整配套文件仍由实际入口及启动器检查。构建成功不证明游戏已登录，客户端 UI 与游戏内补丁效果由用户验收，未观察时记录为 `NOT_OBSERVED`。

## stub 生成器

顶层 `build_*.py` 和 `protocol_stubs.py` 用于重新生成对应 C# 文件内的机器码，依赖 Python 3 和 `keystone-engine`。生成器按自身路径写入同目录的 C# 文件，重新生成会修改源码；应在确需改变 stub 时执行，并核对生成字节及匹配客户端证据。普通编译直接使用仓库中的 C# 机器码常量，不执行这些生成器。

仓库不包含客户端 EXE/DLL、历史编译输出、私有运行配置或玩家数据。本目录的 `Work`、`artifacts`、`bin`、`obj` 和 Python 缓存均为本机产物，不随源码交付。

### APC GM聊天与动态创建

`//apc 编号 [等级] [阵营]`通过已有授权GM聊天桥接发送；中文阵营友方/中立/敌方转换为0/1/2，其他四种命令的ASCII字节合同不变。接收扩展和原生compact41创建依据见[GM协议](../../Docs/Protocols/Gm.md)。生成器`gm_apc_stub.py`由`build_stubs.py`合并，最终使用已提交`Stubs.cs`，普通编译不需要Python。新增验证命令为 `python ClientTools/Launcher/Test-GmApcDispatch.py`，与`Test-GmBridge.py`一起执行。更新此功能后必须使用新启动器重新进入游戏。
