using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public static class Cn110CreatureFatigueStore
{
    // Called inside the fatigue transaction: old snapshot or switched creature rolls back the whole debit.
    public static bool Apply(SqliteConnection db, SqliteTransaction tx, SpecialDungeonOwner owner,
        CharacterFatigueConsumption quote)
    {
        var grant = quote.CreatureExperience;
        if (grant == null) return true;
        var item = grant.ExpectedItem;
        int expectedAmount = quote.CreatureExperienceAmount;
        if (expectedAmount <= 0 || grant.Amount != (uint)expectedAmount || item == null || item.Instance != grant.Instance ||
            item.Item != grant.Item || item.Address != new ItemAddress(3, 26))
            throw new ArgumentException("Invalid fatigue creature grant");
        using var command = db.CreateCommand(); command.Transaction = tx;
        command.CommandText = """
            SELECT EXISTS(SELECT 1 FROM character_item i JOIN character c USING(character_id)
              WHERE c.character_id=$c AND c.account_id=$a AND i.instance_id=$i AND i.item_id=$t
                AND i.space=3 AND i.slot=26 AND i.state=$state AND i.sockets=$sockets
                AND i.auxiliary=$aux AND i.fusion=$fusion)
            """;
        command.Parameters.AddWithValue("$a", owner.Account); command.Parameters.AddWithValue("$c", owner.Character);
        command.Parameters.AddWithValue("$i", item.Instance); command.Parameters.AddWithValue("$t", (long)item.Item);
        command.Parameters.AddWithValue("$state", item.State); command.Parameters.AddWithValue("$sockets", item.Sockets);
        command.Parameters.AddWithValue("$aux", item.Auxiliary); command.Parameters.AddWithValue("$fusion", item.Fusion ?? Array.Empty<byte>());
        return Convert.ToInt32(command.ExecuteScalar()) == 1 && SqliteCreatureStore.Award(db, tx, owner.Account, owner.Character, grant);
    }
}
