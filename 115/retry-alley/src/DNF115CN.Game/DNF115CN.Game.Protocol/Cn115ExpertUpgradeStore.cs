using System;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed record ExpertUpgradeDecision(string Status, ushort? Error = null,
    byte MachineLevel = 0, int Durability = 0, uint Cost = 0, uint Gold = 0, int AllowedLevel = 0,
    bool Replayed = false, ExpertJobCn115? Job = null);

/// <summary>PVF-priced machine upgrade with one atomic wallet, machine and receipt transaction.</summary>
public sealed class Cn115ExpertUpgradeStore(SqliteConnectionFactory database,
    PvfExpertJobCatalog catalog, PvfExpertUpgradeRules levels)
{
    public void EnsureSchema()
    {
        using var db = database.Open();
        using var q = db.CreateCommand();
        q.CommandText = """
            CREATE TABLE IF NOT EXISTS cn115_expert_upgrade(
                account_id INTEGER NOT NULL,
                operation_key TEXT NOT NULL,
                character_id INTEGER NOT NULL,
                job INTEGER NOT NULL CHECK(job BETWEEN 1 AND 4),
                level_before INTEGER NOT NULL CHECK(level_before BETWEEN 1 AND 254),
                level_after INTEGER NOT NULL CHECK(level_after=level_before+1),
                durability_before INTEGER NOT NULL CHECK(durability_before>=0),
                durability_after INTEGER NOT NULL CHECK(durability_after>0),
                cost INTEGER NOT NULL CHECK(cost>=0),
                gold_after INTEGER NOT NULL CHECK(gold_after BETWEEN 0 AND 4294967295),
                allowed_level INTEGER NOT NULL,
                created_at INTEGER NOT NULL,
                PRIMARY KEY(account_id, operation_key)
            );
            """;
        q.ExecuteNonQuery();
    }

    public ExpertUpgradeDecision Evaluate(long account, long character)
    {
        if (account <= 0 || character <= 0) return new("invalid-identity");
        using var db = database.Open();
        using var tx = db.BeginTransaction(deferred: true);
        return Evaluate(db, tx, account, character);
    }

    private ExpertUpgradeDecision Evaluate(SqliteConnection db, SqliteTransaction tx, long account, long character)
    {
        using var q = db.CreateCommand(); q.Transaction = tx;
        q.CommandText = """
            SELECT e.job,e.experience,c.level,m.level,m.durability,w.gold,
              EXISTS(SELECT 1 FROM cn115_expert_shop s WHERE s.character_id=c.character_id AND s.is_open=1)
            FROM character c JOIN character_expert_job e USING(character_id)
            LEFT JOIN cn115_expert_machine m ON m.character_id=c.character_id AND m.job=e.job
            LEFT JOIN character_wallet w ON w.character_id=c.character_id
            WHERE c.account_id=$a AND c.character_id=$c
            """;
        q.Parameters.AddWithValue("$a", account); q.Parameters.AddWithValue("$c", character);
        using var r = q.ExecuteReader();
        if (!r.Read()) return new("identity-or-profession-unavailable");
        int jobValue = r.GetInt32(0), characterLevel = r.GetInt32(2);
        if (jobValue is < 1 or > 4 || characterLevel is < 1 or > 255 || r.IsDBNull(3) || r.IsDBNull(4) || r.IsDBNull(5))
            return new("machine-or-wallet-unavailable");
        var job = (ExpertJobCn115)jobValue;
        int machineLevel = r.GetInt32(3), durability = r.GetInt32(4);
        long goldValue = r.GetInt64(5);
        var definition = catalog.Find(job);
        if (machineLevel is < 1 or > 255 || goldValue < 0 || goldValue > uint.MaxValue
            || definition?.RepairAt(machineLevel) is not { } row || durability < 0 || durability > row.Maximum)
            return new("invalid-machine-state");
        int allowed = levels.AllowedLevel(job, r.GetInt64(1), (byte)characterLevel);
        uint gold = (uint)goldValue;
        var cost = definition.UpgradeCostAt(machineLevel);
        ExpertUpgradeDecision Result(string status, ushort? error = null)
            => new(status, error, (byte)machineLevel, durability, cost ?? 0, gold, allowed, Job: job);
        if (cost is null || definition.RepairAt(machineLevel + 1) is null) return Result("upgrade-unavailable");
        if (durability < row.Maximum) return Result("repair-required");
        if (gold < cost.Value) return Result("insufficient-gold", Cn115ExpertUpgradeWire.InsufficientGold);
        if (r.GetInt32(6) != 0) return Result("shop-open");
        // [SERVER_POLICY] The native object's alternative character-level value at +366 is unresolved.
        // Use the persisted character level and the authored experience ceilings for this condition.
        if (allowed <= machineLevel) return Result("experience-or-character-level-required");
        return Result("ready");
    }

    public ExpertUpgradeDecision Upgrade(long account, long character, string operationKey, Action? beforeCommit = null)
    {
        if (account <= 0 || character <= 0 || string.IsNullOrWhiteSpace(operationKey) || operationKey.Length > 256)
            return new("invalid-identity", Cn115ExpertUpgradeWire.Rejected);
        EnsureSchema();
        using var db = database.Open();
        using var tx = db.BeginTransaction(deferred: false);
        using (var receipt = db.CreateCommand())
        {
            receipt.Transaction = tx;
            receipt.CommandText = """
                SELECT character_id,job,level_after,durability_after,cost,gold_after,allowed_level
                FROM cn115_expert_upgrade WHERE account_id=$a AND operation_key=$k
                """;
            receipt.Parameters.AddWithValue("$a", account); receipt.Parameters.AddWithValue("$k", operationKey);
            using var reader = receipt.ExecuteReader();
            if (reader.Read())
            {
                if (reader.GetInt64(0) != character) return new("replay-conflict", Cn115ExpertUpgradeWire.Rejected);
                var replay = new ExpertUpgradeDecision("upgraded", null, checked((byte)reader.GetInt32(2)),
                    reader.GetInt32(3), checked((uint)reader.GetInt64(4)), checked((uint)reader.GetInt64(5)),
                    reader.GetInt32(6), true, (ExpertJobCn115)reader.GetInt32(1));
                beforeCommit?.Invoke();
                return replay;
            }
        }
        var state = Evaluate(db, tx, account, character);
        if (state.Status != "ready" || state.Job is not ExpertJobCn115 job)
            return state with { Error = state.Error ?? Cn115ExpertUpgradeWire.Rejected };
        byte nextLevel = checked((byte)(state.MachineLevel + 1));
        int nextMaximum = catalog.Find(job)!.RepairAt(nextLevel)!.Maximum;
        uint goldAfter = checked(state.Gold - state.Cost);
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        beforeCommit?.Invoke();
        using var q = db.CreateCommand(); q.Transaction = tx;
        q.CommandText = "UPDATE character_wallet SET gold=$after WHERE character_id=$c AND gold=$gold";
        q.Parameters.AddWithValue("$after", (long)goldAfter); q.Parameters.AddWithValue("$c", character);
        q.Parameters.AddWithValue("$gold", (long)state.Gold);
        if (q.ExecuteNonQuery() != 1) throw new InvalidOperationException("Expert upgrade wallet changed");
        // [SERVER_POLICY] A paid upgrade advances exactly one authored machine level and
        // initializes that level at its PVF maximum endurance. Wallet debit and receipt are atomic.
        q.Parameters.Clear();
        q.CommandText = """
            UPDATE cn115_expert_machine SET level=$next,durability=$max,updated_at=$now
            WHERE character_id=$c AND job=$j AND level=$old AND durability=$durability
            """;
        q.Parameters.AddWithValue("$next", (int)nextLevel); q.Parameters.AddWithValue("$max", nextMaximum);
        q.Parameters.AddWithValue("$now", now); q.Parameters.AddWithValue("$c", character);
        q.Parameters.AddWithValue("$j", (int)job); q.Parameters.AddWithValue("$old", (int)state.MachineLevel);
        q.Parameters.AddWithValue("$durability", state.Durability);
        if (q.ExecuteNonQuery() != 1) throw new InvalidOperationException("Expert upgrade machine changed");
        q.Parameters.Clear();
        q.CommandText = """
            INSERT INTO cn115_expert_upgrade(account_id,operation_key,character_id,job,level_before,level_after,
                durability_before,durability_after,cost,gold_after,allowed_level,created_at)
            VALUES($a,$k,$c,$j,$old,$next,$durability,$max,$cost,$gold,$allowed,$now)
            """;
        q.Parameters.AddWithValue("$a", account); q.Parameters.AddWithValue("$k", operationKey);
        q.Parameters.AddWithValue("$c", character); q.Parameters.AddWithValue("$j", (int)job);
        q.Parameters.AddWithValue("$old", (int)state.MachineLevel); q.Parameters.AddWithValue("$next", (int)nextLevel);
        q.Parameters.AddWithValue("$durability", state.Durability); q.Parameters.AddWithValue("$max", nextMaximum);
        q.Parameters.AddWithValue("$cost", (long)state.Cost); q.Parameters.AddWithValue("$gold", (long)goldAfter);
        q.Parameters.AddWithValue("$allowed", state.AllowedLevel); q.Parameters.AddWithValue("$now", now);
        q.ExecuteNonQuery();
        beforeCommit?.Invoke();
        tx.Commit();
        return new("upgraded", null, nextLevel, nextMaximum, state.Cost, goldAfter, state.AllowedLevel, Job: job);
    }
}
