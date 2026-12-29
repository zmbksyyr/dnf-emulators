#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>Current PVF monster cards with explicit, deterministic settlement policy.</summary>
public sealed class Cn115CardUpgradeRules(PvfContentStore content,
    Cn115LocalActivityCalendar? localCalendar=null, TimeProvider? time=null)
{
    public sealed record Plan(InventoryItemRecord Target, byte[] Replacement,
        IReadOnlyList<EquipmentMaterialConsumption> Materials, byte PreviousTier, byte Tier);

    public Plan Quote(CardUpgrade595Request request, IReadOnlyList<InventoryItemRecord> items)
    {
        if (request.Count is < 1 or > 4 || request.TargetSlot is < 9 or > (ushort)short.MaxValue
            || request.MaterialWords.Any(s => s is < 9 or > (ushort)short.MaxValue || s == request.TargetSlot)
            || request.MaterialWords.Distinct().Count() != request.Count)
            throw new InvalidDataException("Invalid monster-card coordinates");
        var now=(time??TimeProvider.System).GetUtcNow();
        InventoryItemRecord Require(ushort slot) => items.SingleOrDefault(x => x.Address == new ItemAddress(0, (short)slot))
            ?? throw new InvalidDataException("Monster card missing");
        (PvfEnchantmentRules.Card Card, int Rarity) Definition(InventoryItemRecord row)
        {
            if (row.State.Length != 212 || row.State[10] != 0 || row.Sockets.Length != 0
                || row.Auxiliary.Length != 0 || row.Fusion is { Length: > 0 } || row.AvatarSuffix != 0
                || BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(2)) != row.Item
                || BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(6)) == 0)
                throw new InvalidDataException("Unsupported monster-card instance");
            var source = content.FindStackable(row.Item) ?? throw new InvalidDataException("Current monster-card definition missing");
            var inventory = PvfStackableInventoryRules.Read(source);
            if (inventory.AccountCommon || inventory.AccountInventory)
                throw new InvalidDataException("Unsupported monster-card inventory domain");
            if (localCalendar is null ? inventory.ExpirationLocal.HasValue
                : localCalendar.IsItemExpired(row.State,inventory.ExpirationLocal,now))
                throw new InvalidDataException("Monster card is not valid for this time policy");
            var card = PvfEnchantmentRules.ReadCard(source);
            var rarity = PvfEnchantmentRules.Values(source.Sections, "[rarity]");
            if (rarity.Length != 1 || !rarity[0].TryGetInt32(out int value) || value is < 0 or > 7
                || !card.Tiers.Select(t => (int)t.Index).SequenceEqual(Enumerable.Range(0, card.Tiers.Count)))
                throw new InvalidDataException("Unsupported monster-card tier or rarity table");
            return (card, value);
        }
        var target = Require(request.TargetSlot); var definition = Definition(target);
        byte current = target.State[18];
        if (BinaryPrimitives.ReadUInt32LittleEndian(target.State.AsSpan(6)) != 1
            || !definition.Card.Tiers.Any(t => t.Index == current)
            || !definition.Card.Tiers.Any(t => t.Index == current + 1))
            throw new InvalidDataException("Target must be one upgradeable monster card");
        var materials = new List<EquipmentMaterialConsumption>();
        foreach (ushort slot in request.MaterialWords)
        {
            var material = Require(slot); var parsed = Definition(material);
            // SERVER_POLICY. Each distinct material contributes one ordinary tier-zero card of the same PVF rarity.
            if (parsed.Rarity != definition.Rarity || material.State[18] != 0)
                throw new InvalidDataException("Monster-card material rarity or tier mismatch");
            materials.Add(new(material, 1));
        }
        byte[] replacement = (byte[])target.State.Clone(); replacement[18] = checked((byte)(current + 1));
        // SERVER_POLICY. One authored tier per request, deterministic success, no gold charge and no stack splitting.
        return new(target, replacement, materials, current, replacement[18]);
    }
}
