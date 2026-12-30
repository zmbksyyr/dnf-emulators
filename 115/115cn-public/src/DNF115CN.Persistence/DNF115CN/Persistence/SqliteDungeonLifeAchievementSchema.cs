using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

internal static class SqliteDungeonLifeAchievementSchema
{
    internal static void Ensure(SqliteConnection connection)
    {
        using var transaction = connection.BeginTransaction(deferred: false);
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS account_achievement_progress(
                account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
                achievement_id INTEGER NOT NULL,
                progress INTEGER NOT NULL DEFAULT 0 CHECK(progress >= 0),
                maximum INTEGER NOT NULL DEFAULT 0 CHECK(maximum >= 0),
                PRIMARY KEY(account_id, achievement_id)
            );
            CREATE TABLE IF NOT EXISTS account_achievement_claims(
                account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
                kind INTEGER NOT NULL,
                object_id INTEGER NOT NULL,
                level INTEGER NOT NULL DEFAULT 1,
                points INTEGER NOT NULL DEFAULT 0,
                category INTEGER NOT NULL DEFAULT 0,
                subcategory INTEGER NOT NULL DEFAULT 0,
                character_id INTEGER NOT NULL DEFAULT 0,
                claimed_at INTEGER NOT NULL,
                PRIMARY KEY(account_id, kind, object_id)
            );
            CREATE TABLE IF NOT EXISTS account_achievement_settings(
                account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,
                reputation INTEGER NOT NULL DEFAULT -1
            );
            CREATE TABLE IF NOT EXISTS dnl_theme_state(
                character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,
                background INTEGER NOT NULL, tile INTEGER NOT NULL, weather INTEGER NOT NULL, updated_at TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS character_dnl_progress(
                character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,
                step INTEGER NOT NULL, sub INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS character_dnl_greeting(
                character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                npc INTEGER NOT NULL, progress INTEGER NOT NULL CHECK(progress BETWEEN 1 AND 255),
                PRIMARY KEY(character_id,npc));
            """;
        cmd.ExecuteNonQuery();
        cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('account_achievement_progress') WHERE lower(name)='maximum'";
        if ((long)cmd.ExecuteScalar()! == 0)
        {
            cmd.CommandText = "ALTER TABLE account_achievement_progress ADD COLUMN maximum INTEGER NOT NULL DEFAULT 0";
            cmd.ExecuteNonQuery();
        }
        transaction.Commit();
    }
}
