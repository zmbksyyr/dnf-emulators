// SQLite skill store: one row per (character, skill) with the learned
// level. Table character_skills is created in AccountStore.EnsureSchema.
//   level 0 = not learned (no row, or row deleted on full refund).
// SP accounting is computed, not stored: total SP comes from
// SkillCatalog.TotalSpForLevel(character level); spent SP is the sum
// over learned skills of SpCostPerLevel * level. Learn() validates
// job, level, SP balance and the catalog max level in one place so
// the router stays thin.

using DnfServer.Game.Skills;
using Microsoft.Data.Sqlite;

namespace DnfServer.Infrastructure;

public sealed class SkillStore
{
    private readonly string _connectionString;

    public SkillStore(string databasePath)
    {
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
        }.ToString();
    }

    public int GetLevel(int characterId, ushort skillId)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT level FROM character_skills WHERE character_id = @cid AND skill_id = @sid;";
        cmd.Parameters.AddWithValue("@cid", characterId);
        cmd.Parameters.AddWithValue("@sid", skillId);
        object? value = cmd.ExecuteScalar();
        return value == null ? 0 : Convert.ToInt32(value);
    }

    public IReadOnlyDictionary<ushort, int> ListLearned(int characterId)
    {
        var result = new Dictionary<ushort, int>();
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT skill_id, level FROM character_skills WHERE character_id = @cid;";
        cmd.Parameters.AddWithValue("@cid", characterId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            result[(ushort)reader.GetInt32(0)] = reader.GetInt32(1);
        return result;
    }

    // SP already spent by this character (sum of SpCostPerLevel * level
    // over learned skills). Skills not in the catalog contribute 0.
    public int SpentSp(int characterId, byte job)
    {
        int spent = 0;
        foreach (var (skillId, level) in ListLearned(characterId))
        {
            SkillDefinition? def = SkillCatalog.Get(job, skillId);
            if (def != null)
                spent += def.SpCostPerLevel * level;
        }
        return spent;
    }

    public int RemainingSp(int characterId, byte job, int characterLevel)
        => SkillCatalog.TotalSpForLevel(characterLevel) - SpentSp(characterId, job);

    // Learn/refund result codes (match Skill.cs ack error codes):
    // 0 = ok, 1 = unknown skill / invalid operand, 2 = not enough SP,
    // 3 = level or max-level not met.
    // Buy: newLevel = current + operand. Refund: newLevel = current -
    // operand (floored at 0; a 0 level deletes the row).
    public (int Code, int NewLevel, int RemainSp) Apply(int characterId, byte job, int characterLevel,
        ushort skillId, byte isRefund, byte levelOperand)
    {
        SkillDefinition? def = SkillCatalog.Get(job, skillId);
        if (def == null || levelOperand == 0)
            return (1, GetLevel(characterId, skillId), RemainingSp(characterId, job, characterLevel));
        int current = GetLevel(characterId, skillId);
        int target = isRefund == 0 ? current + levelOperand : current - levelOperand;
        if (target < 0 || target > def.MaxLevel)
            return (3, current, RemainingSp(characterId, job, characterLevel));
        if (isRefund == 0)
        {
            if (characterLevel < def.RequiredLevel)
                return (3, current, RemainingSp(characterId, job, characterLevel));
            int cost = def.SpCostPerLevel * levelOperand;
            if (RemainingSp(characterId, job, characterLevel) < cost)
                return (2, current, RemainingSp(characterId, job, characterLevel));
        }
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        if (target == 0)
        {
            cmd.CommandText = "DELETE FROM character_skills WHERE character_id = @cid AND skill_id = @sid;";
        }
        else
        {
            cmd.CommandText = "INSERT INTO character_skills(character_id, skill_id, level) VALUES(@cid, @sid, @lvl) ON CONFLICT(character_id, skill_id) DO UPDATE SET level = @lvl;";
            cmd.Parameters.AddWithValue("@lvl", target);
        }
        cmd.Parameters.AddWithValue("@cid", characterId);
        cmd.Parameters.AddWithValue("@sid", skillId);
        cmd.ExecuteNonQuery();
        return (0, target, RemainingSp(characterId, job, characterLevel));
    }
}
