-- 收据按事件全库唯一。报价同时保留双方账号和角色编号，删角不会释放已成交事件。
CREATE TABLE player_trade_receipts(
    event TEXT PRIMARY KEY NOT NULL CHECK(length(CAST(event AS BLOB)) > 0),
    offers TEXT NOT NULL CHECK(json_valid(offers))
);

PRAGMA user_version = 5;
