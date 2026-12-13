---
name: offline-maintenance
description: 离线修改角色、修复存档或恢复 SQLite 数据库。用户要求改角色数据、修档、回滚数据库时使用。
---

# 离线维护

1. 先读 [离线维护与审计合同](../../Docs/OfflineMaintenance.md) 与 [Storage](../../Docs/Modules/Storage.md)。
2. 确认服务端已停止并取得排他锁；本地库默认 `Server/runtime/data/next-local.db`。
3. 写前做一致备份，记录路径与哈希。
4. 单次事务内完成修改，事务后实际回读并输出 result；提交不明时按文档恢复流程处理，不重复执行写入。
5. 资产相关改动遵守 [资产接入约束](../../Docs/AssetRules.md)，审计与业务写入同一事务提交。
6. 不输出解码配置内容，不把玩家库加入 Git。
