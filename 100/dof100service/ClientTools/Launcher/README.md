# DNF100 启动器源码

本目录迁入同一工作区历史 `Serve100/Patch/Launcher` 的启动器源码、应用清单和 stub 生成器，生成 `DNF100Launcher.exe`。客户端补丁、固定版本校验和本机协议保持原实现。历史目录不自动同步；后续修改与构建以本仓库为准。沿用仓库的[来源与第三方通知](../../THIRD_PARTY_NOTICES.md)和[许可状态](../../LICENSE_STATUS.md)，迁入不授予额外许可。

需要 Windows x64 和 .NET 10 SDK。项目发布为依赖 .NET 10 x64 运行时的单文件启动器，首次还原需要访问 NuGet。源码已包含生成后的机器码，普通编译不需要 Python 或 keystone，也不需要从历史目录复制文件。

## 编译与安装

从仓库根执行统一入口：

```powershell
.\Tool\Commands\BUILD_CLIENT_TOOLS.bat -ClientDirectory '<客户端目录>'
```

此入口先编译本启动器，再将实际生成的 `DNF100Launcher.exe` SHA256 传入 ResourceCompatibility 的 `DelegateLauncherSHA256` 编译属性，构建匹配的资源兼容工具，随后按入口说明安装并登记这一组产物。启动器和资源兼容工具必须成对使用；不能将旧启动器哈希套在新编译产物上。完整参数和部署边界见[ClientTools](../README.md)。

启动完成记录按启动器和客户端的PID、启动时间、完整路径严格交接。原子替换期间遇到Windows临时共享／锁定错误32或33，资源工具按既有轮询保持待就绪，不进入经验验证；后续读到完整匹配记录才继续。其他I/O错误、身份或格式异常保留失败，不能把临时锁重试扩大为忽略启动错误。

仅需要编译候选时，可单独发布：

```powershell
dotnet publish .\ClientTools\Launcher\DNF100Launcher.csproj -c Release -r win-x64 --self-contained false -o .\Work\ClientTools\launcher-candidate
$launcherSha = (Get-FileHash .\Work\ClientTools\launcher-candidate\DNF100Launcher.exe -Algorithm SHA256).Hash
dotnet publish .\ClientTools\ResourceCompatibility\DNF100ResourceLauncher.csproj -c Release -r win-x64 --self-contained false -p:DelegateLauncherSHA256=$launcherSha -p:DelegateResourcePathsExternal=true -o .\Work\ClientTools\resource-candidate
```

单独 `dotnet publish` 只编译，不部署、不更新本机产物登记，也不启动客户端。ResourceCompatibility 的单独编译、验证与四件套要求见[模块说明](../ResourceCompatibility/README.md)。统一入口负责关联实际启动器哈希及部署结果。

## 启动边界

场景槽宽和经验兼容锚点共同读取`SceneCompatLayout`：每槽512B、64KiB分配，ActorRaw8位于+8000，Experience32位于+8600。启动器在写入前核对实际生成表的索引和容量，资源工具仍检查原始调用尾、完整stub、目标函数及RX分配归属。`DNF100Launcher.exe --self-test-scene-layout`直接验证实际生成表与拒绝条件；资源自检另覆盖旧256B位置混用的拒绝，不能通过放宽签名校验适配错误位置。

已领取的单人洞察结果显示两个原生控件：“再次挑战”显示但禁用，位于(540,76)；“返回城镇”显示并启用，位于(540,106)。“选择其他地下城”和“下一任务”隐藏。位置转换与布局通知仍由原生0507EB10执行，避免上一版误恢复选择器按钮及两个按钮重叠。该补偿只处理已正式领取后的窗口，实际显示和点击回城仍需验收。

`OculusRescueCell`补齐[具名死亡地图刷新](../../Docs/Protocols/Oculus.md)后的当前房间救援显示。025CAD46先原样执行五参数格状态写入，再仅对活动Running的mode2／6、内部状态8且坐标等于当前房间的格调用原生025D4020；原生函数保留同模板NPC去重。包装不创建服务端交易资格，不调用整段场景加载／清理回调。`python ClientTools/Launcher/Test-OculusRescueCell.py`验证生成代码的原参数、第五栈参数、返回值、ASLR、完整60格重复通知、拒绝条件和Win64 ABI；NPC与菜单仍需游戏内验收。场景兼容代码每槽512B，总区64KiB，超出任一边界仍拒绝安装。

洞察N9使用[配套队伍通知投影](../../Docs/Protocols/Oculus.md#n9队伍与身份)。`OculusPartyType`替代034083D0处的旧补零处理，仅保留已从队伍主体读取的type6，其他类型维持旧默认0；不增加读取、不生成队伍或赋予入场资格。对应机器码与调用点表由`protocol_stubs.py`、`build_stubs.py`共同生成，修改后须成对更新服务端通知和启动工具。可用`python ClientTools/Launcher/Test-OculusParty.py`在Unicorn中验证生成代码，不附加游戏；普通编译仍不依赖Python。

洞察N1770的完整快照不能编码原生起点1／终点3。`OculusRoomDefaults`在025CAD76保留原始栈cookie检查，仅当活动场景的虚表为07A3C458、挑战为Running且mode2／6时，随后调用原生025CF950(DL0)重建默认标记。初始加载、城镇、其他模式和已结束状态保留原路径；其他具名／楼梯／救援格沿同一快照保留。该配套显示策略不改入场、击杀或商店权限。`python ClientTools/Launcher/Test-OculusRoomDefaults.py`验证生成机器码的门槛、ASLR绑定、调用顺序、栈和无额外网络读取；完整原生地图重建及游戏内像素另行验收。

`OculusClaimReturn`在共同卡窗事件末尾04D3302A保留原始栈cookie检查，再根据已收到的免费牌归属检查出口。仅当活动场景为洞察、mode2／6已通关、卡窗state10且八个视觉牌位之一已分配给本地成员0时，按上述策略恢复原生控件。控件表是+1208起、每项16B；返回城镇为index2／+1228／C72 option2，不能把index1／+1218的选择器控件称为返回城镇。免费牌会映射到实际点击的视觉位置，不能只检查第0张。控件状态与坐标已匹配时不重复调用；复用原生点击及确认请求，服务器继续独立复验资格。`python ClientTools/Launcher/Test-OculusClaimReturn.py`验证四控件组合、已观测的视觉牌位1、后续隐藏、重复事件、拒绝条件、原cookie调用、RAX／XMM0、非易失寄存器、栈与无额外网络读取；完整窗口及实际回城仍需游戏内验收。

本地客户端的进程启动过滤器覆盖 `TPHelper.exe`、`TP3Helper.exe` 和 `TPHelper.Installer.exe`，同时检查程序路径和命令行，忽略大小写。安装器名称按路径或参数边界匹配，带 `.bak` 等后缀的其他文件不拦截。过滤器仅安装到本次启动器所属的客户端进程，不修改磁盘上的 TP 文件、系统服务或其他目录的程序；已由其他进程启动的 TP 不会因此自动退出。

过滤器核对 `CreateProcessW` 的完整入口签名，匹配已有的本启动器过滤器时复用；未知入口签名会拒绝安装。未命中的请求继续执行原函数，命中时返回失败和错误码2，并递增本地计数。日志 `Helper filter installed` 或 `Inherited owned helper filter` 表示安装成功，不能代替实际启动验收。`DNF100Launcher.exe --self-test-helper-filter` 在本进程运行生产匹配代码，仅将原函数回退替换为合成成功返回，验证允许、拒绝、名称边界、Unicode路径、扫描上限、返回码和计数，不创建子进程或启动游戏；重新启动游戏后是否还出现 TP 由用户验收。

聊天输入框支持原生 Ctrl+V 粘贴。本版已获焦聊天编辑对象的 `+0x589` 允许粘贴字段默认为0，导致原生函数在读取剪贴板前返回。启动器只替换聊天调用点RVA `03625160`，在调用原生 `050DC600` 期间临时置1，返回时恢复原值；登录、密码及其他编辑框不改。焦点检查、原生按键映射、按下边沿、100毫秒节流、Unicode剪贴板读取、文本校验和插入继续沿原路径，不自动发送聊天文字。当前映射为V扫描码0x2F、Ctrl0x1D，快捷键配置仍由客户端掌握。

静态原字节绑定AF映像SHA256 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`，并在匹配C1运行实例只读核对聊天字段、焦点、调用字节与键位映射；不读取用户剪贴板或聊天正文。REA/Ghidra环境检查未通过，复用匹配映像原字节及有界反汇编，未声称反编译或游戏内粘贴验收成功。

安装检查完整签名并避开活动聊天/粘贴帧，入口写入失败恢复原字节及页面保护；无法确认恢复时停止本次启动器所属客户端。日志 `CHAT_PASTE_ENABLED` 表示补丁安装成功。候选可用 `DNF100Launcher.exe --self-test-chat-paste` 验证签名拒绝、活动帧、写入/复验回滚与合成Win64调用的字段恢复、寄存器、栈和shadow space；自测不访问游戏或剪贴板。中文、英文、空剪贴板、超长文本及其他输入框行为由用户在游戏内验收（NOT_OBSERVED）。

匹配客户端的任务 3204「在神殿之巅」和 3206「返回地面」原先在副本中点击完成会直接提示回城，未进入完成窗口。启动器仅在该按钮的局部场景读取入口补齐本地服务端既有战斗任务领取政策：两条任务均须为 clear-map、subtype -1、item 奖励且无职业转换；3204 的接取与归一化完成 NPC 必须为 358/358，3206 必须为 308/11。3204 原始完成 NPC -1 被原生解析替换为接取 NPC；3206 的 NPC11 原值保留，仅开放副本内领取入口，不伪装成无 NPC 任务。其他任务（含 3205、城镇对话和材料任务）及未知资源形状保留原生路径。活动任务、原生完成检查、其他场景限制及 C34 的服务端当前实例证据、奖励与防重校验继续执行；3206 的职业装备奖励仍由原生完成窗口显示并由服务端共同事务发放。不改全局场景或任务数据。

安装核对完成按钮、场景读取和资源字段对应的原字节，暂停所属客户端并避开活动完成调用与其栈返回地址，写入失败恢复并复验入口；无法确认回滚时不恢复该客户端运行。`QUEST_DUNGEON_COMPLETION_ENTRY` 只表示安装成功。候选可运行 `DNF100Launcher.exe --self-test-quest-dungeon-completion`，验证签名拒绝、活动帧、任务及字段边界、原生 CALL/CMP/JNE、只读资源、Win64 shadow space、栈对齐和寄存器效果；该自测不启动游戏。3204、3206 的完成窗口与领取、3205 的 NPC 流程仍由用户在游戏内验收。

匹配客户端的普通怪物发出原生死亡报告后，启动器在每帧绘制入口将该等待确认阶段视为隐藏，避免服务端确认到达前继续显示死亡残影。此为本服显示政策：原生状态更新、死亡上报、超时恢复与 NOTI38 消费保持原路径；不提前确认死亡。只读检查 type/key/death/HP getter 与两种已核验 HP setter 的完整虚表 profile，玩家、NPC、代理及未知对象继续使用原来的可见位比较。原可见位为隐藏时也保留该结果。

在上述等待阶段之前，已核验普通怪物进入原生死亡状态（state 5）或原生 64 位 HP≤0 时即跳过独立描边层，取消死亡时的短暂轮廓白边，并覆盖致命一击后尚未切入死亡状态的过渡帧；主体倒地动画与淡出仍继续。这是本服显示政策，零 HP 的初始化、复活或形态切换阶段也不绘制该层，不改变其生命周期。描边判断额外核对 state getter 虚表入口，并调用原生受保护状态与 HP 读取，保留校验失败的原生诊断语义，不直接读取加密字段或改写角色状态。HP>0 且尚未进入死亡状态的受击描边、玩家、NPC、代理及未知 profile 保留原行为；此规则不关闭仍有 HP 时的受击闪光。

安装需核验两处绘制入口、完整 state/HP getter、死亡状态分支、死亡发送和重试入口的原字节；暂停当前启动器所属客户端，活动绘制指令或栈仍存在时延后安装，两处写入失败均恢复并复验原字节。日志 `MONSTER_DEATH_WAIT_HIDDEN` 和 `MONSTER_DEATH_OUTLINE_DISABLED` 只表示安装成功，游戏内显示仍需用户验收。候选可运行 `DNF100Launcher.exe --self-test-monster-death-visibility` 验证签名拒绝、活动帧判断、未知对象回退，以及合成 Win64 CMP/CALL 的分支、寄存器、XMM、shadow space、栈对齐与角色状态；该自测不启动游戏。

重复客户端检查按配置目录中 `DNF.exe` 的完整路径匹配；其他目录的同名进程只记录 `UNRELATED_DNF_IGNORED`，不阻止本次启动，也不附加或结束它们。路径无法核实时不认作本项目已运行客户端；同路径仍保留防止重复启动。可运行 `DNF100Launcher.exe --self-test-client-scope` 验证目录隔离和只读进程路径查询，该自测不启动游戏。

匹配客户端的 `CNAntiBotSystem::SendDataToSvr` 会将 DLL 后台数据放入 `1928` 队列。实机静置抓包曾观测到约每 100 毫秒一次；它不属于 `1715` 连接心跳，当前本地服务端也没有对应远端业务。启动器仅在已核验的本机客户端内存中整组修改三个消费者分支，正常取出、释放队列项并更新原有状态，但跳过该上报的帧构造和发送。`1715`、玩法包及 `1930` 保留原路径；不修改磁盘上的客户端或 DLL，也不伪造服务端 ACK。

安装前暂停本项目客户端并核对线程指令和栈，仍有旧 `1928` 构造过程时恢复并等待下一次安装机会，防止遗留半成品帧。三处原字节必须全部匹配，写入后逐处复验；安装异常恢复原字节，无法确认回滚时关闭本次客户端。启动日志的 `LOCAL_TELEMETRY_1928_SUPPRESSED` 表示补丁已安装，不代表游戏内验收已通过。独立候选可运行 `DNF100Launcher.exe --self-test-local-telemetry`，验证签名拒绝、活动帧判断以及合成 Win64 CALL/JMP 的构造与释放分支，不启动游戏。重开客户端后的实际抓包由用户验收。

后台上报、聊天粘贴、任务完成和死亡绘制四处安装检查共用 `OwnedThreadInspection`：同一线程句柄已经确认退出时跳过其上下文；读取中发生退出则复核退出状态。读取上下文发生 Windows 错误31且复核线程仍运行时，按尚未确认空闲处理，恢复客户端并等待既有启动轮询取得新快照；持续无法确认时仍由原启动期限报失败，不能据此安装补丁。其他活动线程读取错误、退出状态无法核对等继续报错，活动调用帧继续延后安装。快照中的线程已消失、无法打开时也先恢复客户端并延后本轮安装，不能据此忽略未检查的活动线程。

成对源码构建时，资源兼容工具通过编译属性 `DelegateResourcePathsExternal=true` 登记资源补丁由外层统一管理，并向匹配启动器传入 `--resource-paths-external`。启动器跳过自己的 NPK/音乐安装，就绪记录注明外部管理；外层仍核对原始签名、安装贴图、音乐和音效三类补丁，确认资源就绪后才允许自动加载测试插件。两层不能重复修改同一入口，否则后安装者会等不到原始签名并超时。启动器独立使用且未收到该参数时，仍自行安装 NPK/音乐并检查完成状态。资源工具单独编译时该属性默认为 `false`，不向旧固定启动器发送新增参数。

正常使用仓库根的[一键启动](../../一键启动.bat)，或按[独立客户端说明](../README.md)启动；两条流程负责生成启动器需要的兼容配置，并传入 `--server-verified`，使启动器使用已就绪的服务端。

源码保留的 `--configure`、`--select-client`、`--client` 和自行检查、启动服务端路径依赖历史 Serve100 的 `Tool/Initialize-Instance.ps1` 与 `runtime/bin/Serve100.exe` 控制器。它们不是 S9A1 的配置或启动入口；直接双击候选 EXE 也不构成完整启动流程。启动器固定对应本机 `127.0.0.1:7001/10019` 和匹配的完整客户端，修改地址尚需另行实现与验证。应用清单要求管理员权限。

`--server-verified` 只跳过旧控制器就绪检查；兼容配置、客户端版本和完整配套文件仍由实际入口及启动器检查。构建成功不证明游戏已登录，客户端 UI 与游戏内补丁效果由用户验收，未观察时记录为 `NOT_OBSERVED`。

## stub 生成器

顶层 `build_*.py` 和 `protocol_stubs.py` 用于重新生成对应 C# 文件内的机器码，依赖 Python 3 和 `keystone-engine`。生成器按自身路径写入同目录的 C# 文件，重新生成会修改源码；应在确需改变 stub 时执行，并核对生成字节及匹配客户端证据。普通编译直接使用仓库中的 C# 机器码常量，不执行这些生成器。

仓库不包含客户端 EXE/DLL、历史编译输出、私有运行配置或玩家数据。本目录的 `Work`、`artifacts`、`bin`、`obj` 和 Python 缓存均为本机产物，不随源码交付。

剧情视频兼容只覆盖已核对原映像的视频读取器RVA `0511C433`，保留原 CreateFileW 实时IAT、七个参数、返回值与LastError；大小写不敏感匹配相对Video目录，其他路径及长度越界退回原调用。安装核对原始代码，暂停本次所属客户端并避开活动视频读取帧，失败恢复入口与页面保护，无法确认回滚时停止本次客户端；外层资源工具不拥有此入口。`--self-test-video-path` 检查签名拒绝、活动帧和回滚，`Test-VideoAbsolutePath.py` 在独立本进程验证生产包装字节的Win64调用、Unicode、路径边界、实时IAT、LastError以及工作目录变化后的真实文件读取；不启动游戏。该改动修正视频相对路径缺口，不以独立文件读取通过代替完整CG验收。
