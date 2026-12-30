-- 玩家附件始终由原托管单持有。角色号不复用，结清后保留来源和双方收据。
CREATE TABLE player_mail(
    source TEXT NOT NULL PRIMARY KEY CHECK(length(trim(source)) > 0),
    sender INTEGER NOT NULL CHECK(sender BETWEEN 1 AND 65535),
    recipient INTEGER NOT NULL CHECK(recipient BETWEEN 1 AND 65535 AND recipient <> sender),
    offer TEXT NOT NULL,
    item TEXT NOT NULL,
    expires_at INTEGER NOT NULL CHECK(expires_at > 0),
    state TEXT NOT NULL CHECK(state IN ('pending','claimed','returning','returned'))
);
CREATE INDEX player_mail_recipient ON player_mail(recipient,state,expires_at,source);
CREATE INDEX player_mail_sender ON player_mail(sender,state,expires_at,source);

PRAGMA user_version = 8;
