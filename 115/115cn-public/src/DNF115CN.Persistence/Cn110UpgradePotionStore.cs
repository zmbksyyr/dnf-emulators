#nullable enable
using System;
using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record Cn110UpgradePotionEffect(byte Mode, uint Item, int Group, int Bonus, int Duration, long Until)
{
    internal string Key => FormattableString.Invariant($"upgrade-potion:{Mode}:{Item}:{Group}:{Bonus}:{Duration}");
}
public sealed record Cn110UpgradePotionCheck(byte Mode, long Now, Cn110UpgradePotionEffect? Effect);

public sealed partial class SqliteInventoryStore
{
    public Cn110UpgradePotionCheck UpgradePotion(long account, long character, byte mode, long now)
    {
        using var db = factory.Open();
        return new(mode, now, ReadUpgradePotion(db, null, account, character, mode, now));
    }

    private static Cn110UpgradePotionEffect? ReadUpgradePotion(SqliteConnection db, SqliteTransaction? tx,
        long account, long character, byte mode, long now)
    {
        using var c = db.CreateCommand();
        c.Transaction = tx;
        c.CommandText = "SELECT cooldown_key,until_ms FROM character_item_cooldown JOIN character USING(character_id) WHERE account_id=$a AND character_id=$c AND cooldown_key GLOB $prefix AND until_ms>$now";
        c.Parameters.AddWithValue("$a", account);
        c.Parameters.AddWithValue("$c", character);
        c.Parameters.AddWithValue("$prefix", FormattableString.Invariant($"upgrade-potion:{mode}:*"));
        c.Parameters.AddWithValue("$now", now);
        using var rows = c.ExecuteReader();
        if (!rows.Read()) return null;
        string[] fields = rows.GetString(0).Split(':');
        if (fields.Length != 6 || !uint.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out uint item)
            || !int.TryParse(fields[3], NumberStyles.None, CultureInfo.InvariantCulture, out int group)
            || !int.TryParse(fields[4], NumberStyles.None, CultureInfo.InvariantCulture, out int bonus) || bonus is < 1 or > 100000
            || !int.TryParse(fields[5], NumberStyles.None, CultureInfo.InvariantCulture, out int duration) || duration <= 0)
            throw new InvalidDataException("Invalid active upgrade potion");
        long until = rows.GetInt64(1);
        if (until - duration > now || rows.Read()) throw new InvalidDataException("Overlapping upgrade effects or future start");
        return new(mode, item, group, bonus, duration, until);
    }

    private static bool ActivateUpgradePotion(SqliteConnection db, SqliteTransaction tx, long account, long character,
        Cn110UpgradePotionEffect effect, InventoryUseCooldown? cooldown, InventoryItemRecord source)
    {
        if (effect.Mode > 1 || effect.Item != source.Item || source.Address.Space != 0 || effect.Duration <= 0 ||
            effect.Bonus is < 1 or > 100000 || effect.Group < 0 || cooldown == null ||
            cooldown.Key != FormattableString.Invariant($"group:{effect.Group}") || cooldown.UntilMilliseconds != effect.Until ||
            effect.Until - effect.Duration != cooldown.NowMilliseconds ||
            ReadUpgradePotion(db, tx, account, character, effect.Mode, cooldown.NowMilliseconds) != null) return false;
        using var c = db.CreateCommand();
        c.Transaction = tx;
        if (effect.Item is 490001533 or 490001534)
        {
            c.CommandText = "SELECT 1 FROM cn110_guild_member_r28 JOIN character USING(character_id) WHERE account_id=$owner AND character_id=$member";
            c.Parameters.AddWithValue("$owner", account);
            c.Parameters.AddWithValue("$member", character);
            if (c.ExecuteScalar()==null) return false;
        }
        // The old row can be removed only after its deadline. Rollback restores both rows and the item.
        c.CommandText = "DELETE FROM character_item_cooldown WHERE character_id=$c AND cooldown_key GLOB $prefix AND until_ms<=$now; INSERT INTO character_item_cooldown(character_id,cooldown_key,until_ms) VALUES($c,$key,$end)";
        c.Parameters.AddWithValue("$c", character);
        c.Parameters.AddWithValue("$prefix", FormattableString.Invariant($"upgrade-potion:{effect.Mode}:*"));
        c.Parameters.AddWithValue("$now", cooldown.NowMilliseconds);
        c.Parameters.AddWithValue("$key", effect.Key);
        c.Parameters.AddWithValue("$end", effect.Until);
        c.ExecuteNonQuery();
        return true;
    }
}
