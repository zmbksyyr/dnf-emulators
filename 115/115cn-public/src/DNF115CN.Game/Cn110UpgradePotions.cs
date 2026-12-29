#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn110UpgradePotions
{
    public const string Reinforce = "[item upgrad buff usual upgrade]";
    public const string Amplify = "[item upgrad buff amplify upgrade]";
    public static bool Matches(PvfContentRecord item) =>
        item.Sections.ValueKind == JsonValueKind.Object && item.Sections.TryGetProperty("[stackable type]", out var groups) &&
        groups.ValueKind == JsonValueKind.Array && groups.GetArrayLength() > 0 &&
        groups[0].ValueKind == JsonValueKind.Array && groups[0].GetArrayLength() > 0 &&
        groups[0][0].ValueKind == JsonValueKind.String && groups[0][0].GetString() is Reinforce or Amplify;

    static Cn110UpgradePotionEffect Read(PvfContentRecord item, PvfConsumableRules.Rule rule, long until)
    {
        var type = PvfStackableInventoryRules.Read(item);
        var duration = Values("[stat change duration]");
        if (type.Type is not (Reinforce or Amplify) || type.TypeParameters.Length != 1 ||
            type.TypeParameters[0] is < 1 or > 100000 || duration.Length != 2 || duration[0].ValueKind != JsonValueKind.Number ||
            !duration[0].TryGetInt32(out int ms) || ms < 1 || ms > int.MaxValue - 999 ||
            Text(duration[1]) != "myself" || rule.CooldownMilliseconds != ms || rule.CooldownGroup is not >= 0 ||
            !Integers("[effect maintenance]", 1,1,1,0) || !Integers("[cooltime maintenance]", 1,1,1))
            throw new InvalidDataException("Unverified upgrade potion effect or lifecycle");

        string[] place = Values("[action usable place]")
            .Where(v => item.Id is not (490706846 or 490707350) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out int code) || code != 0)
            .Select(Text).ToArray();
        if (!place.Contains("[village]") || place.Any(p => p is not ("[village]" or "[seria room]" or "[dont use assult]")) ||
            Values("[expert type]").Any(x => Text(x) != "[alchemist]") ||
            Values("[impossible contents]").Any(x => Text(x) is not ("charac cargo" or "gift" or "ban redeemitem")) ||
            Values("[item category]").Any(x => Text(x) is not ("using limit info" or "event" or "auction free")) ||
            rule.Hp != null || rule.Mp != null || rule.Cure != null || rule.Sanity != null || rule.Package.Length != 0 ||
            rule.Dungeons.Length != 0 || rule.ExcludedDungeons.Length != 0 || rule.ExclusiveDungeons.Length != 0 ||
            rule.UnhandledSections.Any(s => s is not ("[stat change duration]" or "[expert type]" or "[effect maintenance]" or
                "[cooltime maintenance]" or "[action usable place]" or "[action usable condition]" or "[item category]" or "[impossible contents]" or
                "[daily delete item]" or "[usable period]" or "[need material]" or "[icon marks]" or "[purchase limit]")))
            throw new InvalidDataException("Unverified upgrade potion restrictions");
        // The two guild items must retain their verified condition; other conditions stay closed.
        var conditions = Values("[action usable condition]");
        bool guildItem = rule.Item is 490001533 or 490001534;
        if (guildItem ? !(conditions is [var member] && Text(member)=="[guildmember]") :
            item.Sections.TryGetProperty("[action usable condition]",out _))
            throw new InvalidDataException("Unverified guild potion condition");
        foreach (var tag in new[] { "[daily delete item]", "[usable period]" })
            if (item.Sections.TryGetProperty(tag, out _) &&
                !(Values(tag) is [var v] && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int days) && days > 0))
                throw new InvalidDataException("Invalid upgrade potion item deadline");
        if (item.Sections.TryGetProperty("[need material]", out _))
        {
            var price = PvfNpcShopCatalog.FindRootIntegers(item, "[need material]");
            if (price == null || price.Length == 0 || price.Length % 2 != 0 || price.Chunk(2).Any(pair =>
                pair[0] is 0 or uint.MaxValue || pair[0] == item.Id || pair[1] == 0))
                throw new InvalidDataException("Invalid upgrade potion purchase price");
        }
        return new((byte)(type.Type == Reinforce ? 0 : 1), rule.Item, rule.CooldownGroup.Value, type.TypeParameters[0], ms, until);

        JsonElement[] Values(string tag) => Cn110ConsumableCompatibility.Values(item, tag) ?? [];
        bool Integers(string tag, params int[] expected)
        {
            var row = Values(tag);
            return row.Length == expected.Length && row.Select((v,i) => v.ValueKind == JsonValueKind.Number &&
                v.TryGetInt32(out int n) && n == expected[i]).All(x => x);
        }
        static string Text(JsonElement v) => v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    }

    public static InventoryUseResult Use(SqliteInventoryStore store, Cn115Inventory inventory, CharacterRecord character,
        StackableUseCn115.Request request, string key, byte[] identity, InventoryItemRecord source, PvfContentRecord item,
        bool town, DateTimeOffset at)
    {
        var rule = PvfConsumableRules.Read(item, inventory.ItemsNeverExpire);
        long now = at.ToUnixTimeMilliseconds();
        var effect = Read(item, rule, checked(now + rule.CooldownMilliseconds));
        if (!town || request.Space != 0 || request.Slot != source.Address.Slot || source.Address.Space != 0 || source.Item != request.Item ||
            source.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(2)) != rule.Item ||
            character.Level < rule.MinimumLevel || rule.Jobs.Length != 0 && !rule.Jobs.Contains("[all]") && !rule.Jobs.Contains(inventory.JobToken(character)) ||
            Cn115ItemExpiration.IsExpired(source.State, rule.ExpirationLocal, at, inventory.ItemsNeverExpire))
            throw new InvalidDataException("Upgrade potion owner, place, level, job or expiration");
        if (!inventory.ItemsNeverExpire && (item.Sections.TryGetProperty("[daily delete item]", out _) ||
            item.Sections.TryGetProperty("[usable period]", out _) || item.Sections.TryGetProperty("[fatiguetime monthly delete]", out _))
            && BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(56)) is 0 or uint.MaxValue)
            throw new InvalidDataException("Timed upgrade potion has no issued deadline");
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6));
        if (count == 0) throw new InvalidDataException("Empty upgrade potion");
        byte[]? remaining = count == 1 ? null : source.State.ToArray();
        if (remaining != null) BinaryPrimitives.WriteUInt32LittleEndian(remaining.AsSpan(6), count-1);
        return store.UseOnce(character.AccountId, character.Id, key, identity, source, remaining, [],
            StackableUseCn115.BuildSuccess(request), cooldown: new(FormattableString.Invariant($"group:{effect.Group}"), now, effect.Until),
            upgradePotion: effect) ?? throw new InvalidDataException("Upgrade potion effect, cooldown or inventory changed");
    }

    public static Cn110UpgradePotionCheck Snapshot(SqliteInventoryStore store, PvfContentStore stackables,
        CharacterRecord owner, byte mode, long now, bool permanent, PvfContentRecord? device = null)
    {
        var check = store.UpgradePotion(owner.AccountId, owner.Id, mode, now);
        if (check.Effect is not {} active) return check;
        var source = stackables.FindStackable(active.Item) ?? throw new InvalidDataException("Missing active upgrade potion PVF");
        if (Read(source, PvfConsumableRules.Read(source, permanent), active.Until) != active)
            throw new InvalidDataException("Active potion no longer matches PVF");
        if (device != null && PvfUpgradeTicket.Values(device, "[action type]") is [_,_,_,var bonus] &&
            bonus.GetInt32() != 0) throw new InvalidDataException("Active potion cannot stack with a bonus portable device");
        return check;
    }

    public static int Threshold(int chance, Cn110UpgradePotionCheck? check) =>
        Math.Min(100000, checked(chance + (check?.Effect?.Bonus ?? 0)));
}
