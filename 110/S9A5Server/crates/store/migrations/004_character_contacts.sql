-- 好友与屏蔽各自单向。重新添加好友时分配新记录号，旧删除请求不能命中新记录。
CREATE TABLE character_friends(
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    owner INTEGER NOT NULL REFERENCES characters(id) ON DELETE CASCADE,
    target INTEGER NOT NULL REFERENCES characters(id) ON DELETE CASCADE,
    CHECK(owner <> target),
    UNIQUE(owner, target)
);
CREATE INDEX character_friends_target ON character_friends(target);

CREATE TABLE character_blocks(
    owner INTEGER NOT NULL REFERENCES characters(id) ON DELETE CASCADE,
    target INTEGER NOT NULL REFERENCES characters(id) ON DELETE CASCADE,
    CHECK(owner <> target),
    PRIMARY KEY(owner, target)
);
CREATE INDEX character_blocks_target ON character_blocks(target);

PRAGMA user_version = 4;
