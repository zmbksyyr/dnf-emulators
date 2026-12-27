#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record Cn110CreatureNameChange(InventoryItemRecord Pet, CreatureState Before, byte[] Name);

public sealed partial class SqliteInventoryStore
{
    private static bool RenameCreature(SqliteConnection db, SqliteTransaction tx, long account, long character, Cn110CreatureNameChange edit)
    {
        if (edit.Name.Length > 19 || edit.Name.AsSpan().Contains((byte)0) || edit.Pet.Instance != edit.Before.Instance ||
            edit.Pet.Item != edit.Before.Item || edit.Pet.Address != new ItemAddress(3,26)) return false;
        using var cmd = SpecialStatement(db,tx,"""
            UPDATE item_creature SET name=$new WHERE account_id=$a AND instance_id=$i AND item_id=$item
            AND creature_key=$key AND name=$old AND experience=$xp
            AND EXISTS(SELECT 1 FROM character_item WHERE character_id=$c AND instance_id=$i
                AND space=3 AND slot=26 AND item_id=$item AND state=$state)
            """, ("$new",edit.Name), ("$a",account), ("$c",character), ("$i",edit.Pet.Instance),
            ("$item",(long)edit.Pet.Item), ("$key",(long)edit.Before.Key), ("$old",edit.Before.Name),
            ("$xp",(long)edit.Before.Experience), ("$state",edit.Pet.State));
        return cmd.ExecuteNonQuery() == 1;
    }
}
