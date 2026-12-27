using System;
using System.IO;

namespace DNF115CN.Persistence;

public sealed class Cn110RaidSequence(SqliteConnectionFactory factory)
{
    // Wire keys use a 16-bit local number and the server/channel pair. A committed reservation
    // survives restarts, including a crash between allocation and publication of the roster.
    public ushort Reserve(byte server, byte channel)
    {
        using var db = factory.Open();
        using var tx = db.BeginTransaction(deferred: false);
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS cn110_raid_sequence(
                server INTEGER NOT NULL, channel INTEGER NOT NULL, last_id INTEGER NOT NULL CHECK(last_id BETWEEN 1 AND 65534),
                PRIMARY KEY(server,channel));
            """;
        command.ExecuteNonQuery();
        command.CommandText = """
            INSERT INTO cn110_raid_sequence(server,channel,last_id) VALUES($s,$c,1)
            ON CONFLICT(server,channel) DO UPDATE SET last_id=last_id%65534+1 RETURNING last_id;
            """;
        command.Parameters.AddWithValue("$s", (int)server);
        command.Parameters.AddWithValue("$c", (int)channel);
        long id = command.ExecuteScalar() is long value ? value : throw new InvalidDataException("Missing raid key reservation");
        tx.Commit();
        return checked((ushort)id);
    }
}
