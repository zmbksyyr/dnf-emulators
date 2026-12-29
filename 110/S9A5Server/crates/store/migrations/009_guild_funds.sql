-- 原额金币暂存和逐次退回共用一个来源空间。历史单据须在离会、解散和结清删角后保留。
CREATE TABLE guild_gold_escrow(
    id INTEGER PRIMARY KEY,
    source TEXT NOT NULL UNIQUE CHECK(length(trim(source)) > 0),
    guild_id INTEGER NOT NULL CHECK(guild_id BETWEEN 1 AND 4294967295),
    character_id INTEGER NOT NULL CHECK(character_id BETWEEN 1 AND 65535),
    roster_revision INTEGER CHECK(roster_revision > 0),
    asset_revision INTEGER NOT NULL CHECK(asset_revision >= 0),
    amount INTEGER NOT NULL CHECK(amount BETWEEN 1 AND 4294967295),
    original TEXT REFERENCES guild_gold_escrow(source),
    remaining INTEGER NOT NULL CHECK(remaining BETWEEN 0 AND amount),
    -- 转为个人待退时的残额。后续退回只减 remaining，不再变动公会账。
    detached INTEGER NOT NULL DEFAULT 0 CHECK(detached BETWEEN 0 AND amount),
    CHECK(detached=0 OR remaining<=detached),
    CHECK((original IS NULL AND roster_revision IS NOT NULL)
       OR (original IS NOT NULL AND original<>source AND remaining=0 AND detached=0))
) STRICT;
CREATE INDEX guild_gold_ledger ON guild_gold_escrow(guild_id,id) WHERE roster_revision IS NOT NULL;
CREATE INDEX guild_gold_pending ON guild_gold_escrow(character_id,guild_id) WHERE remaining>0;

PRAGMA user_version = 9;
