#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

/// <summary>Entry-only participant of the ordinary fatigue + initial checkpoint transaction.</summary>
public sealed record TuningEntry(uint EventTicket, uint RegularTicket, uint Material, int TicketCount, int MaterialCount,
    int First, int Last, Func<InventoryItemRecord,bool> Eligible)
{
    internal bool Admit(SqliteConnection db, SqliteTransaction tx, long account, long character, string run,
        AdventureCheckpoint? checkpoint, bool replay)
    {
        if (checkpoint is not {ExpectedRevision:-1, Closed:false} || checkpoint.RunId != run || !Guid.TryParseExact(run,"N",out _) ||
            EventTicket != 490720109 || RegularTicket != 10419203 || Material != 10362429 || TicketCount != 3 || MaterialCount != 750 ||
            First < 1 || Last < First) return false;
        if (replay) return SqliteAdventureStore.Matches(db,tx,character,checkpoint);
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT 1 FROM character WHERE character_id=$c AND account_id=$a AND level>=115 AND tutorial_completed=1
            AND NOT EXISTS(SELECT 1 FROM character_dungeon_run WHERE character_id=$c AND run_id=$r)
            """;
        cmd.Parameters.AddWithValue("$c",character);
        cmd.Parameters.AddWithValue("$a",account);
        cmd.Parameters.AddWithValue("$r",run);
        if (cmd.ExecuteScalar() == null) return false;
        var session = new SqliteWindowActivityStore.Session(db,tx,character);
        // [SERVER_POLICY] Consume eligible event tickets first; fill the difference with regular epic tickets.
        int events = 0;
        foreach (var row in session.Inventory().Where(x => x.Item == EventTicket && x.State.Length == 212 &&
            x.Address.Space == 0 && x.Address.Slot >= First && x.Address.Slot <= Last && Eligible(x)))
        {
            uint units = BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(6));
            if (units is 0 or > int.MaxValue) return false;
            events += Math.Min(TicketCount-events,(int)units);
            if (events == TicketCount) break;
        }
        var items = new List<uint>(TicketCount+MaterialCount);
        items.AddRange(Enumerable.Repeat(EventTicket,events));
        items.AddRange(Enumerable.Repeat(RegularTicket,TicketCount-events));
        items.AddRange(Enumerable.Repeat(Material,MaterialCount));
        return session.Consume(items,First,Last,Eligible) && session.PaymentsStillValid();
    }
}
