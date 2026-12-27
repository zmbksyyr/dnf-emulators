#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110PlayTasksR28
{
    private static string TourOperationR61(PlayTaskCommandR28 cmd) =>
        cmd.Verb=="draw" ? $"draw:{cmd.Slot}" : $"redeem:{cmd.Slot}";

    private static bool TryRecoverTourReceiptR61(SqliteConnection db,SqliteTransaction tx,long account,long character,
        PlayTaskCommandR28 cmd,out (string Text,bool GoldChanged) receipt)
    {
        receipt=default;
        if (string.IsNullOrEmpty(cmd.Ticket)) return false;
        using var q=db.CreateCommand();
        q.Transaction=tx;
        q.Parameters.AddWithValue("$a",account);
        q.Parameters.AddWithValue("$c",character);
        q.Parameters.AddWithValue("$ticket",cmd.Ticket);
        q.Parameters.AddWithValue("$operation",TourOperationR61(cmd));
        q.CommandText="""
            SELECT response,gold_changed
            FROM cn110_forest_tour_receipt_r61
            WHERE account_id=$a AND character_id=$c AND request_ticket=$ticket AND operation=$operation
            """;
        using var r=q.ExecuteReader();
        if (!r.Read()) return false;
        receipt=(r.GetString(0),r.GetInt32(1)!=0);
        return true;
    }

    private static void SaveTourReceiptR61(SqliteConnection db,SqliteTransaction tx,long account,long character,
        PlayTaskCommandR28 cmd,string response,bool goldChanged,long now)
    {
        using var q=db.CreateCommand();
        q.Transaction=tx;
        q.Parameters.AddWithValue("$a",account);
        q.Parameters.AddWithValue("$c",character);
        q.Parameters.AddWithValue("$ticket",cmd.Ticket);
        q.Parameters.AddWithValue("$operation",TourOperationR61(cmd));
        q.Parameters.AddWithValue("$response",response);
        q.Parameters.AddWithValue("$gold",goldChanged ? 1 : 0);
        q.Parameters.AddWithValue("$now",now);
        q.CommandText="""
            INSERT INTO cn110_forest_tour_receipt_r61(account_id,character_id,request_ticket,operation,response,gold_changed,committed_at)
            VALUES($a,$c,$ticket,$operation,$response,$gold,$now)
            ON CONFLICT(account_id) DO UPDATE SET
              character_id=excluded.character_id,
              request_ticket=excluded.request_ticket,
              operation=excluded.operation,
              response=excluded.response,
              gold_changed=excluded.gold_changed,
              committed_at=excluded.committed_at
            """;
        if (q.ExecuteNonQuery()!=1) throw new InvalidOperationException("Forest tour receipt was not persisted");
    }

    private static void EnsureTourReceiptCharacterColumnR61(SqliteConnection db)
    {
        using var info=db.CreateCommand();
        info.CommandText="PRAGMA table_info(cn110_forest_tour_receipt_r61)";
        bool hasCharacterId=false;
        using (var reader=info.ExecuteReader())
        {
            while (reader.Read())
                if (string.Equals(reader.GetString(1),"character_id",StringComparison.OrdinalIgnoreCase))
                    hasCharacterId=true;
        }
        if (hasCharacterId) return;
        using var alter=db.CreateCommand();
        alter.CommandText="ALTER TABLE cn110_forest_tour_receipt_r61 ADD COLUMN character_id INTEGER NOT NULL DEFAULT 0";
        alter.ExecuteNonQuery();
    }
}
