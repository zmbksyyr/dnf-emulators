# 成品服功能检测协作看板（Gitee 同步）

本目录是**扫描协调分支** `scan/coordination-2026-12-15` 的共享工作区，用于把多版本 DNF 源码中统计出的功能逐个分配到多个智能体/小组，检查成品服实现、补抓协议样本、标记缺项和新增功能。

它不是正式行为文档，也不进入 `main` 的模块文档体系；正式行为仍以 `Docs/` 和各模块源码为准。**原始抓包、玩家库、dump、密钥、本机配置、客户端二进制不得提交到 Git**，只提交检测计划、状态、功能清单和脱敏结论。

> 本分支同时附带可运行的被动抓包工作包：`Scan/passive/`（含 `loopback_sniff.py`、`capdec`/`capjson`/`probe100` 源码和 `prebuilt` 成品）。完整操作步骤见 `Scan/passive/README.md`，拉取后可直接开始「先开抓包、再开客户端」的真客户端被动抓包；原始抓包仍只留本地。

## 1. 远端与分支

- 远端：`https://gitee.com/nnlt/dof100service.git`
- 协调分支：`scan/coordination-2026-12-15`
- 基线：`origin/main` 的 `eeca5d7`
- 分工方式：**一个 shard 一个 owner**；各 owner 从协调分支拉自己的任务分支，完成后通过 PR/合并请求回到协调分支，由集成者合并进总账。不要直接向 `main` 推送。

## 2. 目录内容

| 文件 | 用途 |
|---|---|
| `feature-ledger-2026-12-15.csv` | 跨版本功能总账，781 个功能键；当前状态的唯一来源 |
| `shards/shard-XX.csv` | 按权重均衡分配后的 8 个互不重叠任务分片 |
| `tasks/shard-XX.md` | 每个分片的优先项和提交步骤 |
| `assignments.json` | 分片 owner、领取状态、权重、分类统计 |
| `new-features-inbox.csv` | 检测过程中发现的新功能暂存区 |
| `allocator.py` | 重新分片/均衡的脚本 |
| `integrate.py` | 把各 shard 的状态/备注/负责人回填到总账，并更新 assignments 的脚本 |
| `README.md` | 本文件 |

总账统计口径：把 S9A1、上游 S9A1、_bteam、移植包快照、refServer100、精灵之诗、115CN 的源码按文件名/类名归一化合并，并叠加成品服运行时模块名。自动归一化会把同名拆分文件合并，也可能把不同架构的同功能文件拆成“跨版本新增候选”，需要人工归并。

## 3. 已分配情况

当前 8 个 shard，每个 97 个待抓功能，权重均为 534，已覆盖全部 776 个 `待抓` 功能：

- 高优先级权重：`Module`/`Handler`/`Service`/`Store` 为主，`生产运行时命中=是` 和 `跨版本新增候选=是` 加权。
- 分布是“高分优先、贪心均衡”：每个 shard 都拿到相似数量的主功能入口，避免某个 agent 全是难点或全是低价值项。
- 已完成/已验证的 5 个功能（commerce、asset、quest、automaticrepair、entry）不进入分片，但仍保留在总账中。

## 4. 状态与字段约定

分片 CSV 中每个 agent 需要维护：

- `owner`：实际负责的小组/智能体名称
- `领取状态`：`待领取` → `已领取` → `进行中` → `已完成`
- `检查结果`：`通过` / `部分通过` / `缺-待补` / `新增-待归类` / `别名-待合并` / `静态核对` / `不适用`
- `当前状态`：与总账同步，建议使用：
  - `待抓`
  - `已有成功样本`
  - `已验证-无成功样本`
  - `缺-待补`
  - `新增-待归类`
  - `不适用`
- `已抓成功opcode`：如 `18, 22`；多个用逗号分隔
- `证据`：本地证据目录名；不要把原始抓包/数据库/dump 提交到 Git
- `备注`：前置状态、阻塞原因、GM/区域/任务条件、可复现步骤摘要

**成功样本判定**：不是“收到同 opcode 回包”就算通过；必须识别成功包（例如首字节 `01` 或模块协议的成功结构），错误码 `0x0002`、`0x0007` 等不算。请求内容长度必须由格式或真实客户端样本确认，不按最后一个非零字节猜。

## 5. Agent/小组工作流

### 5.1 拉取与认领

```powershell
git clone https://gitee.com/nnlt/dof100service.git
cd dof100service
git fetch origin
git switch -c scan/<group>-<date> origin/scan/coordination-2026-12-15
```

1. 打开 `Scan/assignments.json`，选择 `claim_status` 为 `待领取` 的 shard。
2. 将本 shard 的 `shards/shard-XX.csv` 的 `owner` 列改为实际名称、`领取状态` 改为 `已领取`。
3. 先提交一次认领小 commit，避免重复领取。**并行批次中不要直接改 `assignments.json`**，由集成者在合并后统一更新，避免同一文件冲突；单独认领且无并行冲突时除外。

### 5.2 检查与记录

1. 只编辑自己的 `Scan/shards/shard-XX.csv`；不要直接改总账或其他 shard。
2. 先从 `tasks/shard-XX.md` 的优先项开始；再按 `Module`/`Handler`/`Service` → `Other` → `Catalog`/`Packet` 顺序推进。第一轮可以只做静态分诊：用 `静态核对` 标记已看过来源/归属，用 `别名-待合并`/`不适用` 标记可归并或非功能项，用 `备注` 写依据；没有实际抓包不要填 `已有成功样本`。
3. 每个功能检查：
   - 源码版本：在 S9A1/上游/_bteam/移植包/refServer100/精灵之诗/115CN 是否存在
   - 成品服：运行时内存命中、实际协议/行为、GM/存档前置条件
   - 是否已有成功样本；没有则尝试抓包或标记阻塞原因
4. 发现总账没有的功能：并行批次先写入自己的 `Scan/reports/agent-XX-new-features.md`（或 `.csv`）；集成者汇总到 `Scan/new-features-inbox.csv`，确认后再加入总账并重新分片。单独工作时可直接写 inbox，但不要改总账。
5. 不提交原始抓包、`.sqlite3`、`.dmp`、日志、客户端二进制、密钥或本机配置；证据只留本地，在 `证据` 列填写证据目录名/摘要。

### 5.3 提交与同步

```powershell
git pull --rebase origin scan/coordination-2026-12-15
git add Scan/shards/shard-XX.csv Scan/reports/
git commit -m "[扫描] shard-XX 完成首轮检测"
git push -u origin scan/<group>-<date>
```

在 Gitee 开 PR/合并请求，目标分支为 `scan/coordination-2026-12-15`。PR 说明写清：
- 负责的 shard/功能范围
- 实际完成数、通过/缺项/新增数量
- 证据摘要（不贴原始抓包）
- 阻塞原因与待补项

没有写权限时，fork 仓库后提 PR，或把 `Scan/shards/shard-XX.csv` 交给集成者合并。

### 5.4 集成者（lead/integrator）

1. 合并 shard 结果，将状态回填到 `feature-ledger-2026-12-15.csv`。
2. 处理 `new-features-inbox.csv`：确认后追加到总账，设置 `跨版本新增候选`/`生产独有` 和初始 `当前状态=待抓`。
3. 更新 `assignments.json` 的 `owner`/`claim_status`（并行批次由集成者统一维护）。
4. 重新运行 `python Scan/allocator.py --shards 8` 生成下一轮分片（如需要；运行前确认已保留正在进行的 owner/领取状态，或先提交当前分支）。
5. 每次同步后更新 `assignments.json` 的 `generated_at` 并提交；不要把本机绝对路径写入共享文件。
6. 可用 `python Scan/integrate.py` 把各 shard 的 `当前状态`/`检查结果`/`负责人`/`领取状态`/`备注`/`证据` 回填总账；脚本不会覆盖总账已有成功样本为静态结果。回填后人工核对新增/别名项，再提交。

## 6. 当前优先检查项

总账里已经明确的优先项：

- `anton` / `antonraid`：成品服内存出现 `AntonRaid`，本地 S9A1 无 Anton 模块；需确认成品服是否支持 Anton 副本/相关协议。
- `commerce`/`quest`/`asset` 已有基础样本，但还要补不同物品、区域、失败分支和更多 opcode。
- 所有 S9A1 `*Module.cs` 中尚无成功样本的功能：avatar、dungeon、skills、pet、mail、battlepass、oculus、abandon 等。
- 跨版本候选中的真实新增功能：`auctionhouse`、`cashshop`、`shop`、`mailbox`、`skilltraining`、`repair`、`seal`、`combat` 等，需要人工区分“命名差异”还是“成品服新增”。

## 7. 约束

- 不修改 `main` 的正式源码/文档；本分支只用于扫描协调。
- 不结束其他小组实例，不使用玩家库做破坏性测试，不覆盖在线输出。
- 不提交任何原始抓包、dump、数据库、密钥或本机配置。
- 不把自动归一化结果当最终结论；跨版本同名/异名需人工确认并备注。
- 阶段结论必须区分：已证实（实际帧/运行行为）、源码参考、自动匹配、待验证。

## 8. 检测方法摘要

- **主通道：真实客户端 + 被动回环抓包**。真实客户端会生成合法的请求体、长度、补齐和加密；抓包只记录，不修改客户端，覆盖 UI 相关功能最完整。
- **确定性场景：relay 主动探针 + 源码构造请求**。对不需要 UI 的操作，用本地 S9A1/上游源码的 Protocol 代码和测试向量构造请求，经 relay 发给成品服；一个会话里连续执行多个 opcode，减少重复登录。
- **状态前置：GM/存档**。等级、任务、邮件、物品、金币、SP 等优先用 GM 控制台；GM 没有的字段再在账号离线、备份后直接改 SQLite 或运行内存状态。每次测试记录前置状态和可回滚点。
- **静态参考：多版本源码 + 运行时模块名**。源码判断“有没有/怎么实现”，运行时内存判断“成品服是否装载了同名模块/类”，协议抓包判断“实际收发是什么”。
- **成功判定**：解析成功包结构，不能只看 opcode 相同；错误码、空包、未实现回包单独记录。真实内容长度由协议规则或真实客户端样本确认，不用尾零推断。
- **证据边界**：原始帧、玩家库、dump、日志保存在各小组本地；进入 Git 的只有任务状态、脱敏摘要、功能键、opcode 号和本地证据目录名。
