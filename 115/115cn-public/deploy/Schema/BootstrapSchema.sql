-- DNF115CN 存档结构。
--
-- 选择 SQLite 与 Reference/86JP/ServerS4A21 一致：不依赖外部数据库进程，
-- 存档就是服务端 EXE 旁的一个文件，便于备份与逐行比对。
--
-- 迁移规则：只追加，不修改已发布的语句。每次结构变更在末尾追加一条
-- schema_version 记录，并在 SqliteBootstrapStore 里补对应的 ALTER。

PRAGMA journal_mode = WAL;

CREATE TABLE IF NOT EXISTS schema_version (
    version     INTEGER NOT NULL PRIMARY KEY,
    applied_at  TEXT    NOT NULL
);

-- 账号。密码只存 PBKDF2-SHA256 派生值，salt 与哈希都是大写十六进制。
CREATE TABLE IF NOT EXISTS account (
    account_id   INTEGER PRIMARY KEY AUTOINCREMENT,
    account_name TEXT    NOT NULL COLLATE NOCASE UNIQUE,
    salt_hex     TEXT    NOT NULL,
    hash_hex     TEXT    NOT NULL,
    iterations   INTEGER NOT NULL,
    created_at   TEXT    NOT NULL,
    last_login   TEXT    NULL,
    disabled     INTEGER NOT NULL DEFAULT 0
);

-- 登录会话。token 是登录器传给客户端启动参数的 32 位十六进制串，
-- 频道服在 CONNECT 帧里回带它，这就是账号与频道连接的关联点。
CREATE TABLE IF NOT EXISTS login_session (
    token        TEXT    NOT NULL PRIMARY KEY COLLATE NOCASE,
    account_id   INTEGER NOT NULL,
    issued_at    TEXT    NOT NULL,
    expires_at   TEXT    NOT NULL,
    process_id   INTEGER NULL,
    channel_seen TEXT    NULL,
    FOREIGN KEY (account_id) REFERENCES account (account_id) ON DELETE CASCADE
);

CREATE INDEX IF NOT EXISTS ix_login_session_account ON login_session (account_id);
CREATE INDEX IF NOT EXISTS ix_login_session_expires ON login_session (expires_at);

-- 登录器上报的启动事件，用于把"客户端是否真的连上来"与某次登录对上。
CREATE TABLE IF NOT EXISTS launch_report (
    report_id  INTEGER PRIMARY KEY AUTOINCREMENT,
    at         TEXT    NOT NULL,
    account_id INTEGER NULL,
    token      TEXT    NULL,
    event      TEXT    NOT NULL,
    process_id INTEGER NULL,
    exit_code  INTEGER NULL,
    detail     TEXT    NULL,
    FOREIGN KEY (account_id) REFERENCES account (account_id) ON DELETE SET NULL
);

CREATE INDEX IF NOT EXISTS ix_launch_report_at ON launch_report (at);
