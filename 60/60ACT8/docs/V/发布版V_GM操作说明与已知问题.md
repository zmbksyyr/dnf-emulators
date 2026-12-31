# 发布版 V · GM 操作说明与已知问题

- 适用：`1228晚ACT8开源（发布版V）`（客户端 = 原版 `DNF.exe` + `version.dll` + `d3d8.dll`（纯透传代理，原版显示行为）；服务端 = 单文件 exe（VanillaEdition））
- 服务端基线：`Server\60ACT8.Server.exe` 55,576,917 B，md5 `309D7A088C00EB04559C2FE532FA71EE`（2026-12-28 6号DBDS1227：Citris60→60ACT8 改名 → 移除 QoL 时装分解/宠物转化 → 新增玩家注册口 → 网页GM 远程口令/注册接口后重建，VanillaEdition）
- 交付态数据库：`Server\runtime\dnf_60act8.sqlite`（原 `dnf_citris60.sqlite` 改名；**全新空库** accounts=0 / characters=0——2026-12-28 已清除测试号 TEST / TESTHERO 及全部角色数据；720,896 B，md5 `5A3D5C6D6E065BA466BA307B41804A35`）
- 本文件覆盖：启动方式、GM 开启与指令、控制口/WebGM、游戏内常用 GM 流程、已知问题（F1'–F6'）与未覆盖项、交付复核清单

---

## 1. 启动

| 组件 | 命令 / 位置 | 端口 |
|---|---|---|
| 游戏服务端 | `Server\60ACT8.Server.exe --serve --data-dir <发布目录>\Server\runtime`（或 `万能一键登录器` 点【一键开服】） | 7001（游戏） / 7003（玩家注册口） / 27002（GM 控制口，仅 127.0.0.1） |
| 网页 GM | `Server\60ACT8.Server.exe --webgm --no-browser --data-dir <发布目录>\Server\runtime --port 6061 --web-root <发布目录>\GM\webroot`（或双击 `GM\启动网页GM.cmd`） | 6061（仅 127.0.0.1） |
| 客户端（玩家版） | `普通登录器\ACT8普通登录器.exe`：填【服务器地址】【游戏端口】【注册端口】→ 填账号密码点【注册账号】/【启动游戏】/【一键双开】/【一键4开】；另带 连发设置 / FPS计数板 / 图鉴词典 | — |
| 玩家版 CLI | `--cli status`（服务器/注册口可达性）、`--cli register <账号> <密码>`（走网络注册口）、`--cli play <账号> <密码>`、`--cli dual a1 p1 a2 p2`、`--cli quad ...`、`--cli pilot <pid>` | — |
| 服主专用 | `万能一键登录器\ACT8一键登录器.exe`（一键开服/停止、网页GM、本地注册/GM 点券/双开4开/连发/FPS/图鉴；**设置页新增云服务器模式：填云服务器公网 IP + 管理员账号密码即可全自动部署/开服，远程网页GM 带访问口令**）；已去除 时装分解、宠物转化 模块 | — |

- 测试账号：原 `TEST / 12345678`（TESTHERO）已从交付库清除；需测试时在服务端开着的情况下用玩家版【注册账号】或 `普通登录器\ACT8普通登录器.exe --cli register <账号> <密码>` 新建（**走服务端注册口 7003**，写入 `accounts` 表，默认普通玩家 `gm_enabled=0`、`cera=0`，服主在服务端后台与 WebGM「账号与角色」可见），再 `--cli play <账号> <密码>` 登录；测完按 §10 清库或还原。
- 建议先确认端口空闲：`netstat -ano | findstr ":7001 :7003 :27002 :6061"`。
- 测试完请停掉 `DNF.exe` 与两个 `60ACT8.Server.exe`；**不要**把带测试数据的 `dnf_60act8.sqlite` 留在发布包内（见 §6）。
- **联机对外**：`Server\runtime\server.ini` 里 `listen_ip=0.0.0.0`、`client_ip=<对外 IPv4>`（代码要求 IPv4 字面量，不支持域名）；玩家版登录器配置相应【服务器地址】；需放行 7001 与 7003（以及服务端自启的 NAT/中继/频道动态端口；最省事用虚拟局域网组网）。`6061`/`27002` 仅监听 127.0.0.1 且无鉴权，**切勿**映射外网。

## 2. GM 权限（必须先做）

新账号默认 `gm_enabled=0`。**未开 GM 时 `//…` 与 `/gm …` 会被静默丢弃**（日志只出现 `online GM command drained count=1`，不报错、游戏里也没反应）。

任选一种开启：

- WebGM：`POST http://127.0.0.1:6061/api/set-gm`，body `{"account_id":1,"character_id":1,"enabled":true}`
- 控制口：`POST http://127.0.0.1:27002/`，body `{"op":"set_gm","account_id":1,"character_id":1,"enabled":true}`

> 注意 `character_id` 是**角色 ID**（`characters.character_id`），不是 actor id，也不是 slot；可按 `GET /api/characters` 查看。

## 3. 控制口 27002（JSON 行协议，HTTP POST 到 `http://127.0.0.1:27002/`）

| 用途 | 示例 | 说明 |
|---|---|---|
| 在线/会话列表 | `{"op":"list"}` | 当前连接/在线角色 |
| 发 GM 指令给在线角色 | `{"account_id":1,"character_id":2,"command":"//gold 5000"}` | 进队列，下次主循环执行 |
| 开/关 GM | `{"op":"set_gm","account_id":1,"character_id":2,"enabled":true}` | 账号级 gm_enabled |
| 协议级模拟客户端上行 | `{"op":"simcmd","account_id":1,"character_id":2,"id":97,"hex":"08000000…"}` | 排障/自动化用；`hex` 为包体（空包传 `""`） |
| 游戏内私聊/GM 命令亦可 | 登录后按 Enter 在聊天框输入 `//gold 5000` | 需该角色 GM 已开 |

`simcmd` 常用 opcode：`10` 组队邀请（`<HBI` 目标 actor,0,0）/ `11` 接受邀请（邀请者 actor,0,1）/ `13` 退队；`48` 过图（前 2 字节=目标格 `u16 x,u16 y`）；`53/54/56/58/61/60` 决斗场建房/加入/准备/死亡/报告/结束；`299` 查收件人（`u32 len + 名字`）；`97` 寄信。

## 4. 常用 GM 指令

游戏内聊天框输入（或经控制口/WebGM 转发），需先开 GM：

| 指令 | 说明 |
|---|---|
| `//gold N` / `//coin N` / `//pvp N` / `//cera N` | 加金币 / 复活币 / PVP 点 / 点券（点券为账号级） |
| `//levelto N` | 直接设置等级（例：`//levelto 48` 可测高难；同时重算属性/SP） |
| `//fatigue N`（或 `//stamina N`） | 设置**剩余**疲劳值（例：`//fatigue 10` → 已用 146/156） |
| `//add item ID [N]` | 发物品（如 `//add item 33601 1`） |
| `//add skill ID LV`、`//clear skill`、`//grow N`、`//career G A` | 技能 / 转职 / 觉醒相关 |
| `//move area T A` | 把角色移到城镇 T 的区域 A（**会先退出队伍**） |
| `/gm dgn <dungeon> <difficulty> <mode>` | 地下城直进：例 `/gm dgn 1 0 0`（洛兰 普通）、`/gm dgn 2 3 0`（洛兰深处 王者级 difficulty=3）；会先自动传到入口区域（组队时队员须已在入口区，见 §5） |
| `/gm killall` | 秒杀当前房间全部怪物（组队经验/掉落入账照常） |

其余可参考源码帮助串（`SocialAndMegaphoneHandlers.cs` 中的指令表）。

### 4.1 地下城 / 翻牌 / 回城 流程要点

- 进本后清怪：真实技能击杀 或 `/gm killall`；领主房清怪后：`boss-check` → `dungeon-clear` → `clear cards prepared` → 约 20 秒后 `card selection ready; deadline in 4000 ms`。
- 翻牌：4 秒内不点则自动发牌（`card timeout … awarded=1`）；手动点免费牌回 `clear card claimed type=0 …`，点付费黄金牌回 `type=1 … cost=<金币> balance=<余额>`（金币不足会拒绝）。
- 结算面板点「返回城镇」→ `return-town`；点「再次挑战」会立刻重开一局。
- 过图（相邻房间）需先清空当前房；走门（客户端）或 `simcmd id=48`（前 2 字节目标格）均可，服务端会校验相邻与清房。

## 5. 组队进本正确顺序（重要）

V 版 `server.ini` 中 `pvp_any_channel=1`，普通频道即可组队/开决斗场。**组队打副本请按下面顺序**，否则会被服务端拒绝：

1. 所有队员各自 `//move area 1 2`（或 `/gm move area 1 2`）到同一入口区（`area=2`，艾尔文防线）；
   - 注意 `//move area` / `/gm move area` 会**先退出当前队伍**，所以必须先移动、再组队。
2. 队员之间组队（游戏内正常邀请，或 `simcmd 10/11`）。
3. 队长 `/gm dgn <dungeon> <diff> <mode>` —— 日志应出现 `maze selected … members=2`、`party dungeon entry delivered`、`party dungeon all members loaded`。
4. 组队时每过一次图：`party room … members=N charged=1`；结算时每人独立翻牌、独立返回城镇。

若不符合上述顺序，日志可见 `party entry snapshot rejected why=member-area` 或 `left party before auto-relocate`，结果是队长单人进本。

## 6. 游戏内常用操作坐标（640×480 客户区；#13 后窗口/全屏均为 640×480 无边框，原版显示行为）

| 操作 | 坐标（窗口客户区） |
|---|---|
| 赛丽亚房间 · 邮件箱 | 约 `(598, 285)` |
| 邮箱页签 | `已收邮件 (100,219)`、`发送邮件 (160,219)`、`邮件保管箱 (224,219)` |
| 写邮件 · **收件人输入框** | 约 `x 137..303, y 226..242`（点击取 `(200, 234)` 输入角色名） |
| 写邮件 · 正文框 | `y ≥ 247` 的区域（默认有 91 字提示文本，输入会替换） |
| 写邮件 · 发送按钮 | 收件人非空并失焦/回车后变亮；点 `(166, 430)` |
| 发送成功提示 | 「公告：已成功发送邮件」+ 确认按钮 `(328, 292)` |
| 邮件领取 | 已收邮件列表点条目 → 详情 → 领取附件（日志 `[mail] claim …`） |
| 赛丽亚房间 · 金库 | 约 `(200, 290)`（拖放背包 ↔ 仓库，日志 `[cargo] … committed=1`） |

> **写邮件常见坑（F6' 复盘）**：收件人框很窄（仅 16px 高），点在 `(185,266)` 之类的位置会落到下方「正文」框 —— 结果名字打到正文里、收件人仍空 → 「发送」按钮始终灰着、客户端不会上行任何寄信包。请先点 `(200,234)` 确认光标在收件人框内再输入。

## 7. WebGM（6061）接口

**V 版可用**：

- GET：`/api/overview`、`/api/accounts`、`/api/characters`、`/api/character?character_id=…`、`/api/inventory?character_id=…`、`/api/mail?character_id=…`、`/api/catalog`、`/api/sets`、`/api/online`、`/api/events`
- POST：`/api/set-gm`、`/api/gm-command`（`{"account_id":..,"character_id":..,"command":"//gold 100"}`）、`/api/grant-item`（`{"character_id":2,"item_id":1001,"count":2}`，投递到邮箱/背包）、`/api/grant-set`、`/api/mail/delete`、`/api/offline/account`、`/api/offline/character`、`/api/event-set`、`/api/events-bulk`、`/api/events-master`、`/api/event-window`、`/api/backup`、`/api/shutdown-request`

**V 版已移除**（返回「未知接口」）：`/api/mods`、`/api/events-ui`、`/api/knight-duel`、`/api/qol-guard`、`/api/mod-set` —— 对应 105 度管家/QoL/隐藏副本等非原版功能在 V 构建中已从源码编译剔除。

> **2026-12-28（6号 DBDS1227）GM 界面口径清理（发布版 V）**：`GM\webroot` 的 `index.html / app.js / event_meta.js` 已全部改为 V 版 23 项原版活动口径：活动开关台副标题 / 统计动态取「7 个模块 · 23 项活动」（不再写 51 项）；`event_meta.js` 只留 23 项原版活动（10=网吧无限疲劳值、13=继续投币 已按 V 版校正）；「账号与角色」去掉「OP·105度游戏管家」列 / 开关与角色详情行；前端删除 MOD 开关页残留代码；「详细配置」帮助块与「关于与限制」重写为 23 项口径；标题 / 侧栏加「1227ACT8开源（发布版V）· 原版 23 项活动」。实测 `/api/events` total=23、页面 8 页无残留文案。原文件备份：`D:\DOF研究\4号WBDS1214的工作日志\2026-12-17\phase7\srv\_v2_patch\vgm_clean_20261228_bak\`（详见总结 md §254）。

> **2026-12-28 中午（6号 DBDS1227）两处发布前改动**：
> 1. **GM 活动页回退「一行一个开关」**：按 12-18～12-23 老版（EV1）布局改回——去掉 EV2 灵树开关台（`#ev2Board`）与 ev2_theme/ev3 皮肤脚本，恢复「运营活动开关 + 活动列表」两段式；活动列表按 7 个模块（成长经验 8 / 商城消费 2 / 掉落装备 1 / 社交组队 4 / 全服事件 1 / 副本玩法 4 / PVP 竞技 3）分组，每行一枚开关（勾选 / 活动名 #id / 类型 / 效果说明 / 参数调整·详细设置）。
> 2. **Citris60 → 60ACT8 全包改名**：`Server\Citris60.Server.exe` → `Server\60ACT8.Server.exe`（重编 VanillaEdition，55,571,645 B md5 `0C10BCF81CDA4F8DB8FA6A10DE698999`），窗口标题「DNF 60ACT8 本地服务端 (.NET 10)」、面板「60ACT8: / 60ACT8核心: / 运行中 … 60ACT8:0 HF2009:0 Bootstrap:0 60ACT8核心:7001」、`[READY] 60ACT8 server ready`；存档库 `dnf_citris60.sqlite` → `dnf_60act8.sqlite`、频道脚本 `channel_info_citris.etc` → `channel_info_60act8.etc`；`GM\启动网页GM.cmd`、两个登录器（`ACT8普通登录器.exe` md5 `6E7C13F34751496C16C014E81DA1AEFF` / `ACT8一键登录器.exe` md5 `6434124B236BFDE4B6BB639F03AE182A`）与 `launcher-config.json`、GM 关于页文字同步。
> 3. **清除测试号（发布库交付态）**：删除 `dnf_60act8.sqlite` 中测试账号 `TEST`（account_id=1）与角色 `TESTHERO`（character_id=1）及关联行（character_items 1 / character_modules 3 / character_skills 10 / character_daily_items 1 / character_daily_refresh 1 / character_premium_effects 1 / sqlite_sequence 2），WAL checkpoint + VACUUM，`integrity_check=ok`；同时清理 `server_log.txt`、`Client\DNF.trc`、`Client\wbds_*.log`、`GM\cache\`。空库启动实测 `/api/overview` accounts=0 characters=0。

## 7.5 2026-12-28 下午（13:39，6号 DBDS1227）玩家版登录器 + 去时装分解/宠物转化 + 玩家注册口

> 1. **普通登录器 → 玩家版登录器**（`普通登录器\ACT8普通登录器.exe` 83,456 B md5 `6918340815321FD73D38264BE72D5D3B`）：源码由原普通登录器改造——新增【服务器地址 / 游戏端口 / 注册端口】配置（默认 127.0.0.1 / 7001 / 7003）、【注册账号】走网络注册口同步服务端、保留 一键双开 / 一键4开 / 连发设置 / FPS计数板 / 图鉴词典；删除 启动/停止服务端、本地 DB 注册与账号列表、服务端 EXE/数据目录/网页GM目录/网页GM端口设置、GM 状态栏、时装分解、宠物转化。`launcher-config.json` 改为 `{ServerHost,GamePort,RegisterPort,ClientDir,ClientExe,MainAccount…FourthPassword}`，不再含本机绝对路径（`ClientDir` 留空时自动找同级 `Client\DNF.exe`）。CLI：`--cli status|register <acc> <pwd>|play <acc> <pwd>|dual|quad|pilot`。
> 2. **万能一键登录器去模块**（`万能一键登录器\ACT8一键登录器.exe` 107,008 B md5 `A366909018FCCF879EA4A79FB47D4C60`）：删除「时装分解」「宠物分解（宠物转化）」两个按钮及其弹窗类（AvatarDisjointForm / PetConvertForm）、QolApi 相关接口、CLI `qol-avatar`/`qol-pet`；管家功能剩 连发设置 / FPS计数板 / 图鉴词典。其余服主功能（一键开服、网页GM、GM 注册/点券、双开4开）不变。
> 3. **服务端去除 QoL 时装分解 / 宠物转化**：删除 `Handlers/Core/QolInternalHandlers.AvatarDisjoint.cs`、`QolInternalHandlers.PetConvert.cs`、`Rules/Items/PetConvertRules.cs`、`Data/Inventory/CharacterStore.PetConvert.cs`；`QolInternalHandlers.cs` 去掉 `avdisj/avbulk/petconv/petbulk` 路由；`ServerCore.cs` 的 `#if !VANILLA` 区块删掉 27002 `qol/avatar_*` 与 `qol/pet_*` 端点；csproj 去掉对应 Compile Remove。**保留原版装扮分解**（`Handlers/Items/AvatarCompoundHandlers.cs` + `Rules/Items/AvatarDisjointRules.cs`）不动。Vanilla 包原已排除 QoL 处理器，本次把源码层清零后 Vanilla exe 因不再含 `PetConvertRules`/`CharacterStore.PetConvert` 死代码而变小（55,574,093 B md5 `646566227F1CFF7FA2C5B439FA35577E`）。
> 4. **服务端新增玩家注册口**（`Net/RegisterServer.cs` + `Data/Inventory/CharacterStore.Register.cs`）：`server.ini [network] register_port=7003`（默认 7003；0=关闭）；明文 TCP 一行 JSON `{"op":"register","account":"xxx","password":"yyy"}` → 一行 JSON `{"ok":true,"account_id":N,...}`；校验账号 2~20 位字母/数字/下划线、密码 1~32 位且不含 `?`/空格、重名（NOCASE）拒绝；PBKDF2-SHA256 60 万轮入库，新号 `gm_enabled=0`、`cera=0`；同 IP 10 分钟最多 10 次（防刷号）；服务端日志 `[register] player register ...`，Dashboard 端点列表加「玩家注册口（玩家登录器）」、状态行加 `注册:7003`。
> 5. **实测**：服务器起 `--serve`（7001/7003/27002 监听）→ 玩家版 `--cli register launcher1 12345678` 成功、重名拒绝；`/api/accounts` 见 newbie1/launcher1（gm_enabled=0 cera=0）；`--cli play TEST 12345678` + `--cli pilot` 16.5s 自动进城；`--cli dual TEST … newbie1 …` → DUAL_OK；27002 探 `qol/avatar_list|pet_list|avatar_disjoint|pet_convert` 均返回 `{"ok":false,"error":"only /gm or // commands are accepted"}`（已无此功能）；测后已还原空库（md5 `5A3D5C6D6E065BA466BA307B41804A35`）、删日志/cache/进程，全配置（Vanilla + 普通全量）编译通过。
> 6. 备注：`ACT8开源源码（发布版V）` 下源码目录被用户主动清空，本次未再回填；最终源码仍在 `…\普通登录器`、`…\一键登录器`、`…\phase7\srv\src\Citris60.Server`。

## 7.6 2026-12-28（14:05，6号 DBDS1227）万能一键登录器 · 云服务器（Windows Server）全自动部署 + 远程网页GM 口令

> 1. **云服务器模式**（一键登录器【设置】页新增「云服务器（Windows Server）· 全自动部署 + 远程管理」卡片）：勾选「启用云服务器模式」，填 **云服务器公网 IP / 远程管理员账号（默认 Administrator）/ 远程密码 / 远程目录（默认 `C:\ACT8Server`，建议纯英文）/ 注册端口（7003）/ 网页GM访问口令（可点【随机生成】）**，点【保存设置】。IP 填 `127.0.0.1` = 本机演练（把发布文件复制到远程目录并按云端配置在本机启动，不碰 V 目录）。
> 2. **一键开服（云模式）自动流程**：SMB(`net use \\IP\IPC$`) 用管理员账号连 445 → 上传 `Server\60ACT8.Server.exe` + `Server\runtime\*`（跳过日志/wal/shm/stop.request，大小相同的文件跳过）+ `GM\webroot\*` 到远程目录 → 生成云端 `server.ini`（`listen_ip=0.0.0.0`、`client_ip=云IP`、`port=7001`、`register_port=7003`）→ 生成 `run_server.bat` / `run_webgm.bat` / `bootstrap.bat` / `README_云服务器.txt` → WMI(`\\IP\root\cimv2` Win32_Process.Create，135 端口) 远程执行 `bootstrap.bat`：云端防火墙放行 TCP 7001/7003/6061（规则名 `ACT8-TCP-端口`）、注册开机任务 `ACT8_Server` / `ACT8_WebGM`（ONSTART/SYSTEM/最高权限）、立即启动 → 本机自检 7001/7003/6061 三个端口（最长 40 秒）并输出玩家连接信息。
> 3. **云服务器前置要求**：Windows Server + 管理员账号；云厂商安全组/防火墙放行：**部署用 TCP 445（传文件）、135（WMI 远程启动，部署完成可关）**；**对外长期放行 TCP 7001（游戏）、7003（玩家注册）、6061（网页GM，带口令）**。若 135 不通或 WMI 失败，日志会提示改用远程桌面登录云服务器以管理员运行 `<远程目录>\bootstrap.bat` 后再点【一键开服】检测；若 445 不通会直接提示开放 445/文件共享（含非 Administrator 账号的 LocalAccountTokenFilterPolicy 说明）。
> 4. **云端服务端/网页GM 行为**：云服务器上服务端与网页GM 由开机任务以 SYSTEM 启动，云服务器重启后自动开服；`一键打开GM` 打开 `http://云IP:6061/?token=<口令>`（自动带口令）；`注册账号` 走云端 `POST /api/register`（带 `X-ACT8-Token`，JSON `{"account","password","gm","cera"}`，PBKDF2-SHA256 60 万轮入库，可勾 GM 权限 + 初始点券 100 万）；账号列表读 `GET /api/accounts`（带口令）；`启动游戏/双开/4开` 的自动登录参数主机改为云公网 IP；`停止服务端` 走云端 `/api/shutdown-request`（失败回退 WMI 结束云端 `--serve` 进程）；`停止网页GM` 走 WMI 结束云端 `--webgm` 进程（开机任务保留）。
> 5. **网页 GM 远程访问口令**（服务端 `WebGm/WebGmHost.cs`，2026-12-28 修改）：新增启动参数 `--bind <IP>`（默认 `127.0.0.1`；`0.0.0.0`/`*`/`+` = 所有网卡）与 `--token <口令>`（6~64 位字母/数字/下划线/短横线）；传了 `--token` 后：`GET /?token=<口令>` → 302 跳回首页并下发 `Set-Cookie: act8gm_token=<口令>; HttpOnly; SameSite=Lax`，浏览器（app.js 同源请求）后续自动带 Cookie；`/api/*` 也接受 Header `X-ACT8-Token` 或查询串 `token`；无口令/口令错：页面返回 401「输入访问口令」页、API 返回 `{"ok":false,"error":"unauthorized: …"}`（HTTP 401）。不传 `--token` 保持旧本机无鉴权行为。远程模式未设 `--token` 时控制台会打警告。**不要**把无口令的 6061/27002 暴露公网；27002 控制口仍只绑 127.0.0.1。
> 6. **新增 GM API**：`POST /api/register`（WebGmApi.cs，受口令保护）：校验账号 2~20 位字母/数字/下划线、密码 1~32 位不含 `?`/空格、重名拒绝，写入 `accounts`（`account_name,password,gm_enabled,cera`）。实测：无口令 → 401；`/api/accounts` 带口令 → 200；注册 cloudgm1(gm=1,cera=1000000) 成功、重名/非法名拒绝、cloudp1(gm=0,cera=0) 成功；DB 还原空库。
> 7. **一键登录器 CLI 新增**：`--cli cloud-deploy`（云部署/本机演练，打印完整日志）、`cloud-stop`、`cloud-stop-gm`、`cloud-register <name> <pwd> [gm]`、`cloud-accounts`；`--cli status` 改为输出 `mode=local|cloud host=… server=… gm=… register=…`。`build.cmd` 改为同时编译 `src\Program.cs` + `src\CloudDeploy.cs`（GBK 编码，输出 `ACT8一键登录器.exe`）。
> 8. **实测（127.0.0.1 本机演练，2026-12-28 13:57–14:0x）**：`--cli cloud-deploy` 复制 188MB 文件到 `D:\ACT8CloudTest\ACT8Server` → 服务端监听 0.0.0.0:7001/7003、网页GM 监听 0.0.0.0:6061（token 生效）→ `--cli status` = `mode=cloud host=127.0.0.1 server=1 gm=1 register=1`；`cloud-register bossgm … 1`/`player1 … 0` 成功、重名拒绝、`cloud-accounts` 列出（bossgm GM=是）；玩家注册口 7003 socket 注册 cloudplayer1 成功并在云端账号列表可见（gm=0 cera=0）；无口令访问网页GM → 401 口令页 / API 401，带 `X-ACT8-Token` → 200；`cloud-stop`（stop.request 生效）、`cloud-stop-gm` 均成功，端口清空。GUI 点【一键开服】同样走通（启动页状态三绿 + 日志「云服务器部署成功」+ 云端账号列表；设置页云卡片截图 `2026-12-28_云服务器模式_设置页_云卡片.png`、启动页 `2026-12-28_云服务器模式_启动页.png`）。测试目录已删、V 库仍为空库 `5A3D5C6D6E065BA466BA307B41804A35`。
> 9. **新指纹**：`Server\60ACT8.Server.exe` = 55,576,917 B，md5 `309D7A088C00EB04559C2FE532FA71EE`（Vanilla）；`万能一键登录器\ACT8一键登录器.exe` = 145,408 B md5 `831881068B3A986684B3B2CEF033418A`；全配置（无 VanillaEdition）编译通过 55,669,418 B `EAF12911C5D307E3BFD06A13A5D6B2F5`。备份：`…\_v2_patch\cloud_deploy_20261228_bak\`（WebGmHost.cs / WebGmApi.cs / 一键登录器_Program.cs / ACT8一键登录器.exe.orig / 60ACT8.Server.exe.orig / 一键_launcher-config.json.orig）。

## 8. 服务端日志与证据关键字

`Server\runtime\server_log.txt`（每次启动覆盖/续写，测试后请删除）。

| 场景 | 关键字 |
|---|---|
| 登录/城镇 | `channel frame … id=`, `Citris login town position`, `Citris fatigue sent` |
| GM | `online GM command queued/drained`, `GM dungeon direct entry`, `Citris GM … command=6`（gold） |
| 拾取 | `Citris pickup uid=`, `Citris pickup notification 39` |
| 仓库 | `[cargo] character= … from=0:9 to=2:0 … committed=1` |
| 邮件 | `[mail] claim character=`, `[mail] send request …`、`[mail] send reject … error=`、`[mail] recipient query request …`、`[mail] send sender=… postage=…` |
| 商城 | `Citris cash purchase … committed=1 cera=… remaining=…` |
| 副本 | `maze selected …`, `move-map command 48 -> room`, `boss-check 127 … clear=1`, `dungeon-clear 31`, `clear cards prepared …`, `card selection ready`, `clear card claimed type=…`, `card reply 74 …` |
| 组队/PvP | `party publish …`, `party entry packet …`, `party dungeon all members loaded`, `party room … charged=1`, `pvp settlement character=… won=…` |
| 告警 | `[WARN]`（测试基线应为 0；`[ERROR]` 应为 0） |

- `opcode176`（城镇空闲约 30 s 一次 0 字节上行）自 s340 起为已知无副作用保活包：**吞包 + 5 分钟一条 INFO**（`Citris opcode176 (idle keepalive, known no-op) ignored`），不再 WARN。
- 空包/无回包类遥测（118、100、120、267）同样为 5 分钟一条节流 INFO。

## 9. 已知问题与限制

| 编号 | 级别 | 状态 | 说明 |
|---|---|---|---|
| F1' | 低 | **已修复（s340）** | 城镇空闲 0 字节 `opcode=176` 不再落 `unhandled command` WARN（改为 5 分钟一条 INFO，无回包无副作用，已用 `simcmd 176` 验证） |
| F2' | 待确认 | 待定 | 发布包 `server.ini` 含 `pvp_any_channel=1`，普通频道可通过协议开决斗场，但客户端频道列表不显示 PvP 频道（普通玩家无 UI 入口）。保留=GM/协议可用；关闭=普通频道开房会被拒。请按发布口径定 |
| F3' | 记录 | 已知 | PvP 模式 2（组队战）结算：胜者 `expDelta=1000`、败者 0、`points=0`、`grade=0`、`win_points` 不变。个人战/擂台赛/练习模式未点验 |
| F4' | 使用注意 | 已在 §2/§5 说明 | ① 新账号需先 `set-gm` 开 GM，否则指令静默丢弃；② 组队进本必须「各自 move area 1 2 → 再组队 → 队长 /gm dgn」 |
| F5' | 环境 | 非游戏问题 | 若 Windows「资讯和兴趣」浮层（`SearchApp.exe`）抢占前台，自动化截图/点击会落到浮层上；结束该进程即可恢复 |
| F6' | 测试操作 | **已闭环（s340）** | 游戏内发信此前失败是自动化点错框（点到正文而非收件人）；修正后 UI 寄信全链路通过，服务端协议级带金币寄信也通过。非 V 版功能缺陷 |
| — | 未覆盖 | 待补 | ① 游戏内 UI 带附件/带金币寄信；② PvP 其余模式与真实按键整局；③ 高难 30 分钟以上长时连刷 soak；④ 拍卖行/好友/公会在 V 版点验；⑤ 3–4 人组队与掉线重连 |
| — | 原版边界 | 预期 | 客户端为原版 `DNF.exe`（已去 29 字节活动页 URL 补丁）+ `version.dll`（加载器 + 字库补字）+ `d3d8.dll`（纯透传代理，不再强制窗口化或改写窗口样式）；105 度管家、MOD 开关、隐藏副本、骑士源助力等非原版功能在 V 版中不存在；活动仅原版 23 项 |

## 10. 交付前复核清单（建议每次发布前执行）

1. 指纹核对（下列 8 项应一致；服务端 exe 每次发布更新后请同步本表与发布说明）：
   - `Server\60ACT8.Server.exe` = md5 `309D7A088C00EB04559C2FE532FA71EE`（55,576,917 B）
   - `Client\DNF.exe` = `086E16E7F32A67895A72FB08A8172C85`（23,119,224 B）
   - `Client\version.dll` = `86D841B16DCCB7DE4A8023477121408E`（87,206 B）
   - `Client\d3d8.dll` = `8B6B1C276B816B91AC516DEDB505287D8C336F806E21EDF0C4595CB6715E8D0A`（44,738 B，PR #13 纯透传版）
   - `Server\runtime\Script.pvf` = `0847414E647863B8CD9D4D6013AFF0E3`（94,581,572 B）
   - `Server\runtime\dnf_60act8.sqlite` = 空库 md5 `5A3D5C6D6E065BA466BA307B41804A35`（720,896 B；交付前以当前库为准）
   - `普通登录器\ACT8普通登录器.exe` = md5 `6918340815321FD73D38264BE72D5D3B`（83,456 B，玩家版）
   - `万能一键登录器\ACT8一键登录器.exe` = md5 `831881068B3A986684B3B2CEF033418A`（145,408 B）
2. 交付库内容应为：`accounts` 0 行、`characters` 0 行、`character_*` 各表 0 行、`sqlite_sequence` 0 行；全局表保留 `dnf_event_log` 1 行（41 号角色活动）、`dnf_event_master` 1 行（总闸开）、`monster_reward_ref` 99 行、`npc_mood` 38 行（初始参考数据）。
3. 发布目录不应残留：`Server\runtime\server_log.txt`、`Server\runtime\dnf_60act8.sqlite-wal/-shm`、`Client\*.log`、`Client\DNF.trc`、`GM\cache\`。
4. 无残留进程（`DNF.exe`、`60ACT8.Server.exe`、两个登录器），7001/7003/27002/6061 无 LISTEN。
5. 若测试改动了库：先备份再测，测完按字节复制备份还原（不要用 sqlite backup API，避免页序变化导致 md5 漂移）。

---

*配套报告：`…\phase7\srv\_v2_patch\vtest\V版回归测试报告_s339.md`（8 项补测）、`V版回归测试报告_s340.md`（F6' 定位 + 176 静默）；主总结 `60ACT8脱壳与服务端模拟情况总结.md` §252/§253。*
