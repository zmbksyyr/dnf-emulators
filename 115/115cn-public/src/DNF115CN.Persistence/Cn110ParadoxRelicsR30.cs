#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110ParadoxStoreR25
{
    public const string RelicDdl = """
        CREATE TABLE IF NOT EXISTS cn110_paradox_relic_r30(
            account_id INTEGER PRIMARY KEY REFERENCES cn110_paradox_board_r25(account_id) ON DELETE CASCADE,
            held TEXT NOT NULL DEFAULT '' CHECK(length(held) <= 32),
            held1 TEXT NOT NULL DEFAULT '' CHECK(length(held1) <= 32),
            held2 TEXT NOT NULL DEFAULT '' CHECK(length(held2) <= 32),
            pending TEXT NOT NULL DEFAULT '' CHECK(length(pending)<=32),
            ticket INTEGER NOT NULL CHECK(ticket BETWEEN 1 AND 2147483647));
        """;
    internal const string AwardRelic = """
        INSERT INTO cn110_paradox_relic_r30(account_id,held,ticket) VALUES($a,$relic,1)
        ON CONFLICT(account_id) DO UPDATE SET
            held=CASE WHEN held='' AND pending='' THEN excluded.held ELSE held END,
            pending=CASE WHEN held='' AND pending='' THEN '' ELSE excluded.held END,
            ticket=ticket+1
        WHERE pending='' AND ticket<2147483647
        """;
    private const string DecideRelic = """
        UPDATE cn110_paradox_relic_r30 SET held=CASE WHEN $swap=1 THEN pending ELSE held END,pending=''
        WHERE account_id=$a AND ticket=$ticket AND pending<>''
        """;

    public sealed record RelicSnapshot(string Held, string Pending, int Ticket, string Held1 = "", string Held2 = "");

    internal static void EnsureRelicColumns(SqliteConnection db, SqliteTransaction? tx = null)
    {
        bool hasHeld1 = false, hasHeld2 = false;
        using (var info = db.CreateCommand())
        {
            info.Transaction = tx;
            info.CommandText = "PRAGMA table_info(cn110_paradox_relic_r30)";
            using var reader = info.ExecuteReader();
            while (reader.Read())
            {
                string col = reader.GetString(1);
                if (col == "held1") hasHeld1 = true;
                else if (col == "held2") hasHeld2 = true;
            }
        }
        if (!hasHeld1)
        {
            using var alter = db.CreateCommand();
            alter.Transaction = tx;
            alter.CommandText = "ALTER TABLE cn110_paradox_relic_r30 ADD COLUMN held1 TEXT NOT NULL DEFAULT ''";
            alter.ExecuteNonQuery();
        }
        if (!hasHeld2)
        {
            using var alter = db.CreateCommand();
            alter.Transaction = tx;
            alter.CommandText = "ALTER TABLE cn110_paradox_relic_r30 ADD COLUMN held2 TEXT NOT NULL DEFAULT ''";
            alter.ExecuteNonQuery();
        }
    }

    public RelicSnapshot? ReadRelic(long account, long character)
    {
        using var db = factory.Open();
        EnsureRelicColumns(db);
        using var q = db.CreateCommand();
        q.Parameters.AddWithValue("$a", account);
        q.Parameters.AddWithValue("$c", character);
        q.CommandText = """
            SELECT r.held, r.pending, r.ticket, r.held1, r.held2
            FROM cn110_paradox_relic_r30 r
            WHERE r.account_id=$a AND EXISTS(SELECT 1 FROM character WHERE account_id=$a AND character_id=$c)
            """;
        using var r = q.ExecuteReader();
        return r.Read() ? new RelicSnapshot(r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetString(3), r.GetString(4)) : null;
    }

    public string DecideRelicSlot(long account, long character, int slot)
    {
        var snap = ReadRelic(account, character);
        if (snap == null || string.IsNullOrEmpty(snap.Pending))
            return "当前没有待选择的遗物。";
        if (slot <= 0)
            return Relic(account, character, 'k', snap.Ticket);
        if (slot >= 3)
            return Relic(account, character, 'd', snap.Ticket);
        using var db = factory.Open();
        EnsureRelicColumns(db);
        using var tx = db.BeginTransaction(deferred: false);
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.Parameters.AddWithValue("$a", account);
        q.Parameters.AddWithValue("$c", character);
        q.CommandText = "SELECT 1 FROM character WHERE account_id=$a AND character_id=$c";
        if (q.ExecuteScalar() == null) throw new InvalidDataException("当前角色不可用。");
        q.Parameters.AddWithValue("$ticket", snap.Ticket);
        q.CommandText = slot == 1
            ? "UPDATE cn110_paradox_relic_r30 SET held1=pending,pending='' WHERE account_id=$a AND ticket=$ticket AND pending<>''"
            : "UPDATE cn110_paradox_relic_r30 SET held2=pending,pending='' WHERE account_id=$a AND ticket=$ticket AND pending<>''";
        if (q.ExecuteNonQuery() != 1)
            return "本次选择已失效，请重新查看 #pdx relic。";
        tx.Commit();
        return $"已将新遗物装备至第{slot + 1}遗物槽。";
    }

    internal static void ConsumeRelics(SqliteConnection db, SqliteTransaction tx, long account, IReadOnlyList<string> relicNames)
    {
        if (relicNames.Count == 0) return;
        EnsureRelicColumns(db, tx);
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.Parameters.AddWithValue("$a", account);
        q.CommandText = "SELECT held, held1, held2, pending FROM cn110_paradox_relic_r30 WHERE account_id=$a";
        string[] slots = ["", "", ""];
        string pending;
        using (var r = q.ExecuteReader())
        {
            if (!r.Read()) throw new InvalidDataException("所选遗物不存在或已消耗。");
            slots[0] = r.GetString(0);
            slots[1] = r.GetString(1);
            slots[2] = r.GetString(2);
            pending = r.GetString(3);
        }
        foreach (string req in relicNames)
        {
            int idx = Array.IndexOf(slots, req);
            if (idx < 0)
                throw new InvalidDataException("所选遗物不存在或已消耗。");
            slots[idx] = "";
        }
        if (string.IsNullOrEmpty(slots[0]) && string.IsNullOrEmpty(slots[1]) && string.IsNullOrEmpty(slots[2]) && string.IsNullOrEmpty(pending))
        {
            q.CommandText = "DELETE FROM cn110_paradox_relic_r30 WHERE account_id=$a";
            q.ExecuteNonQuery();
            return;
        }
        q.Parameters.AddWithValue("$h0", slots[0]);
        q.Parameters.AddWithValue("$h1", slots[1]);
        q.Parameters.AddWithValue("$h2", slots[2]);
        q.CommandText = "UPDATE cn110_paradox_relic_r30 SET held=$h0, held1=$h1, held2=$h2 WHERE account_id=$a";
        try
        {
            q.ExecuteNonQuery();
        }
        catch (SqliteException) when (string.IsNullOrEmpty(slots[0]))
        {
            // Legacy DB compatibility when pre-existing CHECK(length(held) BETWEEN 1 AND 32) rejects empty held0.
            string compact0 = !string.IsNullOrEmpty(slots[1]) ? slots[1] : slots[2];
            string compact1 = !string.IsNullOrEmpty(slots[1]) ? slots[2] : "";
            q.Parameters["$h0"].Value = compact0;
            q.Parameters["$h1"].Value = compact1;
            q.Parameters["$h2"].Value = "";
            q.ExecuteNonQuery();
        }
    }

    public string Relic(long account,long character,char verb,int ticket)
    {
        using var db=factory.Open();
        EnsureRelicColumns(db);
        using var tx=db.BeginTransaction(deferred:false);using var q=db.CreateCommand();
        q.Transaction=tx;q.Parameters.AddWithValue("$a",account);q.Parameters.AddWithValue("$c",character);
        q.CommandText="SELECT 1 FROM character WHERE account_id=$a AND character_id=$c";
        if (q.ExecuteScalar()==null) throw new InvalidDataException("当前角色不可用。");
        if(verb is 'k' or 'd')
        {
            if (TryReplayRelicR90(db,tx,account,character,verb,ticket,out string replay))
            {
                tx.Commit();
                return replay;
            }
            q.Parameters.AddWithValue("$ticket",ticket);
            q.CommandText="SELECT held,pending FROM cn110_paradox_relic_r30 WHERE account_id=$a AND ticket=$ticket AND pending<>''";
            string heldBefore,pendingBefore;
            using (var current=q.ExecuteReader())
            {
                if(!current.Read()) return "本次选择已失效，请重新查看 #pdx relic。";
                heldBefore=current.GetString(0);pendingBefore=current.GetString(1);
            }
            q.Parameters.AddWithValue("$swap",verb=='k'?1:0);
            q.CommandText=DecideRelic;
            if(q.ExecuteNonQuery()!=1) return "本次选择已失效，请重新查看 #pdx relic。";
            string response=verb=='k'?"已用新遗物替换持有遗物。":"已放弃新遗物，原有遗物保留。";
            SaveRelicReceiptR90(db,tx,account,character,verb,ticket,heldBefore,pendingBefore,
                verb=='k'?pendingBefore:heldBefore,response,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            tx.Commit();return response;
        }
        q.CommandText="SELECT held,pending,ticket,held1,held2 FROM cn110_paradox_relic_r30 WHERE account_id=$a";
        using var r=q.ExecuteReader();
        if(!r.Read()) return "尚无遗物，可在已揭示的遗物发掘地带通关取得。";
        string held=r.GetString(0),pending=r.GetString(1);int code=r.GetInt32(2);
        string held1=r.GetString(3),held2=r.GetString(4);
        string heldSummary = string.Join("/", new[] { held, held1, held2 }.Where(x => !string.IsNullOrEmpty(x)));
        if (string.IsNullOrEmpty(heldSummary)) heldSummary = "无";
        return pending.Length==0 ? $"持有遗物 {heldSummary}。" :
            $"持有 {heldSummary}，新获 {pending}。换取 #pdx k {code}，放弃新遗物 #pdx d {code}。";
    }
}
