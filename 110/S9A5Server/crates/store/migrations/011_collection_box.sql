-- 账号拥有的收集箱单件实物，独立于可由普通背包或金库操作访问的容器。
CREATE TABLE collection_box_accounts(
    account_id INTEGER PRIMARY KEY REFERENCES accounts(id),
    revision INTEGER NOT NULL CHECK(revision>0)
);

CREATE TABLE collection_box_items(
    account_id INTEGER NOT NULL REFERENCES collection_box_accounts(account_id),
    box_id INTEGER NOT NULL CHECK(box_id BETWEEN 1 AND 255),
    position INTEGER NOT NULL CHECK(position BETWEEN 0 AND 65535),
    template INTEGER NOT NULL CHECK(template BETWEEN 1 AND 4294967295),
    deposited_by INTEGER NOT NULL CHECK(deposited_by BETWEEN 1 AND 65535),
    origin_character INTEGER NOT NULL CHECK(origin_character BETWEEN 1 AND 65535),
    item_id INTEGER NOT NULL CHECK(item_id>0),
    item TEXT NOT NULL CHECK(json_valid(item)),
    PRIMARY KEY(account_id,box_id,position),
    UNIQUE(origin_character,item_id)
);

PRAGMA user_version = 11;
