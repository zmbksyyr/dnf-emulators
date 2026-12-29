#nullable enable
using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record MainMissionWarp(int Point, CharacterLocation Source, CharacterLocation Destination);

public sealed partial class SqliteMainMissionStore
{
    // Compare the saved source inside the same transaction as the event, slots and weekly counters.
    private static void MoveToWarpPoint(SqliteConnection db,SqliteTransaction tx,long owner,long character,MainMissionWarp move)
    {
        var from=move.Source; var to=move.Destination;
        if(move.Point<0 || from.State!=to.State || from==to)throw new InvalidDataException("Invalid warp destination");
        using var q=db.CreateCommand();q.Transaction=tx;
        q.CommandText="""
            UPDATE character SET town_id=$town,area_id=$area,town_x=$x,town_y=$y
            WHERE account_id=$a AND character_id=$c AND town_id=$fromTown AND area_id=$fromArea
                AND town_x=$fromX AND town_y=$fromY AND town_state=$state
            """;
        q.Parameters.AddWithValue("$a",owner);q.Parameters.AddWithValue("$c",character);
        q.Parameters.AddWithValue("$fromTown",from.TownId);q.Parameters.AddWithValue("$fromArea",from.AreaId);
        q.Parameters.AddWithValue("$fromX",from.X);q.Parameters.AddWithValue("$fromY",from.Y);
        q.Parameters.AddWithValue("$state",from.State);q.Parameters.AddWithValue("$town",to.TownId);
        q.Parameters.AddWithValue("$area",to.AreaId);q.Parameters.AddWithValue("$x",to.X);q.Parameters.AddWithValue("$y",to.Y);
        if(q.ExecuteNonQuery()!=1)throw new InvalidDataException("World warp origin changed");
    }
}
