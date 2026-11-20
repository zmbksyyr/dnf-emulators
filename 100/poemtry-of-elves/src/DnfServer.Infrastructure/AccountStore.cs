// SQLite account store. One row per person, keyed by Mid.
// GetByMid -> Create on first sight is the login path: a Mid the launcher
// sends that has never been seen becomes a new account.

using DnfServer.Game;
using Microsoft.Data.Sqlite;

namespace DnfServer.Infrastructure;

public sealed partial class AccountStore
{
    private readonly string _connectionString;

    public AccountStore(string databasePath)
    {
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
        }.ToString();
        EnsureSchema();
    }

    public void EnsureSchema()
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS accounts (
                account_id INTEGER PRIMARY KEY AUTOINCREMENT,
                m_id TEXT NOT NULL UNIQUE,
                password_hash TEXT NOT NULL DEFAULT '',
                last_login_ip TEXT,
                last_login_at TEXT,
                created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
            );
            CREATE TABLE IF NOT EXISTS login_sessions (
                mid TEXT PRIMARY KEY,
                ip TEXT NOT NULL,
                verified_at INTEGER NOT NULL,
                expires_at INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS characters (
                character_id INTEGER PRIMARY KEY AUTOINCREMENT,
                account_id INTEGER NOT NULL REFERENCES accounts(account_id),
                slot INTEGER NOT NULL,
                name TEXT NOT NULL,
                job INTEGER NOT NULL DEFAULT 0,
                grow_type INTEGER NOT NULL DEFAULT 0,
                level INTEGER NOT NULL DEFAULT 1,
                exp INTEGER NOT NULL DEFAULT 0,
                town_id INTEGER NOT NULL DEFAULT 38,
                area_id INTEGER NOT NULL DEFAULT 0,
                x INTEGER NOT NULL DEFAULT 1677,
                y INTEGER NOT NULL DEFAULT 222,
                UNIQUE(account_id, slot)
            );
            -- Worn appearance: one row per equipped slot. Avatar slots
            -- 0-11 (fashion) and special slots render from subtype-0 in
            -- town; equipment slots 12-25 render from inventory (Mode A)
            -- and are listed here for the subtype-2 roster only.
            -- Item ids must resolve in the client's PVF, or the client
            -- renders nothing for that slot (fashion root cause, 11-16).
            CREATE TABLE IF NOT EXISTS character_appearances (
                character_id INTEGER NOT NULL REFERENCES characters(character_id),
                slot INTEGER NOT NULL,
                item_id INTEGER NOT NULL,
                color1 INTEGER NOT NULL DEFAULT 0,
                color2 INTEGER NOT NULL DEFAULT 0,
                state INTEGER NOT NULL DEFAULT 0,
                link_item_id INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (character_id, slot)
            );
            -- Quest progress: one row per (character, quest). state:
            -- 1 = in progress, 2 = completed (objectives done, reserved),
            -- 3 = delivered (FINISH_QUEST, reward granted, terminal).
            -- No row = not accepted. See QuestStore.
            CREATE TABLE IF NOT EXISTS character_quests (
                character_id INTEGER NOT NULL REFERENCES characters(character_id),
                quest_id INTEGER NOT NULL,
                state INTEGER NOT NULL DEFAULT 1,
                accepted_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
                completed_at TEXT,
                PRIMARY KEY (character_id, quest_id)
            );
            -- Learned skills: one row per (character, skill) with the
            -- learned level. level 0 = not learned (row deleted on full
            -- refund). See SkillStore; SP is computed, not stored.
            CREATE TABLE IF NOT EXISTS character_skills (
                character_id INTEGER NOT NULL REFERENCES characters(character_id),
                skill_id INTEGER NOT NULL,
                level INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (character_id, skill_id)
            );
            -- Backpack: one row per (character, item) with the owned
            -- count. item_id 0 = gold (no separate gold column, so
            -- existing DBs need no migration). Worn equipment stays
            -- in character_appearances; picked-up items land here.
            -- See DropService.
            CREATE TABLE IF NOT EXISTS character_inventory (
                character_id INTEGER NOT NULL REFERENCES characters(character_id),
                item_id INTEGER NOT NULL,
                count INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (character_id, item_id)
            );
            -- Enhancement (reinforcement) levels: one row per
            -- (character, item) with the current +level (0..15) and
            -- the attempt count (every attempt, success or failure,
            -- consumes a new attempt number -- the deterministic roll
            -- in Enhancement is keyed on it). A failed attempt
            -- targeting +11 or above shatters the item (the row and
            -- the item itself are deleted). See EnhancementService.
            CREATE TABLE IF NOT EXISTS character_enhancements (
                character_id INTEGER NOT NULL REFERENCES characters(character_id),
                item_id INTEGER NOT NULL,
                level INTEGER NOT NULL DEFAULT 0,
                attempts INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (character_id, item_id)
            );
            -- Amplification levels: same shape as
            -- character_enhancements, one row per (character, item)
            -- with the current amplify level (0..10) and the attempt
            -- count. An item is either reinforced or amplified,
            -- never both (enforced by EnhancementService, not by
            -- schema). The red-letter attribute amplification grants
            -- is not stored yet -- later step.
            CREATE TABLE IF NOT EXISTS character_amplifications (
                character_id INTEGER NOT NULL REFERENCES characters(character_id),
                item_id INTEGER NOT NULL,
                level INTEGER NOT NULL DEFAULT 0,
                attempts INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (character_id, item_id)
            );
            -- Sub-profession: at most one row per character (one
            -- sub-profession per character, DNF rule -- enforced by
            -- PRIMARY KEY on character_id). level 1 = just learned,
            -- 11 = max. The Delivered learn-quest row in
            -- character_quests is the learn record; this table is the
            -- LEVEL record. See SubProfession.cs / SubProfessionStore.
            CREATE TABLE IF NOT EXISTS character_subprofessions (
                character_id INTEGER NOT NULL PRIMARY KEY REFERENCES characters(character_id),
                subprofession_id INTEGER NOT NULL,
                level INTEGER NOT NULL DEFAULT 1
            );
            -- Guilds (公会, step 1): one row per guild, name UNIQUE;
            -- one member row per character (character_id PRIMARY KEY,
            -- so a character can be in at most one guild). grade 0 =
            -- master, 1 = member. See Guild.cs / GuildStore.
            CREATE TABLE IF NOT EXISTS guilds (
                guild_id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE,
                master_character_id INTEGER NOT NULL REFERENCES characters(character_id),
                level INTEGER NOT NULL DEFAULT 1,
                created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
            );
            CREATE TABLE IF NOT EXISTS guild_members (
                guild_id INTEGER NOT NULL REFERENCES guilds(guild_id),
                character_id INTEGER NOT NULL PRIMARY KEY REFERENCES characters(character_id),
                grade INTEGER NOT NULL DEFAULT 1,
                joined_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
            );
            """;
        cmd.ExecuteNonQuery();
        // exp column (leveling, 2026-11-20): DBs created before it
        // need the ALTER -- CREATE TABLE IF NOT EXISTS above does not
        // add columns to an existing table.
        bool hasExp;
        using (var pragma = conn.CreateCommand())
        {
            pragma.CommandText = "PRAGMA table_info(characters);";
            hasExp = false;
            using var reader = pragma.ExecuteReader();
            while (reader.Read())
            {
                if (reader.GetString(1) == "exp")
                {
                    hasExp = true;
                    break;
                }
            }
        }
        if (!hasExp)
        {
            using var alter = conn.CreateCommand();
            alter.CommandText = "ALTER TABLE characters ADD COLUMN exp INTEGER NOT NULL DEFAULT 0;";
            alter.ExecuteNonQuery();
        }
    }

    public Account? GetByMid(string mid)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT account_id, m_id, last_login_ip, last_login_at, created_at FROM accounts WHERE m_id = @mid;";
        cmd.Parameters.AddWithValue("@mid", mid);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            return null;
        return ReadAccount(reader);
    }

    public Account? GetById(int id)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT account_id, m_id, last_login_ip, last_login_at, created_at FROM accounts WHERE account_id = @id;";
        cmd.Parameters.AddWithValue("@id", id);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            return null;
        return ReadAccount(reader);
    }

    // Create a new account for a first-seen Mid. Returns the new account.
    public Account Create(string mid)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO accounts (m_id, password_hash) VALUES (@mid, ''); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("@mid", mid);
        long id = (long)cmd.ExecuteScalar()!;
        return GetById((int)id)!;
    }

    // Resolve an account by Mid, creating it on first sight.
    public Account GetOrCreateByMid(string mid)
        => GetByMid(mid) ?? Create(mid);

    public void UpdateLastLogin(int accountId, string ip)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE accounts SET last_login_ip = @ip, last_login_at = @at WHERE account_id = @id;";
        cmd.Parameters.AddWithValue("@ip", ip);
        cmd.Parameters.AddWithValue("@at", DateTimeOffset.UtcNow.ToString("o"));
        cmd.Parameters.AddWithValue("@id", accountId);
        cmd.ExecuteNonQuery();
    }

    // Mid the launcher verified for this IP (login_sessions). Null when none.
    public string? GetMidByLoginSessionIp(string ip)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT mid FROM login_sessions WHERE ip = @ip AND expires_at > @now ORDER BY verified_at DESC LIMIT 1;";
        cmd.Parameters.AddWithValue("@ip", ip);
        cmd.Parameters.AddWithValue("@now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        object? value = cmd.ExecuteScalar();
        return value as string;
    }

    private static Account ReadAccount(SqliteDataReader reader)
    {
        int id = reader.GetInt32(0);
        string mid = reader.GetString(1);
        string? ip = reader.IsDBNull(2) ? null : reader.GetString(2);
        DateTimeOffset? lastLogin = reader.IsDBNull(3) ? null : DateTimeOffset.Parse(reader.GetString(3));
        DateTimeOffset created = DateTimeOffset.Parse(reader.GetString(4));
        return new Account(id, mid, ip, lastLogin, created);
    }
}

