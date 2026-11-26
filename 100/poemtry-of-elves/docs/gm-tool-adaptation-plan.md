# GM 工具适配 FreshRoot 方案（待确认，不直接动手）

日期：2026-11-26。目标：让工作区里已有的 GM 工具（控制台 GmTool，及同协议的网页 GmWeb）能对 FreshRoot 生效。
原则：复用现有界面/协议，只改后端对接；FreshRoot 一侧写原创代码，只复现线协议行为，不照抄旧服反编译代码。

## 1. GM 工具现在是什么（已核实，非推测）

### 1.1 控制台 GmTool —— 本次适配的主角

位置：`~/workspace/user/files/gm-tool/`（GmTool.csproj、Program.cs、one-click-build.bat）。
- `GmTool.csproj`：net10.0，无外部包。
- `Program.cs`：**248 行**（不是 134 行——134 行是 2026-11-01 的 v1，磁盘上的已是 v2）。
- 构建产物 GmTool.exe 约 159 KB，控制台 CLI：双击无参数只打印用法退出，正确用法是在 cmd 里跑命令。
- 命令（Program.cs:47–95）：`status`、`characters`、`inbox <cid>`、`fatigue-status <cid>`、`fatigue <cid> full|<n>`、`gold-status <cid>`、`gold <cid> set|add <n>`、`cera-status <cid>`、`cera <cid> set|add <n>`、`level <cid> <1-100>`、`item <cid> <itemId> <count> [强化0-31] [amp <属性>]`。
- 规则（写在用法和注释里）：金币/点券/等级要求角色离线（退到选角界面），在线会被服务器拒绝；发物品走邮箱，在线也能发，角色进游戏开邮箱领取。
- 首次运行会问数据库路径，保存到 exe 旁边的 `gm-config.txt`（本地专用）。

### 1.2 协议 FormalGmWire（客户端与服务端约定的线格式）

- 传输：本机 Windows 命名管道，当前 Windows 用户专用（旧服管道宿主用 RawSecurityDescriptor 限当前用户 SID，`FormalGmPipeHost.cs`）。
- 管道名：`"DNF100-GM-" + SHA256(UTF8(DB 完整路径大写)) 前 24 个 hex`（`FormalGmWire.PipeName`，GmTool `Program.cs:212` 同款公式）。
- 帧：4 字节 LE 长度 + UTF-8 JSON；请求 `{"operation":"...","payload":{...}}`，回复 `{"success":bool,"data":...,"error":"..."}`（camelCase，`JsonSerializerDefaults.Web`）。
- 限制：请求 ≤64KB，回复 ≤8MB；旧服宿主每连接只处理一个请求，15 秒超时，回复后关闭（`FormalGmPipeHost.cs` 的 `C()` 循环）。
- 旧服服务端操作（`FormalGmApplication-gm-v3.cs:241–345` 的 switch）：`status`、`characters`、`inbox`、`mail`、`receipt`、`full-mail`、`full-prepare`、`full-receipt`、`item-options`、`fatigue`、`fatigue-status`、`gold`、`gold-status`、`cera`、`cera-status`、`level`、`quests`、`quest-complete`。
- 旧服源码位置：`~/workspace/goals/dfoserver-tier-3-multiplayer-milestone/hidden_files/clean20261114-extract/DfoServer/Game/Administration/`（FormalGmApplication.cs、FormalGmPipeHost.cs、FormalGmWire.cs、FormalGmReply.cs、FormalGmRequest.cs 等）。另有 `~/workspace/user/files/FormalGmApplication-gm-v2.cs` / `-gm-v3.cs` / `-fatigue.cs`（打给旧服的补丁文件）。

### 1.3 网页 GmWeb —— 同协议，顺带受益

位置：`~/workspace/user/files/gm-web/`（Program.cs 1921 行、index.html 1009 行，net10.0，引用 PvfLib；本地网页 http://localhost:5051/）。
- 突变类操作全部走同一条 GM 管道（`/api/call` 通用转发，`Program.cs:130`；`CallPipeAsync` 同款管道名/帧格式）。
- 另有直接读/写旧服 SQLite 的功能（不走管道）：`/api/accounts`、`/api/dungeon-limits`、`/api/dungeon-limit-reset|grant`、`/api/quest-uncomplete`、`/api/auth/login`、`/api/auth/set-password`（登录器密码验证，PBKDF2 加盐密文）。
- 物品/任务索引生成读 Script.pvf（PvfLib + sk.dat），与服务端无关，换服后照常用。
- 记忆记录：2026-11-03 用户选了“A21 网页控制台的样子，做网页版”；2026-11-06 用户要求物品搜索覆盖全类（stackable 3051 没进索引的问题待查）；用户后来给了自己的界面设计图（GM___-.png），要求按图做界面。

### 1.4 GmTool 有一个现存 bug（证据确凿，适配时必须修）

`gm-tool/Program.cs:184` 的 `FindAccountIdAsync` 读 `doc.RootElement.GetProperty("result")`，但服务端回复的字段是 **`data`**（`FormalGmReply` 的 `Data`，camelCase 序列化后就是 `data`；gm-web 的 `FindAccountIdAsync` 已兼容两种写法，注释写明“先 Data 后 Result”）。后果：`item` 命令在查 accountId 时抛 KeyNotFoundException。修法：照 gm-web 的写法，先取 `data`，没有再取 `result`。一行级修复 + 重编。

## 2. FreshRoot 现状（逐项核对）

FreshRoot：`~/workspace/serve100-rewrite/src/FreshRoot/`，net10.0。当前无任何 GM 入口（grep 确认：无 HttpListener、无 NamedPipe、无 5051/5052 引用）。
注意：`AppConfig.cs:12` 已有一个 `GmPort = 18081`（config.json 里也有），但全树无任何引用——是死配置，之前某次留下的占位。第一期不用它（管道不需要 TCP 端口），也不删，留待以后决定 GM HTTP 是否用它。

| GmTool 命令 | FreshRoot 现状 | 结论 |
|---|---|---|
| status | 无 GM 入口；但 CharStore 有 ValidateDb（CharStore.cs:97，返回 accounts/characters 数），Program.cs 有 Status 命令（Program.cs:176） | 新写，全部可读 |
| characters | `ListCharacters(accountId)` 只按账号查（CharStore.cs:249），无全账号列表 | 需新增 `ListAllCharacters()` |
| fatigue-status | `GetFatigue` 已有（CharStore.cs:595） | 新写，直读 |
| fatigue | 只有 `ChargeFatigue` 扣减（CharStore.cs:620），无绝对值设置 | 需新增 `SetFatigue` |
| gold-status / gold | state 有 `gold`（`NewState`，CharStore.cs:286–287，默认 0），无读写方法 | 需新增 `GetGold` / `SetGold`（set/add） |
| cera-status / cera | **完全没有点券概念**：state 无 cera 字段，无任何包带点券 | 需新增 state 键 `cera`（默认 0）+ 读写方法；注意：没有任何游戏包带点券，第一期只能做到 GM 记账，游戏内看不到数值 |
| level | 无直接改级方法；`AddExp`（CharStore.cs:462）按经验算级，`LevelForTotalExp` 是 private static（CharStore.cs:526） | 需新增 `SetLevel`：改 level 的同时把 exp 设为该级的累计阈值（Thresholds[0..L-2] 之和），否则下次加经验会按旧 exp 把等级算回去。附带好处：SP 是按等级派生的（`TotalSpForLevel`，CharStore.cs:567），改级后 SP 自动对上，旧服“SP/TP 不重算”的坑在 FreshRoot 不存在；TP 在 50 级以下本来就是 0 |
| inbox / item(mail) | **没有邮箱系统**：op99 只是 2B 占位（GameServer.cs:350 `select-mailbox99`），无邮件存储、无领取流程、无物品/背包系统（op13 各容器是静态模板） | 第一期做不了。inbox/mail 返回明确的“不支持”错误，不造假数据。发物品是第二期（见 §4） |
| quests / quest-complete（gm-web 用） | 任务只在会话内存里（`GameSession.AcceptedQuests`，GameServer.cs:83，默认 {3145, 9758}），CharStore 不存任务状态 | 第二期；且主线 3145 显示未接的问题正在另线查，GM 完成任务不能建在没证实的任务状态模型上 |
| 离线判定（金币/点券/等级/疲劳副本内拒绝） | **无会话注册表**：`HandleAsync` 每连接 new 一个 GameSession（GameServer.cs:111–117），不集中存放 | 需新增一个小型在线注册表（见 §3.3） |

CharStore 密码算法（供 gm-web 的 /api/auth/login 兼容判断）：`HashPassword` / `CheckPassword`（CharStore.cs:111–127）是 PBKDF2-SHA256、10 万次、16 字节盐、32 字节哈希，格式 `pbkdf2-sha256$100000$<salt>$<hash>`，与 gm-web 注释的“PBKDF2 加盐密文”同族；精确格式兼容是第二期的核对项。

## 3. 适配方案（第一期：管道 + 基础 GM 操作）

### 3.1 FreshRoot 新增 `GmPipeHost.cs`（原创代码，只复现线协议）

- 与旧服 `FormalGmPipeHost` / `FormalGmWire` 相同的线行为：管道名公式、4 字节 LE 长度 + UTF-8 JSON、camelCase（`JsonSerializerDefaults.Web`）、请求 `{operation,payload}`、回复 `{success,data,error}`、请求 ≤64KB / 回复 ≤8MB、每连接一个请求、15 秒超时、当前用户专用 ACL（P/Invoke `CreateNamedPipeW` + RawSecurityDescriptor）。
- 不照抄旧服文件（那是反编译代码）：按上述线事实重写。
- 管道名来源：FreshRoot 没有 DB，改用 store 路径——`Path.GetFullPath(<root>/state/store.json).ToUpperInvariant()` 代入同一公式。GmTool 一侧的 `PipeName()` 函数不用改，只改提示文字：让用户粘贴的“数据库路径”换成 FreshRoot 的 `state\store.json` 完整路径，`gm-config.txt` 照常保存。
- Windows 专属：`OperatingSystem.IsWindows()` 运行时守门；非 Windows（VM 探针环境）只记一行日志并跳过，不影响探针。编译期注意：P/Invoke 与 WindowsIdentity 声明在 Linux 上能编译（旧服同款文件在 VM 上编过），只在运行时守门。
- 每次操作记 DIAG（`_log.Write`，不用 Console.WriteLine）：`gm <operation> cid=... ok` / `... error=...`。
- 启动/停止：`Program.cs` 的 `RunAsync`（Program.cs:77）里随游戏监听器一起启动，停服时取消。

### 3.2 FreshRoot 新增 `GmApplication.cs`（操作分发，原创）

接 CharStore + 在线查询 + FileLog。第一期操作：`status`、`characters`、`fatigue-status`、`fatigue`、`gold-status`、`gold`、`cera-status`、`cera`、`level`。`inbox` / `mail` / `quests` / `quest-complete` 第一期明确返回不支持（错误信息写清原因，不返回假数据）。

### 3.3 GameServer 新增在线注册表（小改动）

- `ConcurrentDictionary<int, GameSession>`（charId → session）：`HandleAsync` 在 op4 选角成功后登记，连接断开时注销；提供 `IsOnline(charId)`、`IsInDungeon(charId)`（`GameSession.DungeonId`，GameServer.cs:64–85 已有字段）供 GM 层执行旧服同款规则：金币/点券/等级要求离线；疲劳在城镇在线可改、副本内拒绝。
- 备注：在线注册表也是多人联机设计 P1 已列的项，这次顺带落地。

### 3.4 CharStore 新增方法（文件 fallback 与 Postgres 两路，或明确标注仅文件路）

- `ListAllCharacters()`、`FindCharacter(charId)`（GM 只传 cid，需反查 accountId）。
- `GetGold` / `SetGold`（set/add 两种）、`GetCera` / `SetCera`（state 新增 `cera` 键，`NewState` 默认 0；老角色缺字段时按 0 处理，与 `tutorial_finished` 的缺字段处理同款）。
- `SetFatigue(accountId, charId, remaining)`（绝对值设置；仍走 0–156 上限）。
- `SetLevel(accountId, charId, level)`（改 level + exp 设为该级累计阈值；复用 `LevelForTotalExp` 的阈值表逻辑）。
- PC 上用的是文件 fallback；Postgres 一路按现有模式同款实现，或在方法内明确 `PostgresUp` 时抛“未实现”——写方案实现时定，不静默走错路。

### 3.5 GmTool 改动（最小）

1. 提示文字：`GetDbPath` 的询问语和报错提示里的“--channel100-database 路径”改为 FreshRoot 的 `state\store.json` 路径；`PipeName()` 公式不动。
2. 修 §1.4 的 `result`/`data` bug（Program.cs:184，先取 `data`，没有再取 `result`，与 gm-web 同款）。
3. 用现有 `one-click-build.bat` 重编（net10.0，无包）。
4. 不改协议、不新增命令。`inbox` / `item` 在第一期会收到服务端“不支持”的明确错误，等第二期。

### 3.6 gm-web：第一期不改代码，自动受益一半

- 同管道的 `/api/call` 操作（status/characters/fatigue/gold/cera/level）随 FreshRoot 管道 host 落地即通。
- 直接读/写旧服 SQLite 的功能（accounts、dungeon-limits、quest-uncomplete、auth/login、set-password）对 FreshRoot 不可用，第二期再定（新增管道操作或 gm-web 读 store.json）。

## 4. 第二期（不放在第一期，需另定）

- 邮箱与发物品：store.json 存邮件 + 领取流程（op99/op13 需客户端包配合）+ 物品 ID 校验（FreshRoot 不读 PVF，第一期后定“不校验直接发”还是“维护一张物品表”）。gm-web 的物品索引生成（读 Script.pvf）本身不受影响。
- 任务 GM（quests/quest-complete/quest-uncomplete）：CharStore 持久化任务状态后才做；等主线 3145 未接问题查清再定。
- 副本次数（dungeon-limits）：FreshRoot 没有副本次数概念，先不做。
- 登录器密码验证（/api/auth/login，5052）：CharStore 已有 PBKDF2 存取，核对格式兼容后接。
- GM HTTP（`GmPort` 18081 的死配置）：若以后要 HTTP 版 GM，再决定是否启用它；第一期不动。

## 5. 验证（按用户规矩）

- 构建 0 错误（`~/.dotnet-sdk10/dotnet build -c Release`）；探针全新目录 `tools/probe_freshroot.py` 要求 94/94（管道 host 在 Linux 下跳过，不影响探针）。
- 本地提交。不部署、不重启服务器、不推 GitLab。
- 功能验证必须在 PC（Windows 管道）上做：GmTool.exe `status` / `characters` / `fatigue-status` 等对着运行中的 FreshRoot 跑，需要用户授权 + 服务器在运行。这是探针测不到的，部署前单独报。

## 6. 待用户定的事（动手前请确认）

1. 管道名用 store.json 路径派生（推荐，GmTool 零协议改动）还是固定名？
2. 第一期范围是否就按 §3（status/角色/疲劳/金币/点券/等级；邮箱与发物品、任务第二期）？
3. gm-web 是否同批适配（它的管道操作自动通；SQLite 直读功能第二期）？
4. 点券第一期只做 GM 记账、游戏内不可见，是否接受？

---

## 7. 修订版（2026-11-26 10:28，用户纠正：以能调任务的 GmWeb 版为准）

### 7.1 纠正：上一版的基准错了

- 上一版以控制台 GmTool 为主角，第一期不含任务。用户纠正：当时做过一版还能调任务的，就按那一版来。
- 能调任务的那一版 = **GmWeb（网页版）+ 旧服 FormalGmApplication v3**。控制台 GmTool v2 没有任务命令（它的 11 个命令里无 quests/quest-complete）。

### 7.2 能调任务那一版到底包含哪些任务操作（逐项，附证据）

**管道操作（FormalGmApplication.cs，v3，2026-11-03 新增，注释 line 672-678）：**

1. `quests`（分发 line 295-297 → `Quests()` line 679-697）：查角色任务状态。请求 `{characterId}`；返回 `{characterId, online, active:[{slot, questId, triggerValue}], completedCount, completed:[已排序的 id]}`。active = `QuestRepository.LoadActiveQuests`；completed = `LoadClearedFlags` 的 key。只读，在线可查。
2. `quest-complete`（分发 line 246-248 → `QuestComplete()` line 699-758）：管理完成任务。请求 `{characterId, questId}` 或 `{characterId, questIds[]}`（1-100 个，id 1-65535，去重）。要求离线（`RequireOffline` line 663-670）。调 `QuestRepository.CompleteTargetAdminInTransaction`：标记完成、删进行中记录、处理转职/觉醒奖励和称号、同步父任务进度。**不发正常完成奖励**（无经验/金币/物品），**不授予副职业**（ChainType 20）。返回 `{characterId, completed[], alreadyCompleted[], titlesDelivered, growChanged, note}`。

**GmWeb 端口（Program.cs）：**

3. GET `/api/quests`（line 298-324）：按名字或编号搜任务索引。索引由 `LoadQuestIndex()`（line 1213+）读本地生成的任务索引（“生成物品+任务索引”用服务器 Data 目录密钥配置打开 Script.pvf 提取 .qst，`QuestEntry {Id, Name, Type, Grade}`）。只读；无索引时报错提示先生成。
4. GET `/api/quest-name`（line 325-339）：按 id 取任务名。
5. GET `/api/quest-complete-all-count`（line 343-391，2026-11-06 新增）：统计某分类（主线/支线）还剩多少没完成。调管道 `quests` 取已完成集合 + 索引分类（`GmQuestCategory` line 484-494：名字含“觉醒”→觉醒；含副职业名→副职业；grade=epic→主线；grade 非空非 epic→支线；其余→其他）。只计数不改动；在线角色会带 online 标记提醒先下线。
6. POST `/api/quests-complete-all`（line 396-478，2026-11-06 新增）：一键完成全部主线或全部支线。先调 `quests` 取已完成集合，剩下的按 100 个一批调 `quest-complete`；只走 GM 管道，不直接写库；角色必须离线。返回汇总 `{total, alreadyCompleted, toComplete, completed, failed, errors, titlesDelivered, growChanged, note}`。
7. POST `/api/quest-uncomplete`（line 835-887，2026-11-09 新增）：取消一个任务的完成（删完成记录，可重新接）。**直接写旧服 SQLite**（`UncompleteQuestInDb` line 1705+）；先调管道 `quests` 查在线状态，在线拒绝；账号共享任务会同时影响同账号角色。要求离线。

**GmWeb 任务 UI（index.html:396-427，导航 tag v3，line 197）：** 查看角色任务（`loadQuests()` → `/api/call` quests，line 681-703）、按名/编号搜任务、填编号完成任务（一次最多 50 个，UI 限制，line 414）、一键完成全部主线/支线（line 419）、取消完成（line 422-427）。页面提示（line 400-401）：需服务端补丁 v3、角色离线、管理完成不发奖励不授副职业、完成后重登。

**v3 全部 18 个管道操作**（FormalGmApplication.cs:238-350 分发）：status、characters、inbox、mail、receipt、full-mail、full-prepare、full-receipt、item-options、fatigue-status、fatigue、gold-status、gold、cera-status、cera、level、quests、quest-complete。

### 7.3 纠正上一版 §2 的一处错误

- 上一版 §2 写“任务只在会话内存里（`GameSession.AcceptedQuests`），CharStore 不存任务状态”——**不对**。核实：`CharStore.NewState` 已含 `accepted_quests`（CharStore.cs:287）；`GetAcceptedQuests`（:299）、`SetAcceptedQuests`（:333）持久化到 state_json `"accepted_quests"`（Postgres + 文件 fallback 两路）；`GameSession.AcceptedQuests`（GameServer.cs:83-90）在 op4 选角时从 CharStore 载入（:751-754），`PersistAcceptedQuests`（:192-202）写回。
- 但 FreshRoot **没有“已完成”概念**：全树 grep `completed` 只有一处无关注释（GameServer.cs:1362）。op21 的可接列表是写死的 `Packets.AvailableQuestIds = { 3145, 9758 }`（Packets.cs:277）。所以任务 GM 不能直接复用旧服的 cleared-flag 模型，必须新增完成态。

### 7.4 修订版第一期：管道 + 基础 GM + 任务 GM（GmWeb 为准）

**FreshRoot 侧（新增/改动）：**

- `GmPipeHost.cs`：同上一版 §3.1（不变）。
- `GmApplication.cs`：上一版 §3.2 的 9 个操作（status、characters、fatigue-status、fatigue、gold-status、gold、cera-status、cera、level）**加上**任务操作：
  - `quests`：请求 `{characterId}`；返回 `{characterId, online, active, completedCount, completed}`，与旧服同形。active = 该角色 accepted_quests（slot 按列表下标，triggerValue 暂填 0——FreshRoot 没有 trigger 概念，返回时注明）；completed = 新增的 completed_quests 列表（见下）；completedCount = 其长度；online 来自在线注册表。
  - `quest-complete`：请求 `{characterId, questId|questIds[]}`（沿用旧服 1-100 个、id 1-65535 的校验）；要求离线（在线注册表判定，与金币/点券/等级同款规则）；执行：把 id 从 accepted_quests 移除、写入 completed_quests（新持久化字段，见下）；返回 `{characterId, completed[], alreadyCompleted[], titlesDelivered:0, growChanged:false, note}`，note 写明“FreshRoot 管理完成只标记完成，不发奖励、不处理转职/觉醒/称号、不授副职业；完成后重登”。（旧服的转职/觉醒/称号处理在 FreshRoot 不存在——无称号系统、无转职流程——所以这两项固定为 0/false，不造假。）
  - `quest-uncomplete`（新增管道操作，替代 GmWeb 原来的直接写库）：请求 `{characterId, questId}`；要求离线；执行：把 id 从 completed_quests 移除（completed_quests 里没有则返回 deleted:0）；**不**自动加回 accepted_quests（op21 可接列表是写死的 {3145,9758}，删掉完成记录后任务即回到可接态，与旧服“删掉完成记录可重新接”同效）。返回 `{characterId, questId, deleted}`。
- CharStore 新增：state_json 增加 `completed_quests` 数组（`NewState` 默认 `[]`，老角色缺字段按 `[]` 处理，与 tutorial_finished 同款）；`GetCompletedQuests` / `SetCompletedQuests`（与 Get/SetAcceptedQuests 同款写法，Postgres + 文件两路）；`CompleteQuests(accountId, charId, questIds)`（accepted 里删 + completed 里加，一次写回）与 `UncompleteQuest(accountId, charId, questId)`（completed 里删）。在线注册表同上一版 §3.3（quest-complete / quest-uncomplete 的离线判定复用它；`quests` 查询本身在线可查）。
- 注意：任务 GM 的“完成”只影响服务端记录的完成态；客户端任务栏的显示仍以 op21/op561 为准——**主线 3145 显示未接的问题正在另线查，任务 GM 上线后若客户端仍显示异常，以那条线的结论为准，不要把 GM 完成当成修复 3145 显示的手段。**

**GmWeb 侧（第一期）：**

- 不改任务 UI 与 `/api/quests`、`/api/quest-name`、`/api/quest-complete-all-count`、`/api/quests-complete-all` 的代码：它们走管道（`/api/call` 转发 + 直接 `CallPipeAsync`），FreshRoot 管道 host 落地后即通。任务索引生成（读 Script.pvf）与服务端无关，照常用。
- `/api/quest-uncomplete` 必须改：原来直接写旧服 SQLite（`UncompleteQuestInDb`，Program.cs:1705+），FreshRoot 没有 SQLite。改为调新增的管道操作 `quest-uncomplete`（请求 `{characterId, questId}`），在线检查仍复用管道 `quests` 的 online 字段（原逻辑不变）。
- 提示文字：任务页“需要服务器补丁 v3”改为 FreshRoot 对应说明；数据源提示里的“数据库路径”改为 store.json 路径（与 GmTool 同款改法）。

**GmTool 侧（第一期）：** 同上一版 §3.5（提示文字 + 修 result/data bug + 重编）。控制台 v2 无任务命令，第一期不给它加任务命令——任务操作走 GmWeb。

### 7.5 第二期（不变，见上一版 §4；补充）

- 邮箱与发物品、副本次数、登录器密码验证、GM HTTP 同上一版 §4。
- 任务索引的“任务物品”覆盖（index.html:191 注：纯任务物品不在物品索引里，二期按 quest.lst 扫 .qst）仍是二期。

### 7.6 验证（同上一版 §5，增加任务项）

- 构建 0 错误；探针全新目录 94/94（管道 host 在 Linux 下跳过）。
- 任务 GM 的功能验证必须在 PC 上做：GmWeb 任务页对着运行中的 FreshRoot：查任务状态（quests）、完成指定任务（quest-complete）、一键完成主线（quests-complete-all）、取消完成（quest-uncomplete），每步核对 store.json 的 accepted_quests/completed_quests 与重登后的任务栏。需用户授权。

### 7.7 待用户定的事（修订版，动手前请确认；上一版 §6 以本节为准）

1. 第一期范围是否就按 §7.4（管道 + status/角色/疲劳/金币/点券/等级 + 任务 GM quests/quest-complete/quest-uncomplete；邮箱与发物品仍第二期）？
2. 管道名用 store.json 路径派生（推荐，GmTool/GmWeb 零协议改动）还是固定名？
3. quest-complete 的“不发奖励、不处理转职/觉醒/称号、不授副职业”与旧服一致，是否接受？（FreshRoot 本来就没有称号/转职系统。）
4. quest-uncomplete 改为走管道（不再直接写库），是否接受？
5. 点券第一期只做 GM 记账、游戏内不可见，是否接受？（上一版问题 4，原样保留。）
6. gm-web 是否同批适配（任务页随管道落地即通；SQLite 直读功能改走管道或第二期）？
