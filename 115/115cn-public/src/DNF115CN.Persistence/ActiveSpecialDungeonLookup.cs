using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record ActiveSpecialDungeon(string RunId, string Content);

// Used sequentially by one dispatch. Each disposed reader ends its read transaction
// before another module can write or await. Results are never cached.
public sealed class ActiveSpecialDungeonLookup(SqliteConnectionFactory database) : IDisposable
{
    internal SqliteConnectionFactory Database => database;
    private SqliteConnection? connection;
    private SqliteCommand? command;

    internal ActiveSpecialDungeon? Find(long account, long character)
    {
        if (command is null)
        {
            connection = database.Open();
            command = connection.CreateCommand();
            command.CommandText = """
                SELECT r.run_id,r.content
                FROM special_dungeon_run r
                JOIN special_dungeon_member m USING(run_id)
                JOIN character c ON c.character_id=m.character_id AND c.account_id=m.account_id
                WHERE m.character_id=$character AND m.account_id=$account AND m.active=1
                """;
            command.Parameters.Add("$account", SqliteType.Integer);
            command.Parameters.Add("$character", SqliteType.Integer);
            command.Prepare();
        }
        command.Parameters[0].Value = account;
        command.Parameters[1].Value = character;
        using var row = command.ExecuteReader();
        return row.Read() ? new ActiveSpecialDungeon(row.GetString(0), row.GetString(1)) : null;
    }

    public void Dispose()
    {
        command?.Dispose();
        connection?.Dispose();
    }
}

public sealed partial class SqliteSpecialDungeonStore
{
    public ActiveSpecialDungeon? FindActive(long account, long character, ActiveSpecialDungeonLookup? lookup)
    {
        if (lookup?.Database == factory)
            return lookup.Find(account, character);
        using var single = new ActiveSpecialDungeonLookup(factory);
        return single.Find(account, character);
    }
}
