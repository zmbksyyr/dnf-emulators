using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn110GroundInstance
{
    public static bool Valid(byte[] core, MailAttachment? instance) => instance == null ||
        (core.Length == 212 && instance.State != null && instance.State.AsSpan().SequenceEqual(core) &&
         instance.Item == BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(2)) &&
         instance.Item > 0 && instance.Item != uint.MaxValue && instance.Quantity > 0 &&
         instance.Sockets != null && instance.Auxiliary != null);

    // Native e4d260 rejects mismatched preserved item/state before allocation.
    public static void Require(byte[] core, MailAttachment? instance)
    {
        if (!Valid(core, instance)) throw new InvalidDataException("Ground instance differs from its frozen core");
    }

    public static MailAttachment Copy(MailAttachment instance) => instance with
    {
        State = instance.State.ToArray(), Sockets = instance.Sockets.ToArray(),
        Auxiliary = instance.Auxiliary.ToArray(), Fusion = instance.Fusion?.ToArray()
    };

    public static MailAttachment? Resolve(byte[] core, MailAttachment? instance,
        IEnumerable<MailAttachment> frozen)
    {
        Require(core, instance);
        if (instance != null) return instance;
        // Old ledgers kept only the core, but these runs also retained their
        // prepared award. Recover only when that award identifies one instance.
        var candidates = frozen.Where(i => i.State.AsSpan().SequenceEqual(core))
            .GroupBy(Fingerprint, StringComparer.Ordinal).Select(g => g.First()).Take(2).ToArray();
        if (candidates.Length > 1)
            throw new InvalidDataException("Ambiguous legacy ground instance; retain the drop");
        if (candidates.Length == 0) return null;
        Require(core, candidates[0]);
        return Copy(candidates[0]);
    }

    public static string Fingerprint(MailAttachment instance) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(instance)));

    public static string Fingerprint(byte[] core, MailAttachment? instance)
    {
        Require(core, instance);
        // Newly frozen drops must carry the complete instance. Existing old
        // checkpoints remain readable but cannot masquerade as newly frozen loot.
        return instance == null ? "legacy:" + Convert.ToHexString(core) : Fingerprint(instance);
    }

    public static bool Matches(byte[] core, MailAttachment? instance,
        Cn115Inventory.GroundPickup grant, short slot)
    {
        if (instance == null) return Cn115GroundPickupValidation.Matches(core, grant, slot);
        if (!Valid(core, instance) || slot != grant.Slot) return false;
        var plan = grant.Plan;
        if (plan.NewItems.Length + plan.Updates.Length == 0 ||
            (!plan.NewItems.Any(d => d.Address.Slot == slot) && !plan.Updates.Any(u => u.Before.Address.Slot == slot)))
            return false;
        bool State(byte[] state) => state.Length == 212 &&
            state.AsSpan(2, 4).SequenceEqual(core.AsSpan(2, 4)) &&
            state.AsSpan(10).SequenceEqual(core.AsSpan(10));
        bool Extra(byte[] sockets, byte[] auxiliary, byte[]? fusion, uint suffix) =>
            sockets.AsSpan().SequenceEqual(instance.Sockets) && auxiliary.AsSpan().SequenceEqual(instance.Auxiliary) &&
            (fusion == null) == (instance.Fusion == null) &&
            (fusion == null || fusion.AsSpan().SequenceEqual(instance.Fusion)) && suffix == instance.AvatarSuffix;
        if (plan.NewItems.Any(d => d.Item != instance.Item || !State(d.State) ||
                !Extra(d.Sockets, d.Auxiliary, d.Fusion, d.AvatarSuffix)) ||
            plan.Updates.Any(u => u.Before.Item != instance.Item || !State(u.Before.State) || !State(u.After) ||
                !Extra(u.Before.Sockets, u.Before.Auxiliary, u.Before.Fusion, u.Before.AvatarSuffix))) return false;
        ulong quantity = 0;
        foreach (var added in plan.NewItems) quantity += BinaryPrimitives.ReadUInt32LittleEndian(added.State.AsSpan(6));
        foreach (var update in plan.Updates)
        {
            uint before = BinaryPrimitives.ReadUInt32LittleEndian(update.Before.State.AsSpan(6));
            uint after = BinaryPrimitives.ReadUInt32LittleEndian(update.After.AsSpan(6));
            if (after <= before) return false;
            quantity += after - before;
        }
        uint original = BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(6));
        return original != 0 ? quantity == original :
            quantity == 0 && plan.Updates.Length == 0 && plan.NewItems.Length == 1 && instance.Quantity == 1;
    }
}
