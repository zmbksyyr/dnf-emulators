using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record Cn110ExpertJobChange(Cn110ExpertJobState Before, Cn110ExpertJobState After, byte CharacterLevel)
{
    public IReadOnlyList<DungeonQuestProgress> Practice { get; init; } = Array.Empty<DungeonQuestProgress>();
}

public static class Cn110ExpertJobTransactions
{
    // Extend the existing inventory transaction; never commit profession experience separately from rewards/costs.
    internal static bool Apply(SqliteConnection db, SqliteTransaction tx, long account, long character, Cn110ExpertJobChange change)
    {
        var before = change.Before;
        var after = change.After;
        if (before.Job is < 1 or > 4 || after.Job != before.Job || after.Experience < before.Experience || change.CharacterLevel == 0 ||
            (after.Job is 1 or 3 ? after.MachineLevel == 0 : after.MachineLevel != 0 || after.Endurance != 0))
            throw new ArgumentException("Invalid expert job transaction");
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            UPDATE character_expert_job SET experience=$experience,machine_level=$machine,endurance=$endurance
            WHERE character_id=$character AND job=$job AND experience=$oldExperience
              AND machine_level=$oldMachine AND endurance=$oldEndurance
              AND EXISTS(SELECT 1 FROM character c WHERE c.character_id=$character AND c.account_id=$account AND c.level=$level)
            """;
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$level", change.CharacterLevel);
        command.Parameters.AddWithValue("$job", before.Job);
        command.Parameters.AddWithValue("$oldExperience", before.Experience);
        command.Parameters.AddWithValue("$oldMachine", before.MachineLevel);
        command.Parameters.AddWithValue("$oldEndurance", before.Endurance);
        command.Parameters.AddWithValue("$experience", after.Experience);
        command.Parameters.AddWithValue("$machine", after.MachineLevel);
        command.Parameters.AddWithValue("$endurance", after.Endurance);
        if (command.ExecuteNonQuery() != 1) return false;
        var seen = new HashSet<ushort>();
        foreach (var progress in change.Practice)
        {
            if (before.Job != 1 || progress.Expected == 0 || progress.Remaining != 0 || !seen.Add(progress.Quest))
                throw new ArgumentException("Invalid expert practice transition");
            command.Parameters.Clear();
            command.CommandText = """
                UPDATE character_quest SET remaining=0
                WHERE character_id=$character AND quest_id=$quest AND remaining=$expected
                  AND NOT EXISTS(SELECT 1 FROM character_finished_quest f
                    WHERE f.character_id=$character AND f.quest_id=$quest)
                """;
            command.Parameters.AddWithValue("$character", character);
            command.Parameters.AddWithValue("$quest", progress.Quest);
            command.Parameters.AddWithValue("$expected", progress.Expected);
            if (command.ExecuteNonQuery() != 1) return false;
        }
        return true;
    }
}
