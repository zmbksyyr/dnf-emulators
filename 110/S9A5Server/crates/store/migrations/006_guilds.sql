CREATE TABLE guilds(
    id INTEGER PRIMARY KEY AUTOINCREMENT CHECK(id BETWEEN 1 AND 4294967295),
    name TEXT NOT NULL UNIQUE CHECK(length(trim(name)) > 0),
    master INTEGER NOT NULL REFERENCES characters(id),
    revision INTEGER NOT NULL CHECK(typeof(revision)='integer' AND revision > 0)
);

-- 持久角色号在所有公会中唯一。成员退会前不可直接删角。
CREATE TABLE guild_members(
    character_id INTEGER PRIMARY KEY REFERENCES characters(id),
    guild_id INTEGER NOT NULL REFERENCES guilds(id) ON DELETE CASCADE
);
CREATE INDEX guild_members_guild ON guild_members(guild_id);

CREATE TABLE guild_invitations(
    guild_id INTEGER NOT NULL REFERENCES guilds(id) ON DELETE CASCADE,
    inviter INTEGER NOT NULL REFERENCES characters(id),
    target INTEGER NOT NULL REFERENCES characters(id),
    revision INTEGER NOT NULL CHECK(revision > 1),
    issued_at INTEGER NOT NULL CHECK(issued_at >= 0),
    expires_at INTEGER NOT NULL CHECK(expires_at > issued_at),
    CHECK(inviter <> target),
    PRIMARY KEY(guild_id, target),
    UNIQUE(guild_id, revision)
);
CREATE INDEX guild_invitations_target ON guild_invitations(target);

PRAGMA user_version = 6;
