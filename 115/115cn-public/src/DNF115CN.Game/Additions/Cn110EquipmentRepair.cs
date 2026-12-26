#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public static class Cn110EquipmentRepair
{
    public sealed record Request(byte Space, short Slot, byte ConsumableSpace, short ConsumableSlot,
        ushort Mode, bool Quick, byte Option, ItemAddress[] Excluded, byte[] Identity);

    // Native RVA16feda0; the item list is excluded from all-items repair.
    public static Request Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length < 11) throw new InvalidDataException("Missing repair request");
        int count = body[10], length = checked(11 + count * 3);
        if (body.Length < length || body.Length > (length + 15) / 16 * 16 + 16)
            throw new InvalidDataException("Invalid repair request size");
        var excluded = new ItemAddress[count];
        for (int at = 0; at < count; at++) excluded[at] = new(body[11 + at * 3],
            BinaryPrimitives.ReadInt16LittleEndian(body.Slice(12 + at * 3)));
        return new(body[0], BinaryPrimitives.ReadInt16LittleEndian(body.Slice(1)), body[3],
            BinaryPrimitives.ReadInt16LittleEndian(body.Slice(4)), BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(6)),
            body[8] != 0, body[9], excluded, body[..length].ToArray());
    }

    public static byte[] Success(uint gold, Request request)
    {
        byte[] body = new byte[(15 + request.Excluded.Length * 3 + 15) / 16 * 16]; body[0] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1), gold); body[5] = request.Space;
        BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(6), request.Slot);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(8), request.Mode); body[11] = request.ConsumableSpace;
        BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(12), request.ConsumableSlot); body[14] = checked((byte)request.Excluded.Length);
        for (int at = 0; at < request.Excluded.Length; at++)
        {
            body[15 + at * 3] = request.Excluded[at].Space;
            BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(16 + at * 3), request.Excluded[at].Slot);
        }
        return body;
    }

    public static byte[] Failure(ushort error)
    {
        byte[] result = new byte[16]; BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(1), error); return result;
    }

    private static readonly HashSet<string> CouponMetadata = new(StringComparer.Ordinal)
    {
        "[action type]", "[icon marks]", "[item category]", "[impossible contents]", "[purchase limit]",
        "[need material]", "[action usable place]", "[usable period]", "[sell date limit item]",
        "[able expire by em]", "[seria welcome]", "[possible events]", "[event id]", "[attr]"
    };

    public static PvfConsumableRules.Rule ValidateCoupon(PvfContentRecord script, InventoryItemRecord coupon,
        CharacterRecord character, Cn115Inventory inventory, bool inDungeon, int? dungeonId, DateTimeOffset now)
    {
        if (coupon.State.Length != 212
            || BinaryPrimitives.ReadUInt32LittleEndian(coupon.State.AsSpan(2)) != coupon.Item
            || coupon.Sockets.Length != 0
            || coupon.Auxiliary.Length != 0
            || (coupon.Fusion != null && coupon.Fusion.Length > 0)
            || coupon.State[109] != 0
            || BinaryPrimitives.ReadUInt32LittleEndian(coupon.State.AsSpan(6)) == 0)
        {
            throw new InvalidDataException("Invalid or locked repair coupon instance");
        }
        if (!script.Sections.TryGetProperty("[action type]", out var action)
            || action.ValueKind != JsonValueKind.Array || action.GetArrayLength() != 1
            || action[0].ValueKind != JsonValueKind.Array || action[0].GetArrayLength() != 1
            || action[0][0].ValueKind != JsonValueKind.String || action[0][0].GetString() != "[repair coupon]")
        {
            throw new InvalidDataException("Item is not a repair coupon");
        }
        PvfConsumableRules.Rule rule = PvfConsumableRules.Read(script, inventory.ItemsNeverExpire);
        if (rule.Type != "[etc]"
            || rule.Package.Length != 0
            || rule.Hp != null || rule.Mp != null || rule.Cure != null || rule.Sanity != null
            || character.Level < rule.MinimumLevel
            || (rule.Jobs.Length != 0 && !rule.Jobs.Contains("[all]") && !rule.Jobs.Contains(inventory.JobToken(character)))
            || rule.UnhandledSections.Any(tag => !CouponMetadata.Contains(tag))
            || Cn115ItemExpiration.IsExpired(coupon.State, rule.ExpirationLocal, now, inventory.ItemsNeverExpire))
        {
            throw new InvalidDataException($"Repair coupon {coupon.Item} is ineligible or expired");
        }
        if (!inventory.ItemsNeverExpire && script.Sections.TryGetProperty("[usable period]", out _))
        {
            uint issuedExpiry = BinaryPrimitives.ReadUInt32LittleEndian(coupon.State.AsSpan(56));
            if (issuedExpiry == 0 || issuedExpiry == uint.MaxValue)
            {
                throw new InvalidDataException("Timed repair coupon has no issued expiration");
            }
        }
        if (script.Sections.TryGetProperty("[action usable place]", out var placeSection))
        {
            if (placeSection.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("Invalid repair coupon usable place");
            }
            string[] places = placeSection.EnumerateArray()
                .SelectMany(group => group.ValueKind == JsonValueKind.Array ? group.EnumerateArray() : throw new InvalidDataException("Invalid repair coupon usable place"))
                .Select(token => token.ValueKind == JsonValueKind.String ? token.GetString()! : throw new InvalidDataException("Invalid repair coupon usable place"))
                .ToArray();
            if (places.Length != 0)
            {
                bool allowed = inDungeon
                    ? places.Contains("[dungeon]")
                    : (places.Contains("[village]") || places.Contains("[seria room]"));
                if (!allowed)
                {
                    throw new InvalidDataException("Repair coupon cannot be used here");
                }
            }
        }
        if (rule.Dungeons.Length != 0 && (!dungeonId.HasValue || !rule.Dungeons.Contains(dungeonId.Value)))
        {
            throw new InvalidDataException("Repair coupon cannot be used in this dungeon");
        }
        return rule;
    }
}

public sealed class Cn110RepairPricing
{
    private readonly float normalRate, weapon115Rate;
    private readonly int quickPercent;
    private readonly float[] reinforcement, amplification;

    public Cn110RepairPricing(IReadOnlyList<PvfToken> parameters, IReadOnlyList<PvfToken> upgrade, IReadOnlyList<PvfToken> amplify)
    {
        normalRate = Single(parameters, "repair cost"); weapon115Rate = Single(parameters, "115lv weapon repair cost");
        quickPercent = PvfSpecialFields.Integer(parameters, "quick repair cost rate");
        if (quickPercent < 0) throw new InvalidDataException("Invalid quick repair rate");
        reinforcement = Rates(upgrade); amplification = Rates(amplify);
    }

    public static Cn110RepairPricing FromContent(PvfGameContent content)
    {
        // Resolve by the actual fields; CN resources can split parameter tables across these files.
        IReadOnlyList<PvfToken> parameters = content.Source.Read("etc/(r)serverparameter.etc");
        if (PvfSpecialFields.Field(parameters, "repair cost").Count == 0)
            parameters = content.Source.Read("etc/serverparameter_chn.etc");
        return new(parameters, content.Source.Read("etc/upgrade.etc"), content.Source.Read("etc/amplifyupgrade.etc"));
    }

    public uint Cost(PvfContentRecord script, byte[] core, bool quick)
    {
        if (core.Length != 212) throw new InvalidDataException("Invalid repair instance");
        uint maximum = Scalar(script, "[durability]");
        ushort current = BinaryPrimitives.ReadUInt16LittleEndian(core.AsSpan(11));
        if (maximum == 0 || current >= maximum) return 0;
        if ((sbyte)core[88] > 0) throw new InvalidDataException("Dynamic repair instance pricing is not yet supported");
        uint grade = OptionalScalar(script, "[grade]") ?? 1;
        uint price = OptionalScalar(script, "[repair price]") ?? PvfNpcShopCatalog.SaleValue(script);
        if (price == 0) return 0;
        var type = script.Sections.GetProperty("[equipment type]")[0];
        bool weapon115 = type.GetArrayLength() > 1 && type[1].ValueKind == JsonValueKind.Number && type[1].TryGetInt32(out int kind) &&
            (kind == 12 || kind == 24) && Scalar(script, "[minimum level]") >= 115;
        var enhancement = EquipmentEnhancementCn115.Read(core);
        float[] rates = enhancement.AmplifyType == 0 ? reinforcement : amplification;
        int baseValue = checked((checked((int)grade) + 5) * checked((int)price)) / 10;
        float cost = baseValue * (weapon115 ? weapon115Rate : normalRate) * ((maximum - current) / (float)maximum) * rates[enhancement.Reinforcement];
        if (quick) cost = cost * quickPercent * 0.01f;
        cost += 0.5f;
        if (!float.IsFinite(cost) || cost < 0 || cost >= 2147483648f)
            throw new InvalidDataException("Repair price outside native range");
        return checked((uint)cost);
    }

    private static uint? OptionalScalar(PvfContentRecord source, string name)
    {
        uint[]? values = PvfNpcShopCatalog.FindRootIntegers(source, name);
        return values is { Length: 1 } ? values[0] : null;
    }
    private static uint Scalar(PvfContentRecord source, string name)
    {
        uint[]? values = PvfNpcShopCatalog.FindRootIntegers(source, name);
        if (values == null || values.Length != 1) throw new InvalidDataException("Missing or invalid repair " + name);
        return values[0];
    }
    private static float Single(IReadOnlyList<PvfToken> source, string name)
    {
        var values = PvfSpecialFields.Field(source, name);
        if (values.Count != 1) throw new InvalidDataException("Invalid repair table " + name);
        return Number(values[0]);
    }
    private static float Number(PvfToken token)
    {
        float value = token.Kind == 0 ? token.Bits : token.Kind == 2 ? token.Single : float.NaN;
        if (!float.IsFinite(value) || value < 0) throw new InvalidDataException("Invalid repair multiplier");
        return value;
    }
    private static float[] Rates(IReadOnlyList<PvfToken> source)
    {
        float[] values = PvfSpecialFields.Field(source, "repair cost rate by upgrade level").Select(Number).ToArray();
        if (values.Length < 118) throw new InvalidDataException("Missing CN repair upgrade rates");
        return values;
    }
}
