pub(super) const MIGRATION: &str = "
CREATE TABLE character_options(
    character_id INTEGER PRIMARY KEY REFERENCES characters(id),
    options BLOB NOT NULL CHECK(length(options)=1024)
);
PRAGMA user_version = 8;
";

pub(super) const ACCOUNT_MIGRATION: &str = "
CREATE TABLE account_options(
    account_id INTEGER PRIMARY KEY REFERENCES accounts(id),
    options BLOB NOT NULL CHECK(length(options)=510)
);
PRAGMA user_version = 9;
";

pub(super) const QUICK_CHAT_MIGRATION: &str = "
CREATE TABLE account_quick_chat(
    account_id INTEGER NOT NULL REFERENCES accounts(id),
    slot INTEGER NOT NULL CHECK(slot IN (0,1)),
    content BLOB NOT NULL CHECK(length(content)=300),
    PRIMARY KEY(account_id,slot)
);
CREATE TABLE character_quick_chat(
    character_id INTEGER NOT NULL REFERENCES characters(id),
    slot INTEGER NOT NULL CHECK(slot IN (0,1)),
    content BLOB NOT NULL CHECK(length(content)=300),
    PRIMARY KEY(character_id,slot)
);
PRAGMA user_version = 10;
";
