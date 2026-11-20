// SQLite sub-profession store: at most one row per character (one
// sub-profession per character, DNF rule -- enforced by PRIMARY KEY
// on character_id). Table character_subprofessions is created in
// AccountStore.EnsureSchema (the single schema entry point).
//   level 1 = just learned (written by Learn on op34 FINISH_QUEST
//   of the learn quest); 11 = max level.
// The Delivered learn-quest row in character_quests is the learn
// record (see SubProfession.cs); this table is the LEVEL record.
// Level-ups have no verified client trigger yet (no crafting /
// sub-profession XP opcode in the S4 CSVs), so SetLevel is the hook
// for the future crafting actions, not a live packet path yet.

using DnfServer.Game.Characters;
using Microsoft.Data.Sqlite;

namespace DnfServer.Infrastructure;

public sealed class SubProfessionStore
{
    private readonly string _connectionString;

    public SubProfessionStore(string databasePath)
    {
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
        }.ToString();
    }

    // The character's sub-profession, if any: (id, level).
    public (byte Id, int Level)? Get(int characterId)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT subprofession_id, level FROM character_subprofessions WHERE character_id = @cid;";
        cmd.Parameters.AddWithValue("@cid", characterId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            return null;
        return ((byte)reader.GetInt32(0), reader.GetInt32(1));
    }

    public bool HasAny(int characterId) => Get(characterId) != null;

    public int GetLevel(int characterId) => Get(characterId)?.Level ?? 0;

    // Learn a sub-profession at level 1. False when the id is invalid
    // or the character already has one (no switching yet -- see
    // SubProfession.cs).
    public bool Learn(int characterId, byte subProfessionId)
    {
        if (subProfessionId >= SubProfession.Count)
            return false;
        if (HasAny(characterId))
            return false;
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO character_subprofessions(character_id, subprofession_id, level) VALUES(@cid, @sp, 1);";
        cmd.Parameters.AddWithValue("@cid", characterId);
        cmd.Parameters.AddWithValue("@sp", subProfessionId);
        return cmd.ExecuteNonQuery() == 1;
    }

    // Set the level (1..MaxLevel). False when the level is out of
    // range or the character has no sub-profession. Future crafting
    // actions call this; no client packet calls it yet.
    public bool SetLevel(int characterId, int level)
    {
        if (level < 1 || level > SubProfession.MaxLevel)
            return false;
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE character_subprofessions SET level = @lvl WHERE character_id = @cid;";
        cmd.Parameters.AddWithValue("@lvl", level);
        cmd.Parameters.AddWithValue("@cid", characterId);
        return cmd.ExecuteNonQuery() == 1;
    }
}
