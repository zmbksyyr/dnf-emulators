# 幽暗密林（副本 ID 3）第一迷宫房间/怪物表 — PVF 解析结果

> 只读分析，不改代码。数据来源：客户端 Script.pvf（ClientPatch-v1.2.8）。
> 任务范围：第一迷宫（quest 3145“森林里的暗精灵”，用户当前任务线）。

## 1. 关键纠正：不要用 `dungeon/3.dgn`

- `dungeon/3.dgn`（旧格式，`[map info]` + `[grid]`）是**过期文件**，与当前 PVF 脱节：
  - 它的 `[grid]` 引用怪 ID 10033/10034/10035/10036/20000/30000，**在当前 `monster.lst` 里不存在**；
  - 它的 `[map info]` 数字（1、6、7、8、9、10）若当 MapId，指向 `Map/Lorien/`（洛兰），不是幽暗密林。
- 真正的副本定义在 **`Dungeon/Act1/MirkWood.dgn`**（`list/dungeon.lst`：`3 => Dungeon/Act1/MirkWood.dgn`）。
  同理教程本 7115 的真路径是 `Dungeon/Cataclysm/NewTutorial/Swordman_M.dgn`（不是 `dungeon/7115.dgn`）。

## 2. 方法（已用教程本校验通过）

- `.dgn` 的 `[map specification]`：`` `map` X Y MapId ``（S100 `DungeonCatalog` 同款正则），给出每间房的坐标与 MapId。
- 怪物在 **`.map` 文件**的 `[monster]` 块里（S100 `MaterializeRoom` 同款正则）：
  `code ? ? X Y ? randDrops fixedDrops `attrs``，第一位就是 op29 的 code。
- op29 怪物项（S100 `DungeonPackets.Start`）：`U16 0, U32 packetIndex, U16 actorId, U32 code (= ClientCode ?? Code), U8 level, U8 wireType, …`
  - **actorId**：每趟副本从 402 起按房间顺序递增的运行期编号（`DungeonRun(firstActorId = 402)`），不是怪模板 ID。
  - **code**：`.map` 里怪的第一位数字（怪模板 ID）。
  - **level**：`num11 + (num10 != 0 ? basisLevel : 0)`；幽暗密林 `[basis level] 5`，故全员 Lv.5。
  - **wireType**：attrs 含 `boss` = 3，`super champion` = 2，`champion` = 1，否则 0。

### 校验（教程本 53127，与 S100 日志 op29 逐字节一致）

- `Map/Cataclysm/NewTutorial/Swordman_M/53127(0,0).map` 的 `[monster]`：3 只怪，全是 code **62969**、Lv.1。
- S100 日志 request=45 的 op29：actor 402/403/404、code 62969×3。**完全吻合，解析方法可信。**

## 3. 第一迷宫房间表（`[size] 4 2`，`[start map] (0,1)`，`[boss map] (3,0)`）

| 序号 | MapId | 房间坐标 (X,Y) | .map 文件 | 怪物（按 .map 内顺序） |
|---|---|---|---|---|
| 1（首间） | **58548** | (0,1) | Map/Mirkwood/Mirkwood1.map | 4 只：哥布林×4（code 1） |
| 2 | **58549** | (1,1) | Map/Mirkwood/Mirkwood2.map | 5 只：哥布林(1)、哥布林投掷手(2)、哥布林(1)、山岭哥布林(4)、海哥布林(3) |
| 3 | **58550** | (1,0) | Map/Mirkwood/Mirkwood3.map | 5 只：山岭哥布林(4)、海哥布林(3)、胆小哥布林(10)、山岭哥布林(4)、海哥布林(3) |
| 4 | **58551** | (2,1) | Map/Mirkwood/Mirkwood4.map | 5 只：哥布林投掷手(2)、哥布林(1)、牛头巨兽·兵(11)、牛头巨兽·兵(11)、哥布林(1) |
| 5 | **58552** | (2,0) | Map/Mirkwood/Mirkwood5.map | 5 只：牛头巨兽·兵(11)、哥布林(1)、哥布林督军(5)、牛头巨兽·兵(11)、哥布林(1) |
| 6（Boss） | **58553** | (3,0) | Map/Mirkwood/Mirkwood6.map | 8 只：哥布林(1)、海哥布林(3)、哥布林督军(5)、山岭哥布林(4)、**牛头巨兽 TauBeast(12，type=3 Boss)**、牛头巨兽·兵(11)、牛头巨兽·兵(11)、哥布林投掷手(2) |

- 怪总数：4+5+5+5+5+8 = **32 只**。全部 8 种怪 code（1、2、3、4、5、10、11、12）都在 `monster.lst` 里有对应 `.mob`。
- 怪名对照（monster.lst）：1=Goblin 哥布林，2=GoblinThrower 哥布林投掷手，3=SeaGab 海哥布林，4=HillGab 山岭哥布林，5=GoblinTaskmaster 哥布林督军，10=CowardGoblin 胆小哥布林，11=TauArmy 牛头巨兽·兵，12=TauBeast 牛头巨兽（Boss）。

## 4. 可直接写入 `Packets.cs` 的 StartMapRooms（actor 从 402 起按房顺序递增）

```csharp
[58548] = (0, 1, new (ushort, uint)[] { (402, 1), (403, 1), (404, 1), (405, 1) }),
[58549] = (1, 1, new (ushort, uint)[] { (406, 1), (407, 2), (408, 1), (409, 4), (410, 3) }),
[58550] = (1, 0, new (ushort, uint)[] { (411, 4), (412, 3), (413, 10), (414, 4), (415, 3) }),
[58551] = (2, 1, new (ushort, uint)[] { (416, 2), (417, 1), (418, 11), (419, 11), (420, 1) }),
[58552] = (2, 0, new (ushort, uint)[] { (421, 11), (422, 1), (423, 5), (424, 11), (425, 1) }),
[58553] = (3, 0, new (ushort, uint)[] { (426, 1), (427, 3), (428, 5), (429, 4), (430, 12), (431, 11), (432, 11), (433, 2) }),
```

- 首间房 58548 的 op29：23 + 22×4 = **111B**，怪数 4（之前错发成 23B、0 只怪）。
- Boss 房 58553 的 op29：23 + 22×8 = **199B**，怪数 8；Boss 是第 5 只（actor **430**，code 12）。

## 5. 集成时要注意的三点（StartMapRooms 表本身装不下）

1. **等级**：幽暗密林怪全是 **Lv.5**（basisLevel=5），但 `Packets.StartMap` 现在把 level 写死成 1。照抄上表的话怪会显示 Lv.1。想发对需把 level 做到表里（或按 MapId 查 basisLevel）。
2. **Boss 的 wireType**：Boss 牛头巨兽（actor 430）wireType 应为 **3**，其余怪为 0；`StartMap` 现在把 wireType 写死成 0。只影响 Boss 怪的 wireType 字节。
3. **op28 boss 坐标**：第一迷宫 boss 在 (3,0)，故 `DungeonInfo` 的 bossX=3、bossY=0（现在 `Packets.DungeonInfo` 只对 7115 写 bossX=3，其余写 0；副本 3 也应写 3）。

## 6. 其它迷宫（同一 .dgn，供后续用，不在本任务范围）

| 迷宫 | quest-connection | MapId | start | boss |
|---|---|---|---|---|
| 第二 | 3145 | 76121–76126（`Map/Cataclysm/Granflores/01_Mirkwood/3145_7612*.map`） | (0,1) | (4,0) |
| 第三 | 3146 | 76131–76136（`…/3146_7613*.map`） | (0,0) | (4,1) |
| 第四 | 7939 | 655811–655814 | (0,0) | (3,0) |
| 第五 | 7940 | 655815–655818 | (0,0) | (2,1) |

> 注意：第二迷宫也有 quest-connection 3145。S100 选迷宫时优先匹配 quest（`[quest connection]`），无匹配才用无 quest-connection 的默认迷宫（即第一迷宫 58548–58553）。
> 本任务按 parent 指令只做第一迷宫；若实测发现进本后房间与 58548–58553 不符，再核对用户进本时实际生效的是哪个迷宫。

## 7. 证据文件（VM /tmp，PC D:\pvf-work\）

- `.dgn`：`/tmp/MirkWood.dgn`（PC `D:\pvf-work\MirkWood.dgn`，2732 字符）、`/tmp/Tutor_Swordman_M.dgn`（校验用）。
- `.map`：`/tmp/Mirkwood1.map`～`/tmp/Mirkwood6.map`、`/tmp/Tutor53127.map`。
- 索引：`/tmp/map.lst`（1.35MB）、`/tmp/monster.lst`、` /tmp/dungeon.lst`。
- 反编译依据：`~/workspace/serve100-ref-pc/Serve100.GameWorld.Dungeons/DungeonCatalog.cs`（`[map specification]` 正则、`MaterializeRoom`、basisLevel）、`Serve100.Network.Builders/DungeonPackets.cs`（op29 `Start` 逐字段）、`Serve100.Game.Dungeon/DungeonRun.cs`（`firstActorId = 402`）、`Serve100.Game.Dungeon/MonsterSpawn.cs`（`ClientCode ?? Code`、`WireType`）。
