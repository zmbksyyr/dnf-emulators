# S9A1 全服差异普查 · 2026-12-23

**后续[五域深查](五域深查/README.md)已复现两项异常。** 装备栏满时自动翻牌会取消会话，公会入会失败的记录可能在下一次成功提交时一同保存。详见[复现步骤](五域深查/13-边界复现.tsv)和[47 项行为](五域深查/11-五域深查.tsv)。下方保留初筛范围和编号。

从 [24 项施工清单](00-施工清单.tsv) 选具体动作，按系统编码在 [137 组系统清单](01-系统清单.tsv) 查代码、测试和远端分支。W 表是本轮人工复核的重点，未入选的需求保留在原表。**没有把代码命中率换算为完成率。**

## 优先复核

| 事项 | 本轮结论 | 最小验收动作 |
|---|---|---|
| W01–02 称号 | [主线处理器](../../Server/src/Serve100.Host/LocalNativeGapModule.cs#L164)对完整 C409 固定回错误 7。[抓包记录](../抓包核对-20261222.md#L24)显示，成品服对进行中任务可成功推进。远端 `7563d709` 的 N358 用于迁移角色分类展示。 | 同一任务分别做有效上报、重复上报和重登。将 N345 初始列表、进度写回和 N358 展示分开比。 |
| W03 冒险团 | [当前路由](../../Server/src/Serve100.Host/LocalAdventureModule.cs#L11)已有命名等处理。[上次交接](../冒险团零碎与积分商城-对照与实现-20261222.md#L71)列出未覆盖的讨伐、胶囊和佣兵等级奖。 | 普通冒险与讨伐分别跑启动、换角、到期、领奖、再开，核实同账号下只发一次。 |
| W04、09 公会 | [游戏内服务](../../Server/src/Serve100.Host/Program.cs#L330)走 [guilds.json](../../Server/src/Serve100.Infrastructure/Storage/LocalGuildFileStore.cs#L13)，[GM 接口](../../Server/src/Serve100.Host/GmNativeGlobal.Guild.cs#L79)查询原生表并明确标记 `gameplayApplied=false`。分库存储本身不足以认定同步有缺陷。 | 先核对 G08 保存失败后的内存名单、索引和磁盘文件，再分别核对建会、审批、退会和重登。 |
| W05 史诗图鉴 | [装备损毁](../../Server/src/Serve100.Infrastructure/Resources/LocalEquipmentCraftCatalog.Destruction.cs#L140)对要求专用碎片钱包的路径有显式限制。其他分解、掉落和兑换路径需单独查。 | 每个来源各入账一次，检查账号图鉴、背包、换角、制作与失败回滚。 |
| W06 次数与周绑定 | 历史 28、58 指向的文件已在 `ee1aaa5e` 删除，重置逻辑现在经 [GmWebNative](../../Server/src/Serve100.Host/GmWebNative.cs#L182) 调用 [PlanQuotaReset](../../Server/src/Serve100.Host/GmWebQuotas.cs#L22)。 | 分开比较入场、掉落、翻牌、周绑定及重置后回执。 |
| W10–16 专用玩法 | 婚姻与婚房、修炼道场、帝国竞技场等仍需查玩家入口。普通图的[排除条件](../../Server/src/Serve100.Infrastructure/Resources/LocalDungeonCatalog.Discovered.cs#L42)命中公会、永恒大陆、代号希望等标签。 | 通过专用频道或 NPC 先证实实际准入，再测奖励和退出。管理命令、剧情图和资源标签不能证明完整玩法。 |

## 统计口径

- **代码**。本地 `main` 与最近拉取的 Gitee `upstream/main` 同为 `5f40a051`。扫描包含当时工作区的启动器、客户端增强、希洛克协议及对应测试改动。共查 1,032 个服务端源文件、691 个测试源文件和 115 个配套 C# 文件。未改动现有工作区内容，未合并功能分支。
- **系统**。沿用[旧索引](../典藏版全系统清单-20261222/49-系统工作清单.tsv)的 133 组，增加 X01 婚姻婚房、X02 修炼道场、X03 客户端呈现、X04 帝国竞技场。77 组能定位到主机组装相关代码，28 组有服务端候选文件，2 组仅有管理或配套文件，9 组仅有异名线索，21 组需要另查入口。一个系统含多种行为。测试跟踪和需求归属可跨组。
- **成品服**。依据本机 `service100/CHANGELOG-SUMMARY.md` 第 2 至 4 章手工拆分合并 [182 条行为与边界](02-成品服行为.tsv)，其中服务端 106、跨端 44、客户端 9、工具 16、版本边界 7。行号追溯到该版说明。说明描述的行为仍需实测。公开单机版未包含的联机拍卖、跨机匹配、全副本机器人另列目标。
- **旧需求**。[221 条补充需求](../成品服逐项核对-20261220.md#L39)按首查侧分为服务端 88、跨端 96、客户端 29、工具 8。原首批需求与存档专项另见[原表](../成品服逐项核对-20261220.md#L16)。自 `83c467bb` 后，169 条引用的至少一个文件发生变化，含 92 条原标“未见入口”、64 条原标“部分实现”。48 条与远端差异同文件。改动可能发生在同文件的其他功能上。
- **存储**。[121 张原生表](05-原生表.tsv)中 9 张有 state_json 列，另有 18 张公会表和 8 张婚姻表。按生产代码表名字面引用分级，9 张有业务写入、4 张有业务查询、82 张仅命中管理或同步迁移相关位置、26 张未找到直接引用。通用存档同步、动态 SQL、独立文件与内存也可能承担业务。未读取玩家存档，未推断 JSON 默认值。
- **边界**。这是一次针对当前代码的静态扫描加定向验证。旧 PVF 任务拒绝统计、道具全量解析、运行时派发表、1.20 实机和多人联机全流程尚未重新验证。首查侧用于安排排查顺序，跨端事项仍需双方举证。

## 防止重复开发

| 范围 | 复核结果 |
|---|---|
| `upstream/integrate/semi-raids-exile-tickets` | `7563d709` 相对共同基线有 81 个服务端及测试文件变化。先查愿望单、称号簿、装备扣晶、畅玩增益、账号改名、修理与邮件。 |
| `upstream/fix/concurrent-save-latency` | `69a6258c` 有 36 个服务端与测试文件变化，23 个与主线内容一致，其余 13 个双方都改过。主线已有写队列，保留主线连接池互斥逻辑。 |
| 未央、遗忘之地、每周任务 | [未央专用处理器](../../Server/src/Serve100.Host/LocalWeiyangModule.cs#L25)在委托战斗开启时先于兜底注册。[遗忘之地](../典藏版全系统清单-20261222/遗忘之地接入.md#L17)已有后续实现和回环记录。每周任务已接入且本轮 8 项通过。三处优先复验边界。 |

## 使用与复查

1. [00 施工清单](00-施工清单.tsv)按证据和下一步动作排序。[01 系统清单](01-系统清单.tsv)关联成品编号 R、历史原编号、表名和代码。源码位置相对仓库根目录，主机组装行号对应 [Program.GameplayRoutes](../../Server/src/Serve100.Host/Program.cs#L482)。
2. 需要补证时查 [02 行为](02-成品服行为.tsv)、[03 人工分流](03-历史分流.tsv)、[04 历史文件回查](04-历史链接回查.tsv)。同一操作在两份来源都出现时共用一次证据，不能将两列相加统计缺口。
3. 开工前按文件查 [06 远端核重](06-远端核重.tsv)、[07 异名回查](07-异名回查.tsv)和 [09 源码索引](09-源码索引.tsv)。文件前缀、去除 Local/SqliteStateStore 前缀后的名字、模块名和类型名仅作导航。多文件 partial 类、动态分派、共享入口可能漏配，资源排除列表也会命中。
4. [10 测试组目录](10-测试组目录.tsv)带本机 PVF 入口枚举 359 组、2,576 项。不指定外部资源目录时枚举 2,561 项。Release 构建 0 警告、0 错误，实际执行 [15 项定向测试](08-定向结果.tsv)，15 项通过，235 条断言。首次省略资源目录时 1 项找不到 PVF，显式指定后同批通过。未执行全量回归。
5. 验收以玩家操作为单位。记录版本、开关、前置、唯一触发、受影响账号和角色、即时响应、延迟通知、资产及回执差额、重试和重登。无存储动作比较收件人和顺序。跨日、跨周或离线计时单独验。缺少客户端可见结果时保留待实机状态。

### 重跑静态索引

在 S9A1 根目录用 PowerShell 执行。脚本需要 Python 3.10+、Git 及本仓库的历史提交。它仅读取当前工作树和已获取的远端引用。会更新 01、04–07、09 和可选的 10。人工清单与结果按本次基线保留，新结论须据实更新。

```powershell
git fetch upstream --no-tags
git rev-list --left-right --count HEAD...upstream/main
dotnet build Server/tests/Serve100.Tests -c Release --no-restore
& Server/artifacts/bin/Serve100.Tests/release/Serve100.Tests.exe --root Server --suite full --evidence-root Server/Data/Pvf --list | Set-Content -Encoding utf8 Server/artifacts/fullscope-tests.txt
py -X utf8 Tool/FullScope/scan.py Server/artifacts/fullscope-tests.txt
```

复现本轮定向抽查可用下列命令。

```powershell
& Server/artifacts/bin/Serve100.Tests/release/Serve100.Tests.exe --root Server --suite full --evidence-root Server/Data/Pvf --group StoreWriteQueueTests --group LocalGuildLifecycleTests --group BattlePassGameplayEventTests --group WeeklyMissionTests --case 'StoreWriteQueueTests::' --case 'Guild creation resets' --case 'Guild direct admission' --case 'Battle Pass gameplay facts count real repair' --case 'Battle Pass gold card progress commits' --case 'WeeklyMissionTests::'
```
