#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115Inventory
{
    // Audited Script.pvf stackables. The effect expires with the PVF cooldown for these items.
    static readonly Dictionary<uint, (bool Quest, int Percent, int? MaximumLevel)> ExperiencePotions = new()
    {
        [10001262] = (false,200,null), [10012090] = (false,50,null), [10012123] = (false,100,null),
        [10304122] = (true,10,94), [10304435] = (true,10,94),
        // 115-era [exp bonus rate] potions (group 99, 1800000ms)
        [10405334] = (false,100,null),
        [490040629] = (false,100,114), [490040640] = (false,200,114),
        [490041515] = (false,100,114), [490041526] = (false,200,114),
        [490042754] = (false,100,114), [490042762] = (false,200,114)
    };

    public static bool IsExperiencePotion(uint item) => ExperiencePotions.ContainsKey(item);

    public int ExperiencePotionPercent(CharacterRecord character, bool quest)
    {
        if (character.IsOdyssey || quest && character.Level > 94) return 0;
        long now = store.Clock.GetUtcNow().ToUnixTimeMilliseconds();
        var timers = store.ItemUseCooldowns(character.AccountId, character.Id);
        return ExperiencePotions.Where(p => p.Value.Quest == quest &&
            (!p.Value.MaximumLevel.HasValue || character.Level <= p.Value.MaximumLevel.Value) &&
            timers.GetValueOrDefault(FormattableString.Invariant($"experience-potion:{p.Key}")) > now)
            .Select(p => p.Value.Percent).DefaultIfEmpty().Max();
    }

    public InventoryUseResult UseExperiencePotion(CharacterRecord owner, InventoryItemRecord source, PvfContentRecord definition,
        StackableUseCn115.Request request, string key, byte[] identity, DateTimeOffset at)
    {
        var (quest, percent, maxLevel) = ExperiencePotions[request.Item];
        var rule = PvfConsumableRules.Read(definition, ItemsNeverExpire);
        JsonElement[] Values(string tag) => Cn110ConsumableCompatibility.Values(definition, tag) ?? [];
        bool Ints(string tag, params int[] values)
        {
            var found = Values(tag);
            if (found.Length != values.Length) return false;
            for (int i = 0; i < values.Length; i++)
                if (found[i].ValueKind != JsonValueKind.Number || !found[i].TryGetInt32(out int v) || v != values[i]) return false;
            return true;
        }
        int group = quest ? 326 : 99;
        var rate = Values(quest ? "[quest exp bonus rate]" : "[exp bonus rate]");
        var duration = Values("[stat change duration]");
        var maxLevelValues = Values("[maximum level]");
        if (source.Item != request.Item || definition.Id != request.Item || source.Address.Space != 0 ||
            request.Space != 0 || source.Address.Slot != request.Slot || source.State.Length != 212 ||
            BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(2)) != source.Item ||
            owner.IsOdyssey || owner.Level < rule.MinimumLevel ||
            (maxLevel.HasValue ? (owner.Level > maxLevel.Value || !Ints("[maximum level]", maxLevel.Value)) : maxLevelValues.Length != 0) ||
            rule.Type != "[waste]" ||
            !rule.Jobs.SequenceEqual(new[]{"[all]"}) || rule.CooldownGroup != group ||
            rule.CooldownMilliseconds != 1800000 || duration.Length != 2 ||
            duration[0].ValueKind != JsonValueKind.Number || !duration[0].TryGetInt32(out int durationMs) || durationMs != 1800000 ||
            duration[1].ValueKind != JsonValueKind.String || duration[1].GetString() != "myself" ||
            rate.Length != 1 || rate[0].ValueKind != JsonValueKind.Number || !rate[0].TryGetDouble(out double rateValue) ||
            Math.Abs(rateValue * 100 - percent) > 0.001 ||
            !Ints("[effect maintenance]", 1,1,1,0) || !Ints("[cooltime maintenance]", 1,1,1) ||
            definition.Sections.TryGetProperty("[need material]", out _) ||
            quest && (owner.Level > 94 || !Ints("[maximum level]",94) || !Ints("[quest exp bonus rate limit level]",94) ||
                      !Ints("[disable level acceleration]",1) || Values("[action type]") is not [var action] ||
                      action.ValueKind != JsonValueKind.String || action.GetString() != "[quest_growth_drug]") ||
            Cn115ItemExpiration.IsExpired(source.State, rule.ExpirationLocal, at, ItemsNeverExpire))
            throw new InvalidDataException("Unsupported experience potion definition, owner or source");
        if (quest && !ItemsNeverExpire && BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(56)) is 0 or uint.MaxValue)
            throw new InvalidDataException("Timed quest potion has no issued expiration");
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6));
        if (count == 0 || quest && count != 1) throw new InvalidDataException("Invalid experience potion stack");
        byte[]? remaining = count == 1 ? null : source.State.ToArray();
        if (remaining != null) BinaryPrimitives.WriteUInt32LittleEndian(remaining.AsSpan(6),count - 1);
        long now = at.ToUnixTimeMilliseconds();
        return store.UseOnce(owner.AccountId,owner.Id,key,identity,source,remaining,[],StackableUseCn115.BuildSuccess(request),
            cooldown:new(FormattableString.Invariant($"group:{group}"),now,checked(now + rule.CooldownMilliseconds)), markExperiencePotion:true)
            ?? throw new InvalidDataException("Experience potion group active or inventory changed");
    }
}
