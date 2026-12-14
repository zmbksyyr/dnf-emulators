# 成品服抓包对照表（OracleCapture）

本目录是 **成品服（DNF100CN 1.20）抓包结果 × 115 功能全集** 的协作编辑表，供多人/多 agent 用 Git 共同维护。

> 多智能体功能总账与分片协作看板在 [Scan/README.md](../../../Scan/README.md)；本目录保存抓包证据/对照表，功能状态以 `Scan/feature-ledger-2026-12-15.csv` 为准。

- `Docs/Protocols/Registry.json`：**已实现路由**的协议登记，由协议实现维护。
- 本目录：**抓包证据、候选映射与待补决策**，不代表已经实现，也不替代 Registry。写进代码的结论仍按 `AGENTS.md` 归位到 `Docs/Protocol.md` 或对应 `Docs/Protocols/*.md`。

## 文件

| 文件 | 内容 |
|---|---|
| `features.csv` | 以 115 功能类文件为单位：分类、建议优先级、115 opcode、100 同号候选、本轮抓包命中情况 |
| `opcodes.csv` | 以 100 成品服有应答 opcode 为单位：旧应答总表结果、同号 115 候选、本轮抓包结果、人工确认字段 |
| `115-handlers.csv` | 115 的 `IGameMessageHandler` 清单：处理器类、Category、OpCode、对应的协议功能、源码文件 |
| `s9a1-routes.csv` | S9A1 当前构建的 RouteRegistry 快照（所有注册路由，含少量 EvidenceOnly） |
| `golden-p0.csv` | 进城 P0 通知的成品服黄金样本摘要（0/2 Mode0/1/2、0/14、0/19、0/108、0/1734）：长度、正文 SHA256、hex 前缀；完整原始包在仓库外 |

电子表格软件（Excel/WPS）可以直接打开 CSV。文件使用 UTF-8 BOM。

## 字段与编辑规则

### features.csv

**自动生成列（不要手改）**

`feature`、`category`、`priority_suggestion`、`source_115_file`、`opcodes_115`、`opcode_count_115`、`same_number_100_ops`、`oracle_answer_count`、`handler_opcodes_115`、`handler_classes_115`、`handler_same_number_100_ops`、`captured_candidate_ops`、`captured_reply_ops`、`fixture_level_changed_ops`、`s9a1_status_summary`、`generated_status`

**人工编辑列（只改这些）**

| 字段 | 含义 |
|---|---|
| `confirmed_100_ops` | 已用样本确认的 100 opcode；多个用 `;` 分隔 |
| `decision` | `TODO` / `FILL` / `SKIP` / `DEFER` |
| `owner` | 当前认领人/agent；未认领留空 |
| `fixture_state` | 需要的状态构造（等级、道具、副本、活动、账号数等） |
| `notes` | 证据引用、疑点、结论 |
| `updated` | `YYYY-MM-DD` |

### opcodes.csv

**自动生成列（不要手改）**

`op`、`answer_code`、`answer_len`、`answer_sources`、`matched_115`、`matched_115_handler`、`capture_variant`、`capture_reply_count`、`capture_direct_reply`、`capture_resp_flag`、`capture_resp_code`、`capture_resp_len`、`capture_resp_hex_prefix`、`fixture_maxlevel_direct_reply`、`fixture_maxlevel_resp_code`、`fixture_maxlevel_resp_len`、`fixture_level_changed`、`s9a1_status`、`s9a1_route`、`s9a1_implementation`、`s9a1_contract`

`matched_115` 来自 115 协议类里的 `const ushort` 同号匹配，可能混入回包码/错误码；`matched_115_handler` 来自 115 的 `IGameMessageHandler.OpCode`（C2S 处理器），是**优先参考**的候选。功能表的 `handler_opcodes_115` 按处理器类匹配回功能名（同义/词序不同的可能没对上）。

`s9a1_status` 取值优先级：`Registry.json` 中有该 Game/C2S/class1 路由时取其 `Status`；否则若在 `s9a1-routes.csv` 注册路由中则为 `ROUTE_REGISTERED`；否则为 `NO_ROUTE`。`s9a1_route` 单独记录 `REGISTERED` / `NO_ROUTE`。`ROUTE_REGISTERED` 可能包含少量 EvidenceOnly 路由，Registry 的显式状态优先。当前快照（2026-12-15）：156 个 Game/C2S/class1 注册路由，383 个应答 op 命中 111 个。

`capture_resp_code` 沿用旧 `answers.json` 中本地扫描的约定：**跳过回包体首字节标志，取 hex 的第 2、3 字节（hx[2:6]）**；例如 `00 13 00` 记为 `0x1300`，`01 00 00` 记为 `0x0000`。完整回包以 `capture_resp_hex_prefix` 和仓库外原始帧为准。

`answer_code` 是历史合并表（ported-sweep + 多次扫描）的结果，不同来源可能使用不同字节序/字段位置，**不能逐项与 `capture_resp_code` 直接比较**；本轮统一抓包结果看 `capture_*` / `fixture_*` 列。

**人工编辑列（只改这些）**

| 字段 | 含义 |
|---|---|
| `confirmed_115_feature` | 已确认对应的 115 功能；多个用 `;` 分隔 |
| `owner` | 当前认领人/agent |
| `notes` | 证据、差异、失败说明 |
| `updated` | `YYYY-MM-DD` |

## 协作流程

1. 领取任务：先看 `features.csv` 的 `owner`，把要做的功能填上自己，`decision` 标 `FILL`；提交一次小改动。
2. 只改自己认领的行；不要整表重写。同一行需要改多个字段时一次提交。
3. 每次提交前：
   ```powershell
   git fetch origin
   git pull --rebase origin main
   git add Docs/Protocols/OracleCapture/features.csv Docs/Protocols/OracleCapture/opcodes.csv
   git commit -m "[协议] 更新成品服抓包对照表：<模块/功能>"
   git push origin main
   ```
   远端推送需要仓库维护者明确授权（见 `AGENTS.md`）；无权限时先本地提交，或开分支交 PR。
4. 同一功能多人改时，冲突只解决自己行的人工列，不要用整表覆盖。也可按分支协作：`capture/<owner>/<topic>`。
5. 自动生成列刷新：由仓库外本机工作区的生成脚本完成，按 `feature` / `op` 为主键 **保留人工列**。重跑前确认脚本不会把人工列清空。

## 边界

- **不要提交**：原始抓包（`.jsonl`/`.dcap`/`.bin`）、玩家数据库、导出镜像、日志、密钥、本机配置。它们留在仓库外；本表只留结果、短 hex 前缀与证据说明。
- 115 与 100 版本不同，`same_number_100_ops` / `matched_115` 只是**同号候选**，未确认前不得当作事实。
- 当前抓包是基础存档（等级 1/3/1），0x1300 等是门禁回包；成功路径需先用 fixture 改状态再抓。

## 抓包记录

- **2026-12-15 基础存档**：扫 125 个待抓 op，95 个有同号直答，11 个结果码为 0x0000；原始文件在仓库外。
- **2026-12-15 满级 fixture（native_progress.level=100）**：同一批 125 op，结果码 0x0000 仍是 11 个；只有 op305/306 从 0x0700 变为 0x1600/0x1400；14 个 0x1300 全部未变。期间 0/2 Mode0 的等级字节从 13 变为 100、0/19 从 336B 变 392B，证明 fixture 生效。结论：**0x1300 不是等级门禁**，需要用道具/阶段/状态继续定位。
- **2026-12-15 全量 383 op 自动扫描**：380 个同号直答，3 个无直答（67、140、507）；37 个结果码为 0x0000，其中 17 个响应首字节为 `01`（按 Scan 规则才可作为成功候选）。原始文件在仓库外。
- **2026-12-15 满级 fixture 全量 383 op**：380 个同号直答；首字节 `01` 且结果码 `0x0000` 的成功候选仍是同样 17 个，未新增；仅 op305/306 的响应码从 `0x0700` 变为 `0x1600/0x1400`。等级不是这批剩余门禁的主因。
