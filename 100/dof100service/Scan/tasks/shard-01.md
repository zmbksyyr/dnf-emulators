# 检测任务 shard-01

- 负责人：`agent-01`（领取后改为实际小组/agent 名）
- 任务文件：`shards/shard-01.csv`
- 行数：97；权重：534
- 分类：Other=71, Catalog=10, Module=8, Packet=3, Handler=2, Resource=2, Service=1

## 优先检查

- `abaddon`
- `avatardisassembly`
- `crystalcontract`
- `equipmentdurability`
- `inventoryacquisition`
- `playermail`
- `sevenbuff`
- `videocommunication`
- `channelconnection`
- `mailbox`

## 认领与提交

1. 在 `assignments.json` 把本 shard 的 `owner` 改为实际名称、`claim_status` 改为 `已领取`，提交一次小 commit。
2. 只修改本 shard 的 CSV；不要改 `feature-ledger-2026-12-15.csv` 或其他 shard。
3. 每次检查后填写 `检查结果`（通过/缺/新增/不适用）、`当前状态`、`已抓成功opcode`、`证据`、`备注`。
4. 发现总账没有的功能，写入 `new-features-inbox.csv`，不要直接插入总账。
5. 完成后 push 自己的分支并开 PR 到 `scan/coordination-2026-12-15`，由集成者合并回总账。
