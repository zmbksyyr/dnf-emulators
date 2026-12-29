using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record UpgradeProbabilityBuff(byte Mode, uint SourceItem, int Bonus, long StartedAt, long ExpiresAt, string OperationKey)
{
    public bool SupportedPolicy => Mode <= 1 && SourceItem > 0 && (SourceItem == 2600025 ? Mode == 0 && Bonus == 100 : Bonus is 1000 or 3000);
    // [SERVER_POLICY] 2600025 adds one percentage point to ordinary reinforcement only.
    // Existing PVF 1000/3000 buffs retain the relative 10%/30% success-weight policy.
    // The official conversion is unproven. The existing random source is unchanged.
    public static int EffectiveWeight(int original, int scale, UpgradeProbabilityBuff? buff, bool safeUpgrade = false)
    {
        if (scale <= 0 || original < 0 || original > scale) throw new ArgumentOutOfRangeException(nameof(original));
        if (buff == null) return original;
        if (!buff.SupportedPolicy) throw new ArgumentOutOfRangeException(nameof(buff));
        if (buff.SourceItem == 2600025)
        {
            if (safeUpgrade || original == 0 || original == scale) return original;
            return (int)Math.Min(scale, (long)original + scale / 100);
        }
        return (int)Math.Min(scale, checked((long)original * (10000 + buff.Bonus)) / 10000);
    }
    public bool Active(long now) => StartedAt <= now && now < ExpiresAt;
}

public sealed partial class SqliteInventoryStore
{
    public static void MigrateUpgradeBuffs(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var q = connection.CreateCommand(); q.Transaction = transaction;
        const string policyCheck = "CHECK((source_item<>2600025 AND bonus IN(1000,3000)) OR (source_item=2600025 AND mode=0 AND bonus=100))";
        const string createBuff = """
CREATE TABLE $TABLE(
 account_id INTEGER NOT NULL,character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
 mode INTEGER NOT NULL CHECK(mode IN(0,1)),source_item INTEGER NOT NULL CHECK(source_item>0),
 bonus INTEGER NOT NULL CHECK((source_item<>2600025 AND bonus IN(1000,3000)) OR (source_item=2600025 AND mode=0 AND bonus=100)),
 started_at INTEGER NOT NULL CHECK(started_at>0),expires_at INTEGER NOT NULL CHECK(expires_at>started_at),operation_key TEXT NOT NULL,
 PRIMARY KEY(account_id,character_id,mode));
""";
        q.CommandText = "SELECT sql FROM sqlite_master WHERE type='table' AND name='character_upgrade_buff'";
        string? schema = q.ExecuteScalar() as string;
        if (schema == null)
        {
            q.CommandText = createBuff.Replace("$TABLE", "character_upgrade_buff", StringComparison.Ordinal);
            q.ExecuteNonQuery();
        }
        else if (!schema.Contains(policyCheck, StringComparison.Ordinal))
        {
            q.CommandText = "SELECT COUNT(*) FROM character_upgrade_buff";
            long before = Convert.ToInt64(q.ExecuteScalar());
            q.CommandText = createBuff.Replace("$TABLE", "character_upgrade_buff_r130", StringComparison.Ordinal);
            q.ExecuteNonQuery();
            q.CommandText = "INSERT INTO character_upgrade_buff_r130(account_id,character_id,mode,source_item,bonus,started_at,expires_at,operation_key) SELECT account_id,character_id,mode,source_item,bonus,started_at,expires_at,operation_key FROM character_upgrade_buff";
            q.ExecuteNonQuery();
            q.CommandText = "SELECT COUNT(*) FROM character_upgrade_buff_r130";
            if (Convert.ToInt64(q.ExecuteScalar()) != before) throw new InvalidOperationException("Upgrade buff migration row count changed");
            q.CommandText = "DROP TABLE character_upgrade_buff; ALTER TABLE character_upgrade_buff_r130 RENAME TO character_upgrade_buff";
            q.ExecuteNonQuery();
        }
        q.CommandText = """
CREATE TABLE IF NOT EXISTS character_upgrade_buff_roll(
 account_id INTEGER NOT NULL,character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
 operation_key TEXT NOT NULL,mode INTEGER NOT NULL CHECK(mode IN(0,1)),source_item INTEGER NOT NULL,
 bonus INTEGER NOT NULL,original_weight INTEGER NOT NULL,effective_weight INTEGER NOT NULL,
 scale INTEGER NOT NULL,roll INTEGER NOT NULL,success INTEGER NOT NULL CHECK(success IN(0,1)),
 quoted_at INTEGER NOT NULL,committed_at INTEGER NOT NULL,
 PRIMARY KEY(account_id,character_id,operation_key));
""";
        q.ExecuteNonQuery();
    }

    public UpgradeProbabilityBuff? ReadUpgradeBuff(long account, long character, byte mode)
    {
        using var connection = factory.Open();
        return ReadUpgradeBuff(connection, null, account, character, mode);
    }

    public static UpgradeProbabilityBuff? ReadUpgradeBuff(SqliteConnection connection, SqliteTransaction? transaction,
        long account, long character, byte mode)
    {
        if (mode > 1) throw new ArgumentOutOfRangeException(nameof(mode));
        using var q = connection.CreateCommand(); q.Transaction = transaction;
        q.CommandText = "SELECT source_item,bonus,started_at,expires_at,operation_key FROM character_upgrade_buff WHERE account_id=$a AND character_id=$c AND mode=$m";
        q.Parameters.AddWithValue("$a",account); q.Parameters.AddWithValue("$c",character); q.Parameters.AddWithValue("$m",mode);
        using var r = q.ExecuteReader();
        return r.Read() ? new(mode,checked((uint)r.GetInt64(0)),r.GetInt32(1),r.GetInt64(2),r.GetInt64(3),r.GetString(4)) : null;
    }

    public static bool ActivateUpgradeBuff(SqliteConnection connection, SqliteTransaction transaction,
        long account, long character, UpgradeProbabilityBuff? expected, UpgradeProbabilityBuff next, long now, bool requiresGuild)
    {
        if (!next.SupportedPolicy || next.StartedAt <= 0
            || next.ExpiresAt <= next.StartedAt || now < next.StartedAt || now >= next.ExpiresAt
            || string.IsNullOrEmpty(next.OperationKey)) return false;
        var current = ReadUpgradeBuff(connection,transaction,account,character,next.Mode);
        if (current != expected || current?.Active(now) == true) return false;
        using var owner = connection.CreateCommand(); owner.Transaction = transaction;
        owner.CommandText = requiresGuild
            ? "SELECT EXISTS(SELECT 1 FROM character c JOIN guild_member m ON m.character_id=c.character_id JOIN guild g ON g.guild_id=m.guild_id WHERE c.account_id=$a AND c.character_id=$c)"
            : "SELECT EXISTS(SELECT 1 FROM character WHERE account_id=$a AND character_id=$c)";
        owner.Parameters.AddWithValue("$a",account); owner.Parameters.AddWithValue("$c",character);
        if (Convert.ToInt64(owner.ExecuteScalar()) != 1) return false;
        using var q = connection.CreateCommand(); q.Transaction = transaction;
        q.CommandText = "INSERT INTO character_upgrade_buff(account_id,character_id,mode,source_item,bonus,started_at,expires_at,operation_key) VALUES($a,$c,$m,$i,$b,$s,$e,$k) ON CONFLICT(account_id,character_id,mode) DO UPDATE SET source_item=excluded.source_item,bonus=excluded.bonus,started_at=excluded.started_at,expires_at=excluded.expires_at,operation_key=excluded.operation_key";
        q.Parameters.AddWithValue("$a",account); q.Parameters.AddWithValue("$c",character); q.Parameters.AddWithValue("$m",next.Mode);
        q.Parameters.AddWithValue("$i",next.SourceItem); q.Parameters.AddWithValue("$b",next.Bonus); q.Parameters.AddWithValue("$s",next.StartedAt);
        q.Parameters.AddWithValue("$e",next.ExpiresAt); q.Parameters.AddWithValue("$k",next.OperationKey);
        return q.ExecuteNonQuery() == 1;
    }

    public static bool CommitUpgradeBuffRoll(SqliteConnection connection, SqliteTransaction transaction,
        long account, long character, string key, byte mode, UpgradeProbabilityBuff? expected, long quotedAt,
        long now, int original, int scale, int roll, bool success, bool safeUpgrade = false)
    {
        var current = ReadUpgradeBuff(connection,transaction,account,character,mode);
        if (current != expected || now < quotedAt || current?.Active(now) != expected?.Active(quotedAt)) return false;
        var active = expected?.Active(quotedAt) == true && !(safeUpgrade && expected.SourceItem == 2600025) ? expected : null;
        int effective = UpgradeProbabilityBuff.EffectiveWeight(original,scale,active);
        if (roll < 0 || roll >= scale || success != (roll < effective)) return false;
        if (active == null) return true;
        using var q = connection.CreateCommand(); q.Transaction = transaction;
        q.CommandText = "INSERT INTO character_upgrade_buff_roll(account_id,character_id,operation_key,mode,source_item,bonus,original_weight,effective_weight,scale,roll,success,quoted_at,committed_at) VALUES($a,$c,$k,$m,$i,$b,$o,$w,$s,$r,$v,$q,$t)";
        q.Parameters.AddWithValue("$a",account); q.Parameters.AddWithValue("$c",character); q.Parameters.AddWithValue("$k",key);
        q.Parameters.AddWithValue("$m",mode); q.Parameters.AddWithValue("$i",active.SourceItem); q.Parameters.AddWithValue("$b",active.Bonus);
        q.Parameters.AddWithValue("$o",original); q.Parameters.AddWithValue("$w",effective); q.Parameters.AddWithValue("$s",scale);
        q.Parameters.AddWithValue("$r",roll); q.Parameters.AddWithValue("$v",success?1:0); q.Parameters.AddWithValue("$q",quotedAt); q.Parameters.AddWithValue("$t",now);
        return q.ExecuteNonQuery() == 1;
    }
}
