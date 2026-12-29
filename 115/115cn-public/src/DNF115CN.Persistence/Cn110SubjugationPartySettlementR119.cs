using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteCharacterStore
{
    /// <summary>
    /// Commits the common Anton/Luke party clear as one roster transaction.
    /// Every frozen member receives an independent dungeon receipt and XP
    /// update; retries return the caller's existing receipt.  Only the caller's
    /// quest rows are changed because no evidence says a helper completes the
    /// leader's personal quests.
    /// </summary>
    public DungeonSettlementResult? SettleSubjugationParty(Cn110OrdinaryTime? timing,
        long account, long character, string run, uint dungeon,
        Func<CharacterRecord, long, DungeonExperienceGrant> calculate,
        IReadOnlyList<DungeonQuestProgress> quests, SubjugationProgress progress)
    {
        progress.Validate();
        SubjugationSeat[] roster = progress.EntryRoster ?? throw new ArgumentException("Party roster required");
        if (!Guid.TryParseExact(run, "N", out Guid parsed) || parsed == Guid.Empty || dungeon == 0 ||
            quests.Select(q => q.Quest).Distinct().Count() != quests.Count ||
            quests.Any(q => q.Expected == 0 || q.Remaining >= q.Expected) ||
            !roster.Any(s => s.Account == account && s.Character == character))
            throw new ArgumentException("Invalid subjugation party settlement");

        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        string content = progress.Content == "subjugation:anton"
            ? "subjugation-party:anton" : "subjugation-party:luke";

        var characters = new Dictionary<long, CharacterRecord>();
        var existing = new Dictionary<long, uint>();
        foreach (SubjugationSeat seat in roster)
        {
            using SqliteCommand read = Statement(db, tx,
                $"SELECT {Columns} FROM character WHERE account_id=$a AND character_id=$c",
                ("$a", seat.Account), ("$c", seat.Character));
            using SqliteDataReader row = read.ExecuteReader();
            if (!row.Read()) return null;
            characters.Add(seat.Character, Read(row));
            row.Close();
            using SqliteCommand receipt = Statement(db, tx, """
                SELECT dungeon_id,experience FROM character_dungeon_run
                WHERE character_id=$c AND run_id=$r
                """, ("$c", seat.Character), ("$r", run));
            using SqliteDataReader prior = receipt.ExecuteReader();
            if (prior.Read())
            {
                if (prior.GetInt64(0) != dungeon) return null;
                existing.Add(seat.Character, checked((uint)prior.GetInt64(1)));
            }
        }
        if (existing.Count != 0)
        {
            if (existing.Count != roster.Length || !existing.TryGetValue(character, out uint replay)) return null;
            return new DungeonSettlementResult(characters[character], replay, Applied: false);
        }
        using (SqliteCommand owned = Statement(db, tx, """
            SELECT count(*) FROM special_dungeon_member m
            JOIN special_dungeon_run r USING(run_id)
            WHERE r.run_id=$r AND r.content=$content AND r.closed=0 AND m.active=1
            """, ("$r", run), ("$content", content)))
            if (Convert.ToInt32(owned.ExecuteScalar()) != roster.Length) return null;

        foreach (DungeonQuestProgress quest in quests)
        {
            using SqliteCommand update = Statement(db, tx, """
                UPDATE character_quest SET remaining=$next
                WHERE character_id=$c AND quest_id=$q AND remaining=$before
                """, ("$c", character), ("$q", quest.Quest),
                ("$before", quest.Expected), ("$next", quest.Remaining));
            if (update.ExecuteNonQuery() != 1) return null;
        }

        var grants = new Dictionary<long, DungeonExperienceGrant>();
        foreach (SubjugationSeat seat in roster)
        {
            CharacterRecord current = characters[seat.Character];
            using SqliteCommand explorer = Statement(db, tx,
                "SELECT COALESCE(SUM(experience),0) FROM account_explorer_contribution WHERE account_id=$a",
                ("$a", seat.Account));
            DungeonExperienceGrant grant = calculate(current, Convert.ToInt64(explorer.ExecuteScalar()));
            if (grant.Level < current.Level) throw new ArgumentException("Settlement cannot lower level");
            long total = checked(current.Experience + grant.Experience);
            using SqliteCommand settle = Statement(db, tx, """
                INSERT INTO character_dungeon_run(character_id,run_id,dungeon_id,experience)
                VALUES($c,$r,$d,$e);
                UPDATE character SET experience=$total,level=$level
                WHERE account_id=$a AND character_id=$c AND experience=$before AND level=$old;
                """, ("$a", seat.Account), ("$c", seat.Character), ("$r", run),
                ("$d", dungeon), ("$e", grant.Experience), ("$total", total),
                ("$level", grant.Level), ("$before", current.Experience), ("$old", current.Level));
            if (settle.ExecuteNonQuery() != 2) return null;
            grants.Add(seat.Character, grant);
            factory.PlayTasks?.Record(db, tx, seat.Account, seat.Character, PlayGoalR28.Clear,
                timing is { Milliseconds: > 0 and <= 180000 });
        }
        if (timing != null)
        {
            using SqliteCommand timed = Statement(db, tx, string.Empty,
                ("$c", character), ("$r", run), ("$d", dungeon));
            timing.Save(timed);
        }
        if (!Cn110SubjugationStore.Advance(db, tx, account, character, progress)) return null;
        factory.PlayTasks?.RecordSubjugationMist(db, tx, account, character, progress);

        using (SqliteCommand finish = Statement(db, tx, """
            UPDATE special_dungeon_run SET revision=revision+1
            WHERE run_id=$r AND content=$content AND closed=0
              AND EXISTS(SELECT 1 FROM special_dungeon_receipt
                WHERE run_id=$r AND operation_key='party-entry')
            """, ("$r", run), ("$content", content)))
            if (finish.ExecuteNonQuery() != 1) return null;
        byte[] settlementHash = SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{run}|{dungeon}|{progress.Content}|{progress.Day}|{progress.Stage}"));
        using (SqliteCommand receipt = Statement(db, tx, """
            INSERT INTO special_dungeon_receipt(run_id,operation_key,request_hash,revision,response)
            SELECT $r,'party-settlement',$hash,revision,X'01'
            FROM special_dungeon_run WHERE run_id=$r AND closed=0
            """, ("$r", run), ("$hash", settlementHash)))
            if (receipt.ExecuteNonQuery() != 1) return null;

        tx.Commit();
        DungeonExperienceGrant actorGrant = grants[character];
        CharacterRecord actor = characters[character];
        return new DungeonSettlementResult(actor with
        {
            Experience = checked(actor.Experience + actorGrant.Experience),
            Level = actorGrant.Level
        }, actorGrant.Experience, Applied: true);
    }

    private static SqliteCommand Statement(SqliteConnection db, SqliteTransaction tx, string sql,
        params (string Name, object Value)[] values)
    {
        SqliteCommand command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        foreach ((string name, object value) in values) command.Parameters.AddWithValue(name, value);
        return command;
    }
}
