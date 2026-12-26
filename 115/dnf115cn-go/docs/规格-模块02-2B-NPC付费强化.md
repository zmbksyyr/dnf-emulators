# 规格-模块02-2B NPC 付费强化/增幅 + 2C 升级药水（阶段6）

一句话结论：按恢复版 R 蓝本实现 op80 付费强化/增幅（金币+个人背包材料 3037/3242 + 失败/降级/保护/Safe 失败计数）与 2C 升级药水（op44 使用写 active/冷却，op257 下发起始计时，portable/paid 非 Safe 掷骰加 Bonus，fixed/paid Safe 不吃）；个人材料槽已实现，共享材料槽≥363 与无保护 penalty3 碎装仍未实现并明确拒回。

## 1. 原始 PVF 表实抽（只读 `W\pvf-module02\raw-tokens`，PVF=`[workspace]\末世录服务端源码\data\Script.inner.pvf`）

- `etc/upgrade.etc`（`[table type] normal`）：255 行，每行 24 列。按 0 起始行号为当前强化等级；付费公式使用：列 8=武器失败权重、9=非武器失败权重、10=武器 penalty、11=武器 decrease、12=非武器 penalty、13=非武器 decrease、14=材料 id、15=材料数量；其余列（0=浮点示例 2.0/2.6…、1–7、16–23）未被 PvfPaidUpgrade 付费公式引用。
  - 行0：fw 0/0，penalty 1/1，decrease 0/0，材料 3037×10；行4：fw 20000/20000，penalty1，材料×50；行10：fw 75000，武器 penalty2/dec3、非武器 penalty3/dec0，材料×120；行11：fw 85000，武器 2/3、非武器 3/0，×140；行12：fw 86000，penalty3/3，×160；行13：fw 87000，penalty3/3，×180。
- `etc/amplifyupgrade.etc`（`[table type] amplify`）：255 行，每行 24 列，列义同上；材料 3242。行0：fw0，penalty1，×1；行4：fw20000，penalty2/dec1，×5；行10：fw60000，penalty2/dec10，×11；行11：fw70000，penalty3，×12；行12：fw80000，penalty3，×13。
- 共有公式表：`[cost]` 102 项（normal 0/120/260…46995@80；amplify 0/600/800/1100/1300…54000@80）；`[cost 100lv]` 20 项（normal 73875，amplify 92400）；`[cost weights by rarity]` normal `[0.5,1.5,3,5,8,4,6,8,8]`、amplify `[0.25,0.75,1.5,2.5,4,2,3,4,4]`（100lv 将第2项起改为4/8）；`[cost weight by upgrade level]` 仅 normal 有，19 组×5（level,4 权重），level0 组 `(0,0.25,0.25,0.5,0.5)`、level4 组 `(4,0.5,0.5,1,1)`。
- 安全强化表：`[safe upgrade item condition] [level]100`；normal `[usable rarity]`=`unique/legendary/epic/mythology/primeval/rare`（C# 枚举索引 common0,uncommon1,rare2,unique3,epic4,chronicle5,legendary6,mythology7,primeval8）；normal `[safe upgrade replace item] 10327284`、`[disjoint bonus item] 3243`；amplify 替换 10327285、bonus 3244。
  - normal `[safe upgrade]` 12 行（0..11，全部 `weapon=1`），每行8值 `(level,isWeapon,fw,decrease,failureIncrement,material,count,gold)`：行0 `(0,1,0,0,1,10327281,40,124448)`；行4 `(4,1,20000,5000,1,10327281,81,247893)`；行11 `(11,1,94000,1000,2,10327281,1529,4626036)`。
  - amplify `[safe upgrade]` 20 行（level0..9 × weapon 0/1），材料 10327282：level4 weapon `(4,1,30000,10000,1,10327282,55,876652)`，level4 非武器 `(4,0,30000,10000,1,10327282,46,490750)`；level0 非武器 `(0,0,0,0,1,10327282,16,189860)`。
- 材料脚本：3037=`stackable/material/cubepiece_clear.stk`，`[stackable type] ["[material]",2]`，无 stack limit/期限；3242=`stackable/material/crystal_contradictory.stk`，`["[material]",1]`，`[need material][3037,1000]`（校验忽略）。安全材料 10327281/10327282/10327284/10327285 均为 `[material],0`，带 `[need material]`/`[alternative materials]`。

## 2. 付费请求字段口径（沿用 2A 已实机验证的 parseUpgradeTicketRequest）

- 布局：`Mode(0强化/1增幅) | TargetSpace(0/3) | TargetSlot i16 | TargetItem u32 | SourceSpace=0 | SourceSlot i16 | ProtectionSlot i16 | NameExtent… | Safe u8`；`SourceSlot<363` 为个人背包材料槽（已实现）；`≥363` 账号共享材料槽（未实现，Unsupported 拒回）。
- `IsPaidMaterial(mode,item,safe)`：非 Safe 查两表行[14]（3037/3242）；Safe 查 SafeRows[5]（10327281/10327282）或 SafeAlternative（10327284/10327285，`IsMaterial` 对 SafeAlternative 返回 true）。
- 保护券：付费非 Safe 自动/显式选券（`SelectProtection(...自动=!r.Safe)`，`Req.ProtectionSlot==-1` 可由蓝本自动从背包挑选可用保护券）；Safe 且 ProtectionSlot!=-1 直接拒绝；旧保护券 `[protect equipment]` 2683432、`[amplify protect equipment]` 10007370；蓝本 Super 新保护未发现 PVF 实例、未实现。

## 3. 公式、结果与应答/提交

- 目标资格：Mode≤1；level<31；目标 EquipmentRule type 必须在 Types[13]（weapon, 空, coat, pants, shoulder, waist, shoes, amulet, wrist, ring, support, magic stone, earring）；rarity0..8；MinimumLevel0..115；Mode1 要求 rarity≥2；`[impossible upgrade]/[impossible reinforce]` 存在拒（Mode1 还查 `[impossible amplification]`）；`[impossible contents]` 按 Mode 查 upgrade/reinforce 或 amplify upgrade。付费 Mode0 要求目标 AmplifyType=0 且 Value=0；Mode1 要求 Type∈1..4 且 Value≠0（否则 Rejected）。
- 成功率：`FailureWeight` 取行[8/9]或行[10/12]；`Penalty/Decrease` 取行[10..13]；`chance=100000-FailureWeight`，roll=0..99999，`won=roll<chance`。
- 失败：penalty1 等级不变；penalty2 `new=max(0,old-Decrease)`；penalty3 有保护时按保护 Floor 处理并消耗保护券1张，**无保护 penalty3 当前明确 Unsupported 拒回、不扣材料/金币/装备（未实现 PlanDestruction；规格边界）**。
- 金币（四段 float32，`Round(v)=uint32(v+0.5f)`）：`cost = MinimumLevel>=96 ? HighCost[MinimumLevel-96] : Cost[MinimumLevel]`；`g = Round(Round(cost*Type[typeIndex]) * Rarity[rarity])`；normal 再乘 `LevelWeights[min(level,18)][weapon?0:1]`（无组为1）。实测算例：normal 101040030 r1 min80 武器 +0 = 21148（46995×1.2→56394×1.5→84591×0.25→21148）；normal 100050920 r4 min100 非武器 +4 = 295500；normal 100050240 r2 min80 非武器 +4 = 70493；amplify 100050240 +4 = 56700。安全分支金币直接用 SafeRow[7]（如正常安全武器 +4 failure1=247893，材料81）。
- Safe 失败计数：`state[175+level-4]`（仅 level4..13）；成功清零，失败 `min(255, old+FailureIncrement)`；Safe 成功率 `fw = max(0, row.fw - row.decrease*failures)`；normal Safe 只有武器行，amplify Safe 有武器/非武器 level0..9 行。
- 材料与金币提交：`CommitUpgradeTicketOnce` 同事务校验目标 212B before、目标/材料 stackable before、金币 before（`wallets.gold` 必须等于 GoldBefore 且≥GoldCost）、保护券 before，写入目标 after/材料扣减/金币 `gold=gold-GoldCost`/保护券扣减/item_use_replay；任一不符整体回滚；重放命中直接返回原响应不二次扣。
- 应答沿用 `EncodeUpgradeTicketSuccess`：Method=0（付费），`[0]=1`，`[1]=Mode`，`[2:4]=SourceSlot`，`[4:8]=材料剩余`，`[8:10]=保护券槽`，`[10]=0`，`[11]=旧等级`，`[12]=FailureResult(2=保护触发/3=破坏，未胜时)`，`[13]=新等级`，`[14]=TargetSpace`，`[15:17]=TargetSlot`，`[17:19]=0xffff`，`[19]=StateExtension 12B`，`[31]=Trailer 5B`；method0 不写金币尾。事件 `upgrade_80_ok/replay/unsupported/rejected/failed` 带 `paid/safe/chance_base/potion_item/potion_bonus/gold_before/gold_cost/failure_counter_before/failure_counter_after/method/replayed` 等；提交后按 `UpgradeTicketSlots` 发 NOTI14 槽更新。
- 未做/待实机确认：共享材料槽≥363；无保护 penalty3 破坏/奖励入包（含 DestructionBonus 未发）；Super/新保护券；付费路径字段布局按 2A 实机解析+蓝本 UsePaid 反推，待抓 2B 真实请求确认。

## 4. 2C 升级药水

- 实抽扫描范围：PVF `list/stackable.lst` 路径名候选 647 个（非全量 162,821 脚本枚举），命中 2 个：10004744（usual 强化用 `stackable/.../chn_upgrade_10004744.stk`，`[stackable type][\"[item upgrad buff usual upgrade]\",3000]`，group 351，Duration/Cooldown=180000ms，`[cooltime maintenance][1,1,1]`，`[effect maintenance][1,1,1,0]`，places `[village],[seria room]`，stack limit1，`[expert type][alchemist]`）；10004745（amplify 增幅用，`chn_amplify_10004745.stk`，bonus 3000，group 352，其余同）。两者无 `[daily delete]`/`[usable period]`、无 `[action usable condition]`，通过 `UpgradePotionRule` 校验；10004744/10004745 均 `[stack limit]1`。
- catalog `UpgradePotionRule`：识别两 tag，校验 bonus1..100000、duration 1..intMax-999 且第二值 myself、cooldown==duration、group≥0、maintenance 精确、places 必含 village 且只允许 village/seria room/dont use assult、expert 只允许 alchemist、item category 只允许 using limit info/event/auction free、impossible contents 只允许 charac cargo/gift/ban redeemitem、stack limit==1、需要材料成对、允许节白名单；`[action usable condition]` 仅允许 490001533/490001534 的 `[guildmember]`，其它带该节一律拒绝。
- 存储：`character_item_cooldown(character_id, cooldown_key, until_ms, PRIMARY KEY(character_id,cooldown_key))`，启动 `OpenUpgradePotionState` 建表；key `group:{Group}` → now+Cooldown，`upgrade-potion:{Mode}:{Item}:{Group}:{Bonus}:{Duration}` → now+Duration；active 查询 `cooldown_key GLOB 'upgrade-potion:{mode}:*' AND until_ms>now`，要求恰好一条，校验 bonus/duration/`until-duration<=now`，多条重叠/未来开始/格式错 fail closed；过期行忽略/清理。
- op44 使用流程：请求16字节（slot u16@0、template u32@7）；在 `def.Kind` 特殊物品拒绝前先 `UpgradePotionRule(template)`；要求城镇(`townSession!=nil`)、背包 space0 槽存在且 template/quantity 匹配、`CheckUpgradePotionEligibility`（等级/职业/过期/数量）；`UseUpgradePotion` 同事务：校验同 mode 无 active、group 冷却未过、扣1（剩余0删行）、upsert active 与 group 冷却；成功回 ack `01+plain[0:11]` + NOTI14 行，随后 `UpgradePotionEffects` 取两 mode active 编 257 通知，再记 `upgrade_potion_used`（含 `timers_count/timer_body_hex`）；失败回 `Refusal()` 记 `upgrade_potion_rejected`，不扣物品。**未做：44 号药水 replay 回执（重复请求同 mode 已激活会被拒绝且不二次扣）。**
- 通知 257：`gamewire.EncodeUpgradePotionTimers` → body=`[count u8]` + 每条 `[item u32 LE][seconds i32 LE]`，seconds=`ceil((Until-now)/1000)`，补齐到8字节倍数；单条16B、两条24B，空不发；kind0 opcode257 `send(0,257,body)`。
- op80 接线：portable/paid 非 Safe：`base=100000-FailureWeight`，`chance=min(100000, base+bonus)`，记录 `chance_base/potion_item/potion_bonus`；fixed（`Percent/100`）不读药水；paid Safe 不读；便携券带 bonus 设备与 active 药水互斥蓝本报错未遇到对应字段，未实现专门拒绝；药水过期/无 active 回到基础 chance。
- 测试：catalog 实抽两药水字段与非法类别；characters 使用扣1/删行、同模式 active 拒绝、组冷却拒绝、过期后可再用、双 mode 并存与顺序、257 秒数、重复 active fail closed；gamewire 16/24B 字节断言；cmd 单测覆盖付费公式/不足额拒绝/Safe 失败计数与清零/保护 penalty3/重放不二次扣/固定与 Safe 不吃药水、portable 与 paid 加成改变胜负。

## 5. 实测注意（给用户）

- 主库夹具见 `W\记录\20261226-阶段6-2B夹具发放记录.md`；药水 `[stack limit]1`，因此 ×30 分 30 格发放（usual 槽72–101，amplify 槽102–120、138–148，各格 qty1）。
- 目标装备槽25–30：槽25 101040031 r2 武器 +0；槽26 100050023 r3 上衣 +0；槽27 100050920 r4 上衣 +4；槽28 101040582 r2 武器 +4（normal Safe 武器目标）；槽29 100050240 r2 上衣 +0 增幅 Type1/Value10；槽30 100050920 r4 上衣 +4 增幅 Type3/Value30（amplify Safe 可用）。
- 所有 2B/2C 规则与应答都还只经过单测（`go test`），未在本轮实机启动验证；首次实测请先喝一瓶药水看 events `upgrade_potion_used`/257，再用槽25/26 做 +0→+1 成功，最后试槽27/28/29/30。