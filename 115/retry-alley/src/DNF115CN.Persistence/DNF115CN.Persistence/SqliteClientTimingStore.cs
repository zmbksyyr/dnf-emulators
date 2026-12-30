#nullable enable
using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

/// <summary>Bounded durable current-client timing state: at most three rows per character.</summary>
public sealed class SqliteClientTimingStore(SqliteConnectionFactory factory)
{
    public const string Schema = """
CREATE TABLE IF NOT EXISTS client_timing_state(
 account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
 character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
 marker INTEGER NOT NULL CHECK(marker BETWEEN 1 AND 3),
 opaque_tag INTEGER NOT NULL CHECK(opaque_tag BETWEEN 0 AND 255),
 elapsed INTEGER NOT NULL CHECK(elapsed BETWEEN 0 AND 4294967295),
 min_elapsed INTEGER NOT NULL CHECK(min_elapsed BETWEEN 0 AND 4294967295),
 max_elapsed INTEGER NOT NULL CHECK(max_elapsed BETWEEN 0 AND 4294967295),
 samples INTEGER NOT NULL CHECK(samples BETWEEN 1 AND 2147483647),
 first_seen INTEGER NOT NULL, last_seen INTEGER NOT NULL,
 PRIMARY KEY(character_id,marker));
""";
    public sealed record State(byte Tag, uint Elapsed, uint Minimum, uint Maximum, int Samples, long First, long Last);

    public bool Record(long account, long character, byte tag, uint marker, uint elapsed, long now)
    {
        if (account <= 0 || character <= 0 || marker is < 1 or > 3 || now < 0)
            throw new InvalidDataException("Invalid client timing owner or marker");
        using var c = factory.Open();
        using var t = c.BeginTransaction();
        using var cmd = c.CreateCommand(); cmd.Transaction = t;
        cmd.CommandText = "SELECT COUNT(*) FROM character WHERE character_id=$c AND account_id=$a";
        cmd.Parameters.AddWithValue("$c", character); cmd.Parameters.AddWithValue("$a", account);
        if (Convert.ToInt32(cmd.ExecuteScalar()) != 1) throw new InvalidDataException("Timing owner mismatch");
        cmd.Parameters.AddWithValue("$m", (long)marker); cmd.Parameters.AddWithValue("$t", tag);
        cmd.Parameters.AddWithValue("$e", (long)elapsed); cmd.Parameters.AddWithValue("$n", now);
        // [SERVER_POLICY] A repeat of the latest identical observation is idempotent;
        // changed samples update one bounded aggregate, never an unbounded raw log.
        // Client timing is advisory only and cannot award gameplay state or currency.
        cmd.CommandText = """
INSERT INTO client_timing_state(account_id,character_id,marker,opaque_tag,elapsed,min_elapsed,max_elapsed,samples,first_seen,last_seen)
VALUES($a,$c,$m,$t,$e,$e,$e,1,$n,$n)
ON CONFLICT(character_id,marker) DO UPDATE SET
 opaque_tag=excluded.opaque_tag,elapsed=excluded.elapsed,
 min_elapsed=MIN(client_timing_state.min_elapsed,excluded.elapsed),
 max_elapsed=MAX(client_timing_state.max_elapsed,excluded.elapsed),
 samples=MIN(client_timing_state.samples+1,2147483647),
 last_seen=MAX(client_timing_state.last_seen,excluded.last_seen)
WHERE client_timing_state.account_id=excluded.account_id
 AND (client_timing_state.opaque_tag<>excluded.opaque_tag OR client_timing_state.elapsed<>excluded.elapsed);
""";
        bool changed = cmd.ExecuteNonQuery() == 1; t.Commit(); return changed;
    }
}
