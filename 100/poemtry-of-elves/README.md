# DNF 服务端 · 从零重写（干净房间）

决定：2026-11-20，用户选方案 3——从零新写、自己的结构，不沿用 HF 反编译树的结构与代码。
只用协议事实（opcode、包格式、流程）作依据，全部代码自己写。

## 当前状态（2026-11-20 23:54，第六波已部署，真客户端实测中）

- **方向（用户 2026-11-20 18:08）：只做 S4，不做 37.8。** 37.8 分支已冻结（此前已完成并 Python 验证的部分不动）。
- **第六波（2026-11-20 22:30–23:08）：合入 Codex 在用户电脑上对第五波做的实测修改 + 修密码学。** 已部署到用户电脑并正在跑（PID 43832，23:08 构建，MD5 `6bc95f1745de75bbeed082c3252af8a9`）。
  - **密码学（真客户端抓包 6aa15c4a + session.json 实测证明）**：客户端用的就是服务端下发的 session key。两个实现错误已修：(1) XTEA 字节序——index 0（op1554）是大端，index 6/8（op8 角色列表）是小端（文档写“大端”是错的；小端 XTEA + session key[222:238] 把 op8 明文 `FF FF 02 00 00 00 00 00` 解得一模一样）；(2) XOR 密钥字在 item-10 材料的后 4 字节（绝对偏移 258，代码里是切片后偏移 4——`TransformBlocks` 会先把 key 切成 8 字节，写 258 会越界把会话静默杀掉，已修回并加注释）。op1314 仍用客户端初始密钥，服务端直接忽略、不断连。
  - **合入 Codex 的实测修改（10 个新文件 + 7 个改动文件）**：SelectCharacterReply（op4 ACK4，先于场景通知发）、ClientTutorialRooms + DungeonInfoPacket（新手副本 op28/op16 ack）、SessionCapture、AdventureNameStore（adventure_names 表 + op1430/1436 改名 + noti 1363 冒险团名状态）、S4Anubis/S4Khazad/S4Multi2（index 9/11/13 不再透传）、GameSession.SceneReadyCompleted + op120 场景就绪、op3 结束游戏 ack、TownPhase(40)（op1367）进城/回城都发、空账号不自动建角（EnsureDefaultCharacter 已从 S4 路径移除）、自画像名字读 adventure_names、GameServer op1 引导变换（--s4-encrypt-replies 时）。
  - **本地实测通过（真 socket，不是 Python 单元测试）**：起 S4 服务端，模拟客户端完整前置流程 op1554（大端 XTEA）→op1314（忽略）→op1256（XOR，解出 `00…01…01…` 与抓包一致）→op585→op8（小端 XTEA），服务端正确回 roster op2（38B，0 角色）+ noti 706 + noti 1363。**角色列表这一步已通。** 注意：第五波的 Python 回归套件文件在 /tmp 被清理丢了，这波没重跑全套 948 项——只做了上面这条真 socket 全流程验证；回电脑后以真客户端测试为准。
- **真 S4 客户端实测（2026-11-20 22:52，用户电脑，已通过的部分）**：
  - 登录通了：op1554 → op1 → op8，角色名单正常显示。
  - 建角通了：op5 建出角色 "test"（charId 1，job 0，slot 0，Lv.1）。
  - 冒险团起名通了：op1436/op1430，名字 "123" 已入库。
  - **S2C 必须加密**：不加 `--s4-encrypt-replies`，客户端在名单后断连并弹“此ID已在游戏中”。**启动必须带这个开关。**
  - 冒险团起名弹窗时机已修（23:05 部署）：未起名账号不在登录时弹 noti 1363，改到登录后 ≥4 秒的心跳（op1270/op1715）里发一次，避开防沉迷提示屏。已起名账号登录时直接发、不弹窗。用户账号已有名字 "123"，所以对该账号不会再弹；新账号待验证。
- **当前卡住的地方（2026-11-20 23:12 起，未解决）**：点“开始游戏”（op4）后进不去，屏幕一直停在选角界面。
  - 服务端日志看：op4 收到后已发 ACK4 + subtype-0 + subtype-1 + TownPhase(40) + op23 + op24；客户端随后发 op63/op140/op120/op15/op16/op143 和心跳，但一次 op37 都没发。
  - ACK4 已逐字节对过 Codex 的 5 份样本，布局一致，没错。
  - subtype-0 的名字错位问题已查清：37.8 老代码在角色 ID 后写 `WriteDstr(名字)`，S4 客户端在那个位置直接读职业/转职；但重写版本来就没写这个字段，所以不在这。
  - 正在查：解包客户端（`exe解包\DNF_unpacked.exe`）对这 6 个包到底期望什么格式，重点对 subtype-0/subtype-1/TownPhase/op23/op24。Codex 之前也卡在这一步，额度用完也没解决。
- **S4 已完成并 Python 验证（全套）**：
  - 加密：11 种算法全部实现（XTEA、CAST-128、RC6-byte、Twofish、AES-128、Skipjack、Blowfish、XOR word32、Noekeon；index 9=Anubis、11=Khazad、13=MULTI2）；S2C 加密开关 `--s4-encrypt-replies`（默认明文，**真客户端必须开**）。
  - 职业 0–15：职业在建角时一次定死（op5 的 job 字节就是已转职职业，如合金战士直接选），建角后不转职；一觉（Lv.50）→二觉（Lv.75）→三觉（Lv.100）走任务系统，无专用 opcode。
  - 主线任务：3145→3147→3148→4875→3149→…→3286（Lv.13–40）；后半段 3150–3286 全部标 PROVISIONAL（证据是用户实测日志 + S9A1 PVF 测试，未抄 Codex 反编译树；根特北门/电梯段未抄）。
  - 技能：op29 买技能、op38 用技能、op485 只记日志（noti 19 未建）；SP/MP/伤害/冷却为占位值。
  - 建角：op5/op693/op684（job 0–15，名字 2–18 字节 GBK，每账号最多 17 角色）。
  - 回城：op132（S4 CSV），回 38/0 或 38/1（按 3149 是否完成）。
  - 组队：op12 建队/op13 离队/op14 踢人/op706 邀请/op707 接受；noti 9 队员列表、noti 658 邀请待确认、noti 659 入队广播；**不发 noti 153**。
  - 掉落：怪死掉金币（必掉）+ 50% 掉 1 件装备；noti 40 地面物品、op43 拾取、noti 39 确认、noti 14 背包刷新。
  - 深渊（地狱派对）：cmd 1043 选地狱模式 + op16 难度字节；房间 76030→76031→76032，Lv.100 门禁，史诗掉率 10% 占位；史诗 roll 命中发 noti 40（史诗物品，地面），op43 拾取进背包（史诗 ID 暂用新手装备 ID 占位）。
  - 团本：op665 建团/op666 退团/op667 开团/op696 查 Boss 血；map 76040，Lv.80 门禁，Boss 占位 75025（血 1000）；单人可进，待接组队；Boss 死后 noti 602 + noti 601（4 张翻牌），op661 选卡进背包（每团限领 1 张）。
  - 升级/经验：noti 37（96B）发经验；升级重发 subtype-1（推测，见下）；经验表见 `Leveling.cs`。
  - 副职业：分解师/附魔师/炼金术师/控偶师，一人一个，走学习任务（op31/op34），无专用 opcode。
  - 商城：op63/noti 53 点券（抓包确认）；op876 目录、op64 购买（XTEA 加密）、op363 购买记录；限购已接线：op8 回包后追加 noti 706 限购信息（逐字节解码验证过，56 个 i32 全 -100 哨兵值，`[1]`=条数；每角色每件限购品限购 1 次，超了拒绝）。
  - 强化：op80 凯丽强化 +1~+15（成功率/费用占位，+7 以上失败掉 1 级，+11 以上失败碎装）；增幅 cmd 205（基础，红字属性后续）。
- **验证**：S4 回归套件 23 个文件 948 项检查全部通过（2026-11-20 晚，第五波后统一回归；其中 test_raid_reward_s4.py 有 1 处旧断言因商城第二步的 noti 706 接线过期，已按新行为改对——op8 后多读一帧 noti 706，服务端代码未动）；构建 0 错误 5 警告（2 个 Awakening.cs 旧警告 + 3 个 Codex 路由空引用警告，无害）。第六波追加真 socket 全流程验证（见上）。
- **最大的未验证点（真机测试重点）**：
  - 以下包体全是从第一性原理设计的，CSV 只给 opcode 号、抓包里 0 帧：掉落/拾取（noti 40/39/14、op43）、组队（noti 9/658/659）、团本回包（noti 591/588/596/602/635、翻牌 noti 601、op661 选卡）、强化回包（op80 同号 ack）、商城列表/购买（op876/op64/op363 回包）、增幅回包（cmd 205）。
  - 升级回包复用 subtype-1 是推测：没有任何抓包拍到升级瞬间；副本里中途收到 subtype-1 客户端接不接受未知。
  - 深渊：难度字节 4 是不是真代表地狱未验证；op1043 后目前不回包，客户端点了地狱模式后卡住就说明它在等 noti 679。
  - **经验曲线 n\*100 是错的**：交一个 3150（奖励 84656 经验）会从 Lv.13 跳到约 Lv.43；真客户端长时间游玩前必须用 PVF 经验曲线替换 `Leveling.cs`，否则主线节奏全毁。
  - 占位任务 ID：觉醒一觉/二觉 9001/9101、副职业学习任务 9201–9204——客户端 PVF 不认识，大概率不在任务列表里显示；真 ID 须从 PVF 任务文件提取后替换。三觉 6413/6423 已确认。
  - 团本 map 76040 是发明的 id，没有客户端地图文件；进不去就换一个客户端真实存在的 mapId。Boss 75025 只是占位。深渊史诗 ID 也是占位（新手装备 ID 代替真史诗 ID）；高强/增幅的成功率与费用是占位值，须从 PVF 强化表校准。

## 编译

- **前提**：.NET 10 SDK。VM 上 `dotnet` 不在 PATH，用 `/home/hatch/.dotnet-sdk10/dotnet`；用户电脑上装在 `C:\Program Files\dotnet\dotnet.exe`，PATH 里有，直接用 `dotnet`。
- **VM**：`cd ~/workspace/dnf-rewrite && /home/hatch/.dotnet-sdk10/dotnet build DnfServer.slnx -c Release`
- **用户电脑**：进源码目录 `dotnet build DnfServer.slnx -c Release`，或双击 `一键编译.bat`（编译 + 检查 DLL 是否生成，成功/失败有提示）。
- **产物**：`src/DnfServer.Host/bin/Release/net10.0/DnfServer.Host.dll`（主程序）+ `DnfServer.Protocol.dll` / `DnfServer.Game.dll` / `DnfServer.Infrastructure.dll`。构建 0 错误 5 警告是当前正常状态（见上）。
- **不要**用 `dotnet run` 跑正式服；先 build，再用下面的命令启动。

## 运行

- **启动命令（S4，真客户端必须带 `--s4-encrypt-replies`）**：
  `dotnet DnfServer.Host.dll --game-ip 127.0.0.1 --port 7001 --protocol s4 --s4-encrypt-replies`
- **在哪个目录跑**：`src\DnfServer.Host\bin\Release\net10.0\`（产物目录）。数据库和日志都相对这个目录。
- **日志**：服务端只写控制台，不写日志文件。启动时重定向保存：`... > server.log 2>&1`（一键启动 bat 已包含这一步；server.log 就在产物目录）。关窗口日志就没了，查问题先看 server.log。
- **客户端**：用 `Start-S4-Client.bat`（在 `100CN最后一个版本\`）启动 S4 客户端，不要直接双击 DNF.exe。服务端先起，客户端后起。
- **端口**：7001 频道选择器；游戏服监听 20 个频道端口（10006、10011、10015、10020、10023、10024、10045、10050、10053、10054、10056、10063、10067、10069、10074、10076、10078、10115、11011 等）。`--port` 只改选择器端口，游戏端口是写死的。
- **重启**：先停掉旧的 dotnet 进程再起新的；同一台机不要同时跑两个（端口会冲突）。释放端口用 `释放端口.bat`（杀 7001/10024 占用者）。

## 数据库

- **位置**：`Data/dnf.db`，相对启动时的工作目录。用户电脑上就是 `src\DnfServer.Host\bin\Release\net10.0\Data\dnf.db`。SQLite 文件，首次启动自动建库 + 建表，不用手动建。
- **里面有什么**：`accounts`（账号，Mid 认人）、`login_sessions`（登录会话）、`characters`（角色）、`character_appearances`（时装）、`character_quests`（任务进度）、`adventure_names`（冒险团名）、`character_items`（背包）等。
- **当前电脑上的数据（2026-11-20 23:52 实测）**：账号 10000001，冒险团名 "123"，角色 "test"（charId 1，job 0，slot 0，Lv.1）。
- **规则**：数据库跟着服务端走，换目录跑就是新库、空账号。服务器运行时不要复制/移动 .db 文件（要拷先彻底停服，只拷 .db，不要 -wal/-shm）。**不要删库**，角色和冒险团名都在里面；新账号测试用新 Mid 登录就行，不要清现有账号。
- **注意**：这是重写版自己的库，和 11-16 服务端的 `inventory.db` 不是同一个，别混用。VM 上看电脑的库要先把 .db 拷回来（sqlite3 只在 VM 上有）。

## 目标客户端

- **只做 Season4（V34.1.6.0）**（用户 2026-11-20 18:08 定死，S4 only）。37.8 分支已冻结，不再动。
- 客户端在用户电脑：`D:\BaiduNetdiskDownload\DNF100\100CN最后一个版本\DNF_SEASON4_OB_V34.1.6.0\`；解包文件在 `100CN最后一个版本\exe解包\`（DNF_unpacked.exe + opcode csv + Protobuf.json + Protocol.md）。

## 结构（照 S9A1 的干净分层，不抄代码）
- `src/DnfServer.Host` — 入口、TCP 监听、路由。
- `src/DnfServer.Protocol` — 组帧、编解码、加密（WireFrame / PacketWriter / PacketReader / Opcodes）。
- `src/DnfServer.Game` — 纯逻辑，不碰 Socket/SQL。
- `src/DnfServer.Infrastructure` — SQLite、配置、日志、PVF 读取。

## 协议事实（实测依据）
- 游戏服 10019：S2C 16B 头 `[cmd u8][opcode u16 LE][total u32 LE 含头][9 零]`；C2S 13B 头 `[type u8][opcode u16 LE][total u32 LE][6B]`。
- 频道服 7001：11B 头，msg 11/9/17，日期密钥 yyyyMMdd+"000006"，AES-128-ECB + zlib；msg18 头 12B（抓包证明）。
- 登录后最小序列（HF 实测）：op1 → op1554(1B) → op1 → op53 → op2 subtype-2 → op706 → op108 → op1755 → op1631/1632 → op637 → op4 → op2 subtype-0 → op105 → op342 → op19 → op2 subtype-1 → op13 → op1367 → op23 → op24。
- HP/MP 唯一位置：op2 subtype-1 stat89 偏移 40（HP）/ 44（MP），u32 LE。
- 时装：op2 subtype-0 外观行 `[槽位1B][物品ID u32][扩展][状态][链接][附魔][标志]`；客户端按物品 ID 查 PVF 拿模型，查不到不显示。

## 方向（用户 2026-11-20 15:43 确认）
- **配套现在这个登录器**：DNFLogin.exe v3（登录界面，输的账号就是 Mid）+ DNF100Launcher.exe v15-serverip（委托启动器，服务器 IP 从 instance.json 读）。重写服必须接这个登录器：7001 频道选择器照常，游戏服按 Mid 认账号。
- **一开始就从联机框架做**：不走 S9A1 单机路线。账号一人一个（Mid），会话按连接隔离，无全局共享状态，城镇同屏、组队从一开始就按多人设计。
1. 框架 + 频道选择器（7001 可连通）——**已完成并验证 2026-11-20**：独立 Python 客户端（DeepSeek 加密实现）完整走通 msg 11→12、9→10、17→18；频道列表 12B 头 + 20 频道（ch.111→11011）全部校验通过。启动：`dotnet run --project src/DnfServer.Host -c Release -- --game-ip 127.0.0.1 --port 7001`。
2. **联机框架——已完成并验证 2026-11-20**：SQLite 账号（accounts/login_sessions/characters，GetByMid→无则创建）；每连接一个 GameSession（互不共享状态）；TownRoom（38/0 共享、38/1 私有）；游戏服监听全部 20 个频道端口；op1554 预登录回包 type=1、1 字节 {1}（Mid="0" 与 "10000001" 都通，重复预登录断开，DB 表已建）。待决：op1（392B）后是否转 CAST-128 加密，待从 11-16 的 op1 握手确认；当前为明文（PlaintextGameCipher），IGameCipher 接口已留好。
3. 登录 + 选角（op1/op2/op8，接登录器传来的 Mid）——**已完成并验证 2026-11-20**：独立 Python 客户端用真实抓包（game-24）重放登录全流程：连接即发 op1（392B protobuf 频道信息，334 字节随机密钥）+ op1（72B，游戏 IP）→ op1554 预登录回 1 字节 {1} → op8 按 Mid 认账号（login_sessions → PreloginMid → "10000001"，无则创建，DB 已建账号）→ C2S op1 登录接受 → op2 subtype-2 角色名单（空名单 38B 与 1 角色 122B 都通过，15 字节头 + 角色记录 + 63 零字节 + 23 字节尾，与 HF/game-24 逐字节对过）。**关键发现**：游戏服明文可行——S2C 包体全是明文结构化数据；C2S op2 带 13 字节前缀（subtype 在原始体 [12]）；op1（392B）是 protobuf（field 3=334 字节密钥，field 30004=1931，30005=2120）；subtype-2 头是 15 字节（角色数出现两次：[7:11] u32 与 [13:15] u16），11-16 的 13 字节头 builder 是错的。
4. 进城 38/0（角色可见）——**已完成并验证 2026-11-20**：独立 Python 客户端重放登录→选角→进城全流程。触发：C2S op4（选角确认，2 字节槽位 u16）→ 回 subtype-0、subtype-1、op1367、op23、op24；C2S op120（进城就绪，0 字节）→ 回 op124 场景完成。**验证**：subtype-0 与 game-24 send-0010 逐字节相同（304B，test123 Lv.1，0 外观行）；subtype-1 HP=1800/MP=1400 在体偏移 40/44，头正确（stat89 长度 89）；op1367 townId=40；op23 38/0 (1677,222)；op24 名单；op124 与 game-24 相同。**同屏**：38/0 共享房，后进者 op24 看到 2 人；先到者收到进房/离房广播 op24（写序列化，GameSession.SendAsync）。**关键发现**：subtype-0 只发时装槽（0-11）与特殊槽，绝不发普通装备槽 12-25——37.8 客户端在此外观列表里见到装备项会崩（live7 二分验证）；装备渲染走 inventory（Mode A）。3149 规则：未完成主线 3149 前选角进 38/0 (1677,222)。**S4 已实现任务追踪**（见下文“主线任务（S4）”）：3149 交付后选角进赛丽亚房间 38/1 (450,234，私有)。37.8 暂全部按 38/0（37.8 任务系统未做）。
5. 时装（subtype-0 按 PVF 可解析 ID）——**机制已完成并验证 2026-11-20**：`character_appearances` 表（character_id/slot/item_id/color/state/link），`CharacterStore.LoadAppearances` 真读表；subtype-0 只取时装槽 0-11 与特殊槽（装备 12-25 自动过滤，防 37.8 客户端崩）；subtype-2 名单取全部行。**验证**：独立 Python 客户端，角色 fashion1（job 11）配 HF 云栖时装 10 件（slot 0-9，412550259/412560179/412570139/412500218/412510190/412540195/412520176/412530161/412580084/401590136）+ 新手装备 6 件——subtype-0 恰好 10 行且 ID 逐件相同、无装备行、长度 555B、尾正确；subtype-2 16 行全在。时装 ID 取自 HF subtype-2 实测（云栖，Lv.100，27 行），真客户端渲染过，PVF 可解析。**待真客户端确认**：这 10 件在城里是否实际显示（job 11 角色）。血蓝（Type1 stat89）已随进城完成（HP/MP 正确）。
6. 副本、任务、组队……一个功能一个功能来，每个都拿真客户端实测。

## 副本入口（2026-11-20 16:24，DONE+VERIFIED）
- C2S op15=ENTER_SELECT_DUNGEON（4B u32 区域 id）→ C2S op16=SELECT_DUNGEON（21B：[0:4] dungeonId u32、[4] difficulty u8；25/32B 填充体也接受）→ S2C op29 StartMap。op15 目前只记日志（无回复）；op27 选图信息（op15 的回复）尚未实现——真客户端需要 op27 才能走到 op16。
- **StartMap 是 24 字节，不是 21 字节。** "21" 是单个 actor 记录的宽度（2+4+2+4+1+1+1+1+4+1），不是体长度。实测：game-19-10 send-0089（room1），帧 total=40，体 24B `00 00 02 f9 45 b5 e4 00 00 00 00 00 00 01 f4 28 01 00 00 00 00 00 ff 00`（MapId 76020 在 [14:18]，LoadKind=1 在 [13]，PartySlot=255 在 [22]，尾 0 在 [23]）。体 = 23B 字段 + 1B 填充（补齐到 8 的倍数；room2 的 89→96 同样验证）。
- `Dungeon/StartMapPacket.cs`：`Build(gridX, gridY, mapId)` 返回 24B，`FirstRoomMapId = 76020`。op16 处理：解析 dungeonId/difficulty，记 CurrentMapId=76020、grid (0,0)，离开城镇房间并向剩余成员广播更新后的 op24，回 op29 type 0。
- `Opcodes.cs` 纠正：`StartMap = 29`（原先错写成 1395；1395 是冒险团请求，已改名 `AdventureGroup = 1395`）。新增 `EnterSelectDungeon=15`、`SelectDungeon=16`、`EnterRoom=30`、`FinishLoading=37`、`MoveMap=45`、`DungeonProgress=143`。
- 验证：独立 Python 客户端 `/tmp/test_dungeon.py` ALL PASS（14 项）——op29 total=40、体 24B、除随机种子外与 game-19-10 room1 逐字节相同；进副本后另一客户端收到 op24 人数 2→1；32B 填充 op16 同样返回 op29。回归全部通过（town/fashion/bootstrap）。Build 0 错误 0 警告。
- 下一步缺：op27 选图信息、房间内交互（op143 进度回复、op37、op30）、怪物（room2 的 3 个 actor）、移动（op45/op36）、回城、dungeonId→mapId 映射（目前固定发 76020）。

## S4 分支（2026-11-20 16:42 建，2026-11-20 17:40–18:00 加密补齐，Python 客户端验证）
- 启动：`--protocol 378|s4`（默认 378）。S4 用独立的 `S4GamePacketRouter`，37.8 路径一行未动。
- S4 opcode 映射（CSV 核对）：C2S LOGIN=1、SET_UDP_IP_PORT=2、SELECT_CHARACTER=4、CREATE_CHARACTER=5、GET_USERINFO=8、ENTER_SELECT_DUNGEON=15、SELECT_DUNGEON=16、FINISH_LOADING=37、MOVE_MAP=45、REQUEST_BLACKLIST=120、OPCODE_1554=1554；S2C CHANNELINFO=1、USERINFO=2、USER_AREA=23、AREA_USERS=24、ENTER_SELECT_DUNGEON=27、START_MAP=29、ENTER_GAMEWORLD_COMPLETE=124。**S4 有 TownPhase（op1367，值 40），进城/回城都发**（第六波实测确认；之前“S4 没有 noti 1367”是错的，已纠正）；noti 342 是 EXPAND_EQUIPSLOT_INFO。
- S4 流程：op1554→op1 LOGIN→op8 GET_USERINFO（subtype-2 名单）→op4 选角→[ACK4、noti 2 subtype-0/1、TownPhase(40)、noti 23、noti 24]→op120 场景就绪→noti 124。op15/op16→noti 29 StartMap 24B。S2C 包体复用 37.8 的 builder。**S2C 必须加密（`--s4-encrypt-replies`），否则真客户端在名单后断连。**
- 加密 `S4/S4Cipher.cs`：334B 密钥，index=opcode%14。**11 种算法已全部实现**（2026-11-20 18:00）：XTEA（index 0/6/8，index 0 大端、6/8 小端）、CAST-128（index 1，RFC 2144，16B 密钥，RFC 附录 B 向量验证）、RC6-byte（index 2，**不是标准 RC6-32/20**，见下）、Twofish（index 3，标准 Schneier，32B 密钥）、AES-128（index 4，ECB）、Skipjack（index 5，NIST，10B 密钥）、Blowfish（index 7，客户端部分调度，见下）、XOR word32（index 10，取 item-10 材料后 4 字节作 LE u32 异或每 4B 字）、Noekeon（index 12，Bouncy Castle 移植）。index 9=Anubis、11=Khazad、13=MULTI2（第六波补齐，不再透传）；非对齐体明文透传。
- **RC6-byte（index 2）是客户端变体，不是标准 RC6**：文档标注“RC6（字节）”。标准 RC6-32/20/b=60 已用 Python 对 IETF 向量验证通过，但对 3 组客户端 fixture 向量全部失败。客户端变体：44 个 BYTE 子密钥（初值 `(byte)(99-71*j)`），132 次混合只用密钥前 32 字节（8 个 LE 字），60 字节切片的后 28 字节不用；轮函数保留 RC6 形状但加字节子密钥。实现按 `Client100Rc6ByteCipher` 的做法，3 组自测向量全部复现。换回标准 RC6 只需改三个方法，但会与真机向量冲突。
- **Blowfish“部分调度表”**：客户端用截断的 S 盒（每盒只展开 0..127 项，128..255 留初始 π 常量），op1715 抓包 CRC 8404C176 已证实。重写按此实现。
- **S2C 加密开关**：`GameServer` 构造参数 `S4EncryptReplies`（默认 false）+ CLI `--s4-encrypt-replies`。false = 回包明文；true = 所有 S2C 回包体先经 `S4Cipher.Encrypt` 再组帧，加密失败记日志并回退明文。**例外：连接时的 op1 392B/72B 恒为明文**——它是密钥交换包，用它携带的密钥加密自身是循环依赖。**真 S4 客户端要求加密 S2C，已实测确认（22:52）：必须加开关。**
- **op2 SET_UDP_IP_PORT**：已实现 handler。体结构取自 live7 `UdpEndpointReport` 线格式（小端、≥15B：NAT 类型 + 内外网 IPv4 + 端口 + MTU），**provisional、无真实 S4 抓包佐证**。解析成功存入 GameSession（UdpNatType/UdpInnerIp/UdpOuterIp/UdpPort/UdpMtu），不回包（文档未定义回包）。
- 纠正：op1 392B 体是 `[u32 protobuf 长度][protobuf]`，protobuf 从体偏移 4 开始（不是 20）。
- 验证：`/tmp/test_s4.py` 17/17；`/tmp/test_s4_c2s_encrypted.py` 10/10（CAST-128 加密 op1 登录、RC6 加密 op16 回 noti 29）；`/tmp/test_s4_encrypted.py` 39/39（开关 ON/OFF 两态）；`/tmp/test_regression_rebuilt.py` 27/27（37.8 回归重建版，/tmp 被清空后重建）；C# 自测 `tools/cipher-selftest/` 177 项全过；build 0 错误 0 警告。
- 待真 S4 客户端确认：加密起点、XTEA/RC6-byte/Blowfish 端字序与变体、op2 体结构、S4 新职业 ID。

## 主线任务（S4，2026-11-20 18:15，DONE+VERIFIED；37.8 未做）
- **只做 S4**（用户 2026-11-20 18:10 明确：只做 S4，不做 37.8）。37.8 的 `GamePacketRouter` 一行任务代码没有，op31/op34 在 37.8 下仍是未实现操作码（忽略）。
- 抓包证据：op342/op19/op708/op706 **不是**任务包（S4 CSV：noti 342=EXPAND_EQUIPSLOT_INFO、noti 19=SKILLINFO、noti 708=CASH_SHOP_PURCHASE_LIMIT_INFO、noti 706=LIST_GUILD_SUPPORT_CHARAC）。真正的任务包是 C2S 31 ACCEPT_QUEST、32 GIVEUP_QUEST、33 SET_QUEST_TRIGGER、34 FINISH_QUEST，S2C noti 21 ACCEPTABLE_QUEST_LIST、291 QUEST_TRIGGER_LIST、356 CLEAR_QUEST_LIST。game-24 实测：C2S op31 接任务 3145（recv-0042，4B 体 `[u16 31][u16 questId LE]`）；S2C op21 新手 Lv.1 可接列表 3105-3112（send-0071，24B 体）；HF op21 Lv.100 为 169 个 ID（不含已完成的 3145-3149）。
- op21 体结构（两样本验证）：`[u32 protobuf 长度][protobuf]`，protobuf field 2 varint=角色等级，field 4=packed varint 任务 ID。op34/op32 的 4B 体是**按 op31 类推，未实测**；op33 体未知，只记日志。
- 实现：`Game/Quests/Quest.cs`（任务定义 + 目录：3105-3112、3145、3147 林纳斯的请求、3148、4875、3149 营救赛丽亚；3147 前置 3145——3146 未见于抓包，不编造；除 3147/3149 外的名字是占位，客户端显示走自己 PVF 文本）、`Game/Quests/QuestPackets.cs`（op21 组包/解析、op31/32/34 的 4B 解析）、`Infrastructure/QuestStore.cs`（SQLite `character_quests` 表：character_id/quest_id/state/accepted_at/completed_at；state 1=进行中、2=已完成（预留）、3=已交付）。`S4GamePacketRouter` 接 op31/op32/op33/op34：接任务查前置、未接过才记 accepted；交任务只从进行中转已交付，**奖励只记日志**（exp/gold 暂无发包路径，角色记录也无 exp 字段）；每次成功后回刷新后的 noti 21。op21 在 op37 FINISH_LOADING 时随 noti 124 一起发（触发点未实测确认，HF/game-24 都在进城后发 op21）。
- 3149 规则：`QuestStore.IsQuestCompleted(characterId, 3149)`——完成前选角进 38/0 (1677,222，共享房)，完成后进 38/1 (450,234，`TownRoomRegistry.CreatePrivate` 私有房）。
- 验证：`/tmp/test_quests_core.py` **17/17 ALL PASS**——登录→选角→op37 回 [noti 124, noti 21（Lv.1，3105-3112+3145）]→链 3145→3147→3148→4875→3149 逐个接/交（每步 noti 21 正确增减）→重登同 Mid 角色进 38/1 (450,234)→DB `character_quests` 5 行 state=3。Build 0 错误 0 警告。完整回归套件未跑（由主 agent 统一跑）。
- 未做：杀怪目标（只有对话交付型）、支线/觉醒/副职业、op291/op356、奖励真正发经验/金币、真客户端确认（任务列表能不能显示、接/交走不走得通、3149 后进不进得了 38/1）。

## 真客户端首测（2026-11-20 16:11，用户）
- 用户发来的日志 `server-80a3139e.log` 是 **11-16 服（DfoServer）**，不是重写版——重写版之前一直没打包交付，用户手里没有可运行的重写版，测的只能是 11-16。**教训：进度到可测时必须先交付可运行包，再谈实测。**
- 11-16 的失败点：频道选择器正常（7001 多次连接都通），客户端连上游戏端口 10015，11-16 发了 op1 392B+72B，客户端回 op1314（total=45，body=32），11-16 校验明文 CRC 不通过（`Target request plaintext CRC does not match`，Client100GameHandshakeHandler.cs:14816），主动断开 → 客户端弹「网络连接不稳定(-1)」。游戏-24 的 op1314 是 total=42，这次是 45B，体不同。重写版不校验 op1314（未实现的操作码直接忽略），不受此影响。
- **Mid 非数字 bug（重写版，2026-11-20 修复）：** 准备交付时发现 `Prelogin.Parse` 与 `LoginRequest.Parse` 都要求 Mid/账号全是数字，但用户登录器的账号是 `dnf_60041`（带字母下划线），重写版会直接拒绝登录（已用该账号实测复现，`Prelogin Mid must be numeric`）。已改：Mid 只要求可打印 ASCII（0x21-0x7e），op1 账号 blob 长度上限 1-10 → 1-30。
- **首次登录自动建角（2026-11-20 新增）：** `CharacterStore.EnsureDefaultCharacter` —— 账号下无角色时，在 op2 名单请求时自动建一个默认角色（job 0、Lv.1、38/0、名字 test+账号前 4 个字母数字），带 HF 云栖时装 10 件 + 新手装备 6 件。原因是重写版还没有建角流程，且 DB 是空的（用户 11-16 的角色不在重写版 DB 里），不自动建角用户进不去城。待建角 opcode 实现后替换。
- **交付包：** `~/workspace/user/files/DnfServer-rewrite-20261120.rar`（MD5 cb2c3bfcee8b00927dd8410a671e3443，1,361,766 B），含 win-x64 框架依赖发布 + `启动服务端.bat`（GBK、无 BOM、CRLF）+ `说明.txt`。双击 bat 即跑（dotnet DnfServer.Host.dll，127.0.0.1:7001），首次运行自动建 Data/dnf.db。

## 经验曲线（2026-11-20 新增工具，真曲线待从用户 PVF 提取）
- **缺陷已确认**：`Game/Characters/Leveling.cs` 的 `ExpForLevel(n) = n*100` 是占位公式，**真机用之前必须替换**。主线 3150 一个任务奖 84656 经验（`Quest.cs:117`），按 n*100 精确算：Lv.13 起始累计 7800，交完 92456，对应 Lv.**43**（之前说的“约 41 级”是低估，工具自测已验算：50×43×42=90300 ≤ 92456 < 50×44×43=94600）。后半段主线走完等级会冲到 50+，主线节奏全毁。
- **工具**：`tools/exptable-extract/`（2026-11-20 新增，build 0 错误 0 警告，自测 9/9 全过）。只读用户自己的 `Script.pvf`，读 `character/exptable.tbl` 原始字节，按 5 字节记录解码（type 0 = i32 LE；type 9 = 高/低 u32 对，10 字节），校验 ≥100 行、全部 ≥0、单调不递增（任一失败不出表），输出可直接粘进 `Leveling.cs` 的 C# 数组 + 每级 sanity 检查（Lv.13 交 3150 必须只到 Lv.14，否则打 WARNING）。
- **用法（在有 Script.pvf + 原版 DNF.exe 的电脑上）**：`dotnet run -c Release -- <Script.pvf> <DNF.exe> [exptable.txt]`。无 PVF 时 `dotnet run -c Release -- --selftest` 只验解码器与校验逻辑。注意：曲线只能从 PVF 来——重写规则禁止从 37.8 反编译树里抄数据（只有主线任务和技能可以参考它），所以不要去翻旧树的 ExpTableProvider。
- **待做**：用户跑一次工具，把输出的 100 个数贴进 `Leveling.cs`（替换 `ExpForLevel`/`TotalExpForLevel`/`LevelForTotalExp` 三处），重建 + 跑统一回归。HP/MP 线性增长（1800+200/Lv、1400+100/Lv）同样是占位，待 PVF 角色成长表（`character` 目录各职业 growth）校准。

## 对照（只作行为参考，不抄代码）
- 11-16 服务端（可玩的对照）：`D:\BaiduNetdiskDownload\DNF100\cn100-server-11-16\`（用户电脑）。
- HF 抓包：`~/workspace/user/files/HF.pcapng`（158 帧 S2C 基线）。
- game-24 抓包：`~/workspace/cap-game24/`。

## 约束
- 不复制 DfoServer / S9A1 的代码文本；只参考行为与协议。
- 每阶段真客户端实测通过才算完成。
- 11-16 服务端继续保留为可玩的对照，不删除。
