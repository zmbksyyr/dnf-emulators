#nullable enable
using System;
using System.Buffers.Binary;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115LegacyHell
{
    public bool PayAtomicR380(CharacterRecord player, Prepared prepared,
        QuestAdventureState run, Cn115DungeonEntry selection, string rulesHash)
    {
        AdventureCheckpoint checkpoint = new(run.RunId, -1,
            run.CapturePaidDungeonR159(player.AccountId, player.Id,
                selection.Mode, selection.Practice, rulesHash));
        if (prepared.Payment.Materials.Length == 0)
            return prepared.Payment.Shared.Length == 0;
        EquipmentMaterialConsumption first = prepared.Payment.Materials[0];
        InventoryConsumption[] rest = prepared.Payment.Materials.Skip(1)
            .Select(material => new InventoryConsumption(material.Item, Remaining(material))).ToArray();
        return store.UseOnce(player.AccountId, player.Id, $"hell:{run.RunId}:entry",
            Convert.FromHexString(prepared.Profile.RequestHex), first.Item, Remaining(first),
            Array.Empty<InventoryGrant>(), new byte[] { 1 }, materials: rest,
            adventure: checkpoint, sharedMaterials: prepared.Payment.Shared) != null;

        static byte[]? Remaining(EquipmentMaterialConsumption debit)
        {
            uint current = BinaryPrimitives.ReadUInt32LittleEndian(debit.Item.State.AsSpan(6));
            if (current == debit.Count) return null;
            byte[] next = debit.Item.State.ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(next.AsSpan(6), current - debit.Count);
            return next;
        }
    }
}

public sealed partial class Cn115Wisdom
{
    public bool PayAtomicR380(CharacterRecord player, Prepared prepared,
        QuestAdventureState run, Cn115DungeonEntry selection, string rulesHash)
    {
        AdventureCheckpoint checkpoint = new(run.RunId, -1,
            run.CapturePaidDungeonR159(player.AccountId, player.Id,
                selection.Mode, selection.Practice, rulesHash));
        return store.EnhanceOnce(player.AccountId, player.Id,
            $"wisdom:{run.RunId}:entry", Convert.FromHexString(prepared.Profile.RequestHex),
            null, null, prepared.Payment.Materials, prepared.Payment.GoldBefore, 0,
            prepared.Payment.Shared, new byte[] { 1 }, fatigue: prepared.Fatigue,
            allowMaterialMetadata: true, adventureR380: checkpoint) != null;
    }
}
