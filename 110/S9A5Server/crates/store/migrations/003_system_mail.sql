-- 一封系统信只托管一个堆叠物。收件角色编号全库唯一，归属沿用 characters.account。
CREATE TABLE system_mail(
    character_id INTEGER NOT NULL REFERENCES characters(id),
    source TEXT NOT NULL CHECK(length(CAST(source AS BLOB)) BETWEEN 1 AND 128),
    template INTEGER NOT NULL CHECK(template BETWEEN 1 AND 4294967295),
    quantity INTEGER NOT NULL CHECK(quantity BETWEEN 1 AND 4294967295),
    expires_at INTEGER NOT NULL CHECK(expires_at > 0),
    state TEXT NOT NULL CHECK(state IN ('pending','claimed','expired')),
    PRIMARY KEY(character_id, source)
);
CREATE INDEX system_mail_inbox ON system_mail(character_id, state, expires_at, source);

PRAGMA user_version = 3;
