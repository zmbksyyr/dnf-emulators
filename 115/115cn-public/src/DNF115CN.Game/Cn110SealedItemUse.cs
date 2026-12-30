using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

internal static class Cn110SealedItemUse
{
    internal static byte[] Failure(ushort opcode, ushort error) => opcode switch
    {
        27 => RandomBoxCn115.Failure(error),
        208 or 1122 => SealingRemovalCn115.Failure(error),
        2040 => DanjinJarCn115.Failure(error),
        _ => throw new ArgumentOutOfRangeException(nameof(opcode))
    };

    internal static bool WithoutKey(SealingRemovalCn115.Request request, InventoryItemRecord source,
        IReadOnlyList<(uint Item, uint Count)> costs)
    {
        return costs.Count == 1 && costs[0] == (source.Item, request.Count)
            && (request.Item == null || request.Item == source.Item)
            && BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6)) >= request.Count;
    }

    internal static Cn115StackGrantPlanner.Plan AllocateJar(Cn115ContentRewards rewards,
        IReadOnlyList<InventoryItemRecord> stored, IReadOnlyList<(uint Item, uint Count)> rolls,
        CharacterRecord owner, int avatarLastSlot, string key, out SpecialDungeonMail? mail)
    {
        var selections = rolls.Select(row => new PvfContentRewardRecipe.Selection(row.Item, row.Count, null)).ToArray();
        var frozen = rewards.ResolveSelections(selections, "lucky-jar", Random.Shared, owner);
        var result = rewards.AllocateWithMail(stored, frozen, avatarLastSlot)
            ?? throw new InvalidDataException("Cannot deliver lucky jar rewards");
        if (result.Direct.Gold != 0) throw new InvalidDataException("Unexpected lucky jar gold");
        mail = null;
        if (result.Mail.Length > 0)
        {
            var identity = SHA256.HashData(Encoding.UTF8.GetBytes($"lucky-jar:{owner.Id}:{key}"));
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            mail = new SpecialDungeonMail(new Guid(identity.AsSpan(0, 16)), "土罐", now, checked(now + 30L * 86400), result.Mail);
        }
        return result.Direct.Inventory;
    }

    internal sealed record Snapshot(IReadOnlyList<InventoryItemRecord> Items, long Gold, IReadOnlyDictionary<uint, uint> Shared);

    internal static async Task<bool> SendChangesAsync(GameConnectionState connection, LogicalSession.IdentityStamp owner, Snapshot before, Snapshot after, CancellationToken ct)
    {
        if (before.Shared.Count != after.Shared.Count || before.Shared.Any(row =>
            !after.Shared.TryGetValue(row.Key, out var value) || row.Value != value)) return false;
        var previous = before.Items.ToDictionary(row => row.Address);
        var current = after.Items.ToDictionary(row => row.Address);
        var deltas = new List<(ItemAddress Address, byte[] Core)>();
        foreach (var address in previous.Keys.Union(current.Keys))
        {
            previous.TryGetValue(address, out var old);
            current.TryGetValue(address, out var row);
            if (old != null && row != null && old.Instance == row.Instance && old.State.AsSpan().SequenceEqual(row.State)
                && old.Sockets.AsSpan().SequenceEqual(row.Sockets) && old.Auxiliary.AsSpan().SequenceEqual(row.Auxiliary)
                && old.Fusion.AsSpan().SequenceEqual(row.Fusion) && old.AvatarSuffix == row.AvatarSuffix) continue;
            if (address.Space != 0 || address.Slot <= 0 || (row != null && (row.Sockets.Length > 0 || row.Auxiliary.Length > 0 ||
                row.Fusion is { Length: > 0 } || row.AvatarSuffix != 0))) return false;
            var core = row?.State;
            if (core == null)
            {
                core = new byte[212];
                BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2), uint.MaxValue);
            }
            deltas.Add((address, core));
        }
        if (before.Gold != after.Gold)
        {
            var core = new byte[212];
            BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(6), checked((uint)after.Gold));
            deltas.Add((new ItemAddress(0, 0), core));
        }
        foreach (var (address, core) in deltas)
        {
            if (!connection.Session.Owns(owner)) return false;
            var payload = WeiyangCraftCn115.Update(address.Space, address.Slot, core);
            var crypt = Cn115PacketCipher.Transform(connection.Cn115KeyMaterial!, 14, payload, encrypt: true);
            await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 14, crypt), "CN115 sealed item changed slot", ct);
        }
        return true;
    }
}

internal static class Cn110ShopItemWindows
{
    // Native B08F00 uses HK rollover, Monday-based week identifiers and yyyy-MM for monthly quotas.
    internal static string Window(int period, DateTimeOffset now)
    {
        var day = now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6);
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        return period switch
        {
            0 => "once",
            1 => "daily:" + day.ToString("yyyy-MM-dd", culture),
            101 => "weekly:" + day.AddDays(-((int)day.DayOfWeek + 6) % 7).ToString("yyyy-MM-dd", culture),
            102 => "monthly:" + day.ToString("yyyy-MM", culture),
            // CN 1.1.0 rename ticket (100902) uses period 90 alongside the rolling renamed_at cooldown check.
            90 => "days90:" + (DateOnly.FromDateTime(day.DateTime).DayNumber / 90).ToString(culture),
            _ => throw new InvalidDataException("Unverified purchase-limit period")
        };
    }
}
