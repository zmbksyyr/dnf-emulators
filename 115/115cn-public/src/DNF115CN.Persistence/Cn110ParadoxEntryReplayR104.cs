#nullable enable
using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110ParadoxBattleStoreR26
{
    private static Guid ReplayEntryTokenR104(SqliteConnection db, SqliteTransaction tx,
        long account, long character, int cell)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT token FROM cn110_paradox_progress_r26
            WHERE account_id=$account AND paid_cell=$cell
              AND CAST(substr(token,1,instr(token,':')-1) AS INTEGER)=$character;
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$cell", cell);
        string stored = Convert.ToString(q.ExecuteScalar()) ?? string.Empty;
        int separator = stored.IndexOf(':');
        if (separator <= 0 || separator != stored.LastIndexOf(':') ||
            !long.TryParse(stored.AsSpan(0, separator), out long owner) || owner != character ||
            !Guid.TryParseExact(stored.AsSpan(separator + 1), "N", out Guid token))
            throw new InvalidDataException("已付券节点令牌无效，请放弃后重新进场。");
        return token;
    }
}
