using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record Cn110ExpertJobState(byte Job, uint Experience, uint MachineLevel, uint Endurance);
public sealed record Cn110ExpertJobGrant(byte Job, uint MachineLevel, uint Endurance);

// The table is reconstructed; native 1.1.0 has the same four state values.
public sealed class Cn110ExpertJobStore(SqliteConnectionFactory factory)
{
    public static void Migrate(SqliteConnection db, SqliteTransaction tx)
    {
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS character_expert_job(
                character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,
                job INTEGER NOT NULL CHECK(job BETWEEN 1 AND 4),
                experience INTEGER NOT NULL DEFAULT 0 CHECK(experience BETWEEN 0 AND 4294967295),
                machine_level INTEGER NOT NULL CHECK(machine_level BETWEEN 0 AND 4294967295),
                endurance INTEGER NOT NULL CHECK(endurance BETWEEN 0 AND 4294967295));
            """;
        command.ExecuteNonQuery();
    }

    public Cn110ExpertJobState? Read(long account, long character)
    {
        using var db = factory.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT e.job,e.experience,e.machine_level,e.endurance FROM character_expert_job e
            JOIN character c ON c.character_id=e.character_id
            WHERE c.account_id=$account AND c.character_id=$character
            """;
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        using var row = command.ExecuteReader();
        return row.Read() ? new(checked((byte)row.GetInt64(0)), checked((uint)row.GetInt64(1)),
            checked((uint)row.GetInt64(2)), checked((uint)row.GetInt64(3))) : null;
    }

    // Called only inside FinishQuest's ownership-checked, receipt-protected transaction.
    internal static bool Grant(SqliteConnection db, SqliteTransaction tx, long character, Cn110ExpertJobGrant grant)
    {
        if (grant.Job is < 1 or > 4 ||
            (grant.Job is 1 or 3 ? grant.MachineLevel != 1 || grant.Endurance == 0 : grant.MachineLevel != 0 || grant.Endurance != 0))
            throw new ArgumentException("Invalid initial expert job state");
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            INSERT INTO character_expert_job(character_id,job,experience,machine_level,endurance)
            VALUES($character,$job,0,$machine,$endurance) ON CONFLICT(character_id) DO NOTHING
            """;
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$job", grant.Job);
        command.Parameters.AddWithValue("$machine", grant.MachineLevel);
        command.Parameters.AddWithValue("$endurance", grant.Endurance);
        if (command.ExecuteNonQuery() == 1) return true;
        if (grant.Job != 1) return false;
        // A reaccepted enchanter admission quest may outlive the original admission
        // receipt. Confirm the existing profession within the completion transaction.
        command.CommandText = "SELECT 1 FROM character_expert_job WHERE character_id=$character AND job=$job";
        return command.ExecuteScalar() != null;
    }
}
