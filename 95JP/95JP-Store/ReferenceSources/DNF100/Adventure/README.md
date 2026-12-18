# DNF100 冒险团 / 阿拉德 —— 源码提取包

从 `D:\BaiduNetdiskDownload\DNF100客户端\DNF100\仓库\S9A1\Server\src` 提取。

- 提取时间：2026-11-07
- 文件数：**54 个 .cs**
- 总行数：**7,213 行**
- 体积：**408 KB**

> ⚠️ 这是**源码切片**，不是可独立编译的工程。这些文件依赖仓库里的 `Serve100.Protocol`、
> `Serv100.Infrastructure` 其余部分（PVF 读取、账号快照、资产存储等）。
> 要编译请回原仓库，不要把这个目录当项目。

---

## 一、分层结构

```
冒险团源码/
├─ Serve100.Host/              协议入口 + 包体构造（谁收包、回什么字节）
├─ Serve100.Game/              纯数据模型 + 规则（无 IO，可单测）
└─ Serve100.Infrastructure/
   ├─ Resources/               PVF 配置解析（把 etc/ 下的文本变成强类型目录）
   └─ Storage/                 SQLite 持久化（表结构 + 读写）
```

数据流：

```
客户端 opcode
   → Host/LocalAdventureGroupModule.cs     路由分发
   → Game/LocalAdventureGroupRules.cs      规则校验
   → Infrastructure/Storage/*.cs           读写 SQLite
   → Host/LocalAdventureGroupPackets.cs    组包回发
              Host/LocalAradPackets.cs
```

---

## 二、文件清单

### Serve100.Host（6 个 / 3,920 行）

| 文件 | 行数 | 职责 |
|---|---:|---|
| `LocalAdventureGroupModule.cs` | 2643 | **协议总入口**。所有冒险团/阿拉德 opcode 的分发、业务逻辑、错误码 |
| `LocalAradPackets.cs` | 639 | 阿拉德包体：1880 / 1882 / 1883 / 1878 / 1879 / 1969 / 1970 / 1881 |
| `LocalAdventureGroupPackets.cs` | 450 | 冒险团包体：1331 主页 / 1337 / 1493 / 钱包区 |
| `LocalAradConquestRewards.cs` | 162 | 讨伐战（1835）奖励结算 |
| `LocalAdventureProjection.cs` | 23 | 打开面板时的全量推送编排 |
| `LocalAdventureGroupReply.cs` | 3 | 应答封装（几乎为空壳） |

### Serve100.Game（24 个 / 337 行）

状态与规则，全部是无副作用的小类型：

| 文件 | 职责 |
|---|---|
| `LocalAdventureGroupState.cs` | 冒险团主状态（等级/经验/点数） |
| `LocalAdventureGroupRules.cs` | 经验、等级、点数规则 |
| `LocalAradState.cs` | 阿拉德持久化状态（佣兵/讨伐/收藏） |
| `LocalAdventureShop.cs` / `LocalAdventureShopOffer.cs` / `LocalAdventureShopDebit.cs` | 商店与扣点 |
| `LocalAdventureCapsules.cs` / `LocalAdventureCapsuleRules.cs` / `LocalAdventureCapsuleGrant.cs` | 成长胶囊（1802） |
| `LocalAdventureChallenge.cs` | 挑战（1723） |
| `LocalAdventureCollectionItem.cs` | 收集（1015/1016/1017） |
| `LocalAdventureRepresentative.cs` | 代表角色 |
| `LocalWeeklyEliteGroup.cs` | 周常精锐编队 |
| `LocalAradMercenary.cs` | 佣兵 |
| `IAdventure*Catalog.cs` / `ILocalAdventureGroup*.cs` | 目录/存储接口 |
| 其余 `LocalAdventure*` | 命令/结果/购买计数等 DTO |

### Serve100.Infrastructure/Resources（21 个 / 2,277 行）

PVF 配置解析：

| 文件 | 行数 | 对应 PVF |
|---|---:|---|
| `LocalPvfAradConquestCatalog.cs` | 461 | `etc/adventurersystem/adventurerexpeditionsystem.etc`（讨伐区域/阶段/奖励） |
| `LocalPvfAradMercenaryCatalog.cs` | 339 | `etc/adventurersystem/aradadvinfo.evt`（佣兵/每日硬币） |
| `LocalPvfAdventureCollectionCatalog.cs` | 278 | `[expert list]`（收集 15 组，job9/job10 同为 group 14） |
| `LocalPvfAdventureChallengeConditionCatalog.cs` | 203 | `[quest clear]` 条件 |
| `LocalPvfAdventureShopCatalog.cs` | 187 | 冒险硬币商店 |
| `LocalPvfAdventure2018Catalog.cs` | 179 | `adventurersystem2018.etc` 主配置 |
| `LocalPvfAradAreaCatalog.cs` | 157 | 讨伐区域 |
| `LocalPvfWeeklyEliteCatalog.cs` | 148 | 周常精锐 |
| `LocalPvfAdventureGroupCatalog.cs` | 72 | 冒险团等级 |
| `LocalPvfAdventureChallengeCatalog.cs` | 48 | 挑战列表 |
| 其余 `LocalArad*.cs` / `I*Catalog.cs` | — | 目录条目类型与接口 |

### Serve100.Infrastructure/Storage（3 个 / 821 行）

| 文件 | 行数 | 职责 |
|---|---:|---|
| `SqliteStateStore.AdventureGroup.cs` | 533 | 冒险团表读写（含 `local_adventure_points` / `local_adventure_purchases`） |
| `SqliteStateStore.Arad.cs` | 222 | 阿拉德表读写（`local_arad_state` / `local_weekly_elite`） |
| `SqliteSchemaMigrations.AdventureGroup.cs` | 66 | 建表与迁移（v30 加的 premium 84 白名单） |

---

## 三、opcode 路由表

### 冒险团

| opcode | 常量 | 用途 |
|---:|---|---|
| 1395 | `ProfileOpcode` | 打开冒险团面板（触发 1331 全量推送） |
| 1406 | `ShopOpcode` | 商店购买 |
| 1491 | `CapsuleOpcode` | 成长胶囊 |
| 1723 | `ChallengeOpcode` | 挑战列表/领取 |
| 1468 | `RegisterQueryOpcode` | 登记候选（52 字节行） |
| 1469 | `RegisterCommitOpcode` | 登记提交 / 取消 |
| 1015 | `CollectionQueryOpcode` | 角色收集盒 |
| 1016 | `CollectionPlaceOpcode` | 物品放入收集 |
| 1017 | `CollectionTakeOpcode` | 物品取出收集 |
| 781 / 782 / 783 | `WeeklyEliteOpcode 1~3` | 周常精锐 |
| 1718 | `WeeklyEliteOpcode4` | 精锐编队 |
| 1810 | `WeeklyEliteOpcode5` | 精锐角色演员包 |
| 1430 / 1436 / 1363 | 昵称 | 提交 / 检查 / 通知 |
| 433 | `SeriaBuffOpcode` | 赛丽亚祝福 |

### 阿拉德（远征 / 讨伐）

| opcode | 用途 |
|---:|---|
| 1794 | 阿拉德主页 |
| 1795 / 1799 | 阿拉德子页面 |
| 1800 | 打开阿拉德（触发全量推送） |
| 1801 | 招募佣兵 |
| 1802 | 使用成长胶囊 |
| 1805 | 每日硬币领取 |
| 1833 / 1834 / 1835 | 讨伐战 派出 / 撤回 / 领取 |
| 1836 | 领取熟练度等级奖励 |
| 1762 / 1763 | 精锐挑战列表 |

### 下行推送

| opcode | 内容 |
|---:|---|
| 1331 | 冒险团主页全量（7559 字节，`WalletOffset = 5296`） |
| 1337 | 冒险团子页 |
| 1493 | 胶囊状态 |
| 1880 / 1882 | 阿拉德单位列表（条目 69 字节） |
| 1881 | 属性块（`20 + 区域数×15`） |
| 1883 | 招募快照 |
| 1969 / 1970 | 讨伐详情（定长 8020）/ 周次数 |
| 1878 / 1879 | 能力点 / 预设 |

---

## 四、改这些代码前必须知道的坑

1. **1881 属性块必须 `20 + 区域数×15` 字节**
   每区 = `u32 区域 + u32 进度0 + u32 进度1 + byte[3] 属性`。少一字节商业服直接抛异常。

2. **1331 钱包偏移是 5296，不是 5272**
   客户端读的位置比服务端原写法往后 24 字节（3 个 long）。现在由
   `runtime/wallet-offset.txt` 运行时读取，改这个文件就能调，不用重启。

3. **`ImmutableArray<byte>` 不能用 `!=` 比内容**
   `LocalAssetsRules.SameAccountFacts` 必须把 `QuickchatBank0/1`、`Hotkeys` 在
   `with { }` 里对齐，否则 record 比的是底层数组引用，租约校验永远失败。

4. **商店 shopId=3 是冒险硬币商店**
   - 允许 `shopId <= 3`（原本只允许 0/1，硬币商店必被拒）
   - 扣点列要映射成 `points0`（`shop==3 ? 0 : shop`）
   - `limit == 0` 表示**不限次数**，不能当成上限 0

5. **`[total usable count]` 上限是 255**
   PVF 里写 1000 会让整个条目解析抛异常（表现为"点了没反应"）。

6. **`dotnet watch` 热重载只对 `Serve100.Host` 的方法体有效**
   `Serve100.Game` / `Serve100.Infrastructure` 的改动、`async` 方法、`const`、加字段
   都必须重启。

---

## 五、原始路径

```
D:\BaiduNetdiskDownload\DNF100客户端\DNF100\仓库\S9A1\Server\src\
├─ Serve100.Host\LocalAdventureGroupModule.cs      ... 等 6 个
├─ Serve100.Game\LocalAdventure*.cs                ... 等 24 个
└─ Serve100.Infrastructure\
   ├─ Resources\LocalPvf[Arad|Adventure]*.cs       ... 等 21 个
   └─ Storage\Sqlite*.{AdventureGroup|Arad}.cs     ... 3 个
```
