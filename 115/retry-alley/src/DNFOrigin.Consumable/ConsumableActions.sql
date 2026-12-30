-- DNFOrigin.Consumable —— [waste] action type 的独立状态库（不并入主库，不动主库结构）
--
-- 用途：装下 12 个「有服务端状态但主库没有列」的消耗品效果：
--   mileage / fatigue(可选：宿主已有 Cn115Fatigue 时用端口直连，不落这张表) / pass_exp /
--   dungeon（副本特殊奖励次数、次元副本次数）/ raid_week / legion / storm /
--   monster_collection（图鉴碎片，走 action_counter 而不是 action_unlock，因为它是可累加数）/ story_book
--
-- 三张表就够了：
--   action_counter —— 可累加/可清零的计数。key/key2 是 action type 语义决定的复合键：
--                       [add dungeon special reward count] key=副本 id, key2=0
--                       [add raid weekly count]             key=raid id, key2=0
--                       [legion enter count] 3 参            key=军团 id, key2=类别
--                       [add monster collection piece]      key=图鉴条目 id, key2=0, value=碎片数
--   action_unlock  —— 单调集合（[story book]）：解锁一次，重复使用不再变化
--   action_ledger  —— 幂等 + 审计：同一个 idempotencyKey 只能落一次写
--
-- 账号维度（[add mileage] / [battle pass exp up]）用 character_id = 0 表示，account_id 照常写。
-- 时间一律 Unix 秒（与 1.0.3 的 nowSeconds 一致）。

PRAGMA journal_mode = WAL;
PRAGMA foreign_keys = ON;

CREATE TABLE IF NOT EXISTS action_counter (
    counter      TEXT    NOT NULL,
    account_id   INTEGER NOT NULL,
    character_id INTEGER NOT NULL,
    key          INTEGER NOT NULL DEFAULT 0,
    key2         INTEGER NOT NULL DEFAULT 0,
    value        INTEGER NOT NULL DEFAULT 0,
    updated_at   INTEGER NOT NULL,
    PRIMARY KEY (counter, character_id, key, key2)
);

CREATE INDEX IF NOT EXISTS ix_action_counter_account
    ON action_counter (counter, account_id);

CREATE TABLE IF NOT EXISTS action_unlock (
    counter     TEXT    NOT NULL,
    account_id  INTEGER NOT NULL,
    character_id INTEGER NOT NULL,
    item_id     INTEGER NOT NULL,
    unlocked_at INTEGER NOT NULL,
    PRIMARY KEY (counter, character_id, item_id)
);

CREATE TABLE IF NOT EXISTS action_ledger (
    idempotency_key TEXT    PRIMARY KEY,
    counter         TEXT    NOT NULL,
    account_id      INTEGER NOT NULL,
    character_id    INTEGER NOT NULL,
    key             INTEGER NOT NULL DEFAULT 0,
    key2            INTEGER NOT NULL DEFAULT 0,
    delta           INTEGER NOT NULL DEFAULT 0,
    value_after     INTEGER NOT NULL DEFAULT 0,
    applied_at      INTEGER NOT NULL
);

-- 计数累加 + 幂等：先查 ledger，再 upsert 计数，同一事务内写 ledger。
-- 参数：@key(@idempotency_key) @counter @account @character @k @k2 @delta @now
--
-- BEGIN IMMEDIATE;
-- SELECT value_after FROM action_ledger WHERE idempotency_key = @id;
-- INSERT INTO action_counter (counter, account_id, character_id, key, key2, value, updated_at)
--      VALUES (@counter, @account, @character, @k, @k2, @delta, @now)
--      ON CONFLICT (counter, character_id, key, key2)
--      DO UPDATE SET value = value + excluded.value, updated_at = excluded.updated_at;
-- SELECT value FROM action_counter WHERE counter = @counter AND character_id = @character
--        AND key = @k AND key2 = @k2;
-- INSERT INTO action_ledger (idempotency_key, counter, account_id, character_id, key, key2, delta, value_after, applied_at)
--      VALUES (@id, @counter, @account, @character, @k, @k2, @delta, <上一步的 value>, @now);
-- COMMIT;
--
-- 清零（@k = 0 表示该 counter 下该角色所有键）：
-- BEGIN IMMEDIATE;
-- UPDATE action_counter SET value = 0, updated_at = @now
--   WHERE counter = @counter AND character_id = @character AND (@k = 0 OR key = @k);
-- COMMIT;
