-- 账号热键与原有账号、角色选项分别存储；旧账号默认没有热键记录。
CREATE TABLE account_hotkeys(
    account_id INTEGER PRIMARY KEY REFERENCES accounts(id),
    hotkeys BLOB NOT NULL CHECK(typeof(hotkeys)='blob' AND length(hotkeys) BETWEEN 1 AND 1399)
);

PRAGMA user_version = 12;
