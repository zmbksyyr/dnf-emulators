#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn110EquipmentRepairHandler(ICharacterStore characters, SqliteInventoryStore items, Cn115Inventory inventory,
    Func<Cn110RepairPricing> pricingFactory, IProtocolLog log, IGameMessageHandler? automatic = null) : IGameMessageHandler
{
    private sealed class RepairFailure(ushort status, string message) : Exception(message)
    { public ushort Status { get; } = status; }
    private readonly string instance = Guid.NewGuid().ToString("N");
    private readonly Lazy<Cn110RepairPricing> pricing = new(pricingFactory);
    public byte Category => 1;
    public ushort OpCode => 23;

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var stamp = connection.Session.ReadIdentity();
        if (stamp.State != SessionState.CharacterSelected || stamp.Account is not long account || stamp.Character is not long id ||
            connection.Cn115KeyMaterial is not { Length: 334 } keys || frame.Length is < 29 or > 813) return;
        var character = characters.Find(account, id); if (character == null) return;
        byte[] result;
        try
        {
            byte[] body = Cn115PacketCipher.Transform(keys, 23, frame.Span.Slice(13), false);
            if (DevilRepairCn115.IsAutomatic(body) && automatic != null)
            {
                await automatic.HandleAsync(connection, frame, ct).ConfigureAwait(false); return;
            }
            var request = Cn110EquipmentRepair.Parse(body);
            ushort sequenceR360 = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
            string key = Cn110EquipmentUtilityWireReplayR360.Repair(account, id, sequenceR360, request.Identity);
            var receipt = items.FindUse(account, id, key, request.Identity);
            if (receipt != null) result = receipt.Response;
            else
            {
                if (request.Mode != 0 || request.ConsumableSlot < -1)
                    throw new RepairFailure(19, "Unsupported repair mode or consumable");
                bool useCoupon = request.ConsumableSlot >= 0;
                if (request.Space is not (0 or 3)) throw new RepairFailure(22, "Unsupported repair inventory");
                if (useCoupon && (request.Slot < 0 || request.ConsumableSpace != 0 || request.ConsumableSlot < 3))
                    throw new RepairFailure(19, "Invalid repair coupon target or location");
                var owned = inventory.Items(character);
                InventoryItemRecord? coupon = null;
                InventoryUseCooldown? cooldown = null;
                if (useCoupon)
                {
                    coupon = owned.SingleOrDefault(i => i.Address == new ItemAddress(request.ConsumableSpace, request.ConsumableSlot))
                        ?? throw new RepairFailure(19, "Repair coupon does not exist");
                    var couponScript = inventory.Stackable(coupon.Item)
                        ?? throw new RepairFailure(19, "Missing repair coupon PVF");
                    bool inDungeon = connection.QuestAdventure != null || (connection.SceneEntrySent && !connection.TutorialReturnSent);
                    int? dungeonId = connection.QuestAdventure != null ? checked((int)connection.QuestAdventure.Profile.Id) : null;
                    DateTimeOffset now = items.Clock.GetUtcNow();
                    PvfConsumableRules.Rule couponRule = Cn110EquipmentRepair.ValidateCoupon(
                        couponScript, coupon, character, inventory, inDungeon, dungeonId, now);
                    if (couponRule.CooldownMilliseconds > 0)
                    {
                        long nowMs = now.ToUnixTimeMilliseconds();
                        string cdKey = couponRule.CooldownGroup is int group ? $"group:{group}" : $"item:{coupon.Item}";
                        cooldown = new(cdKey, nowMs, checked(nowMs + couponRule.CooldownMilliseconds));
                    }
                }
                var targets = request.Slot == -1 ? owned.Where(i => i.Address.Space == request.Space)
                    : owned.Where(i => i.Address == new ItemAddress(request.Space, request.Slot));
                if (request.Slot != -1 && (!targets.Any() || request.Space == 0 && request.Slot < 3))
                    throw new RepairFailure(22, "Repair target does not exist");
                bool quick = request.Quick || connection.QuestAdventure != null;
                var excluded = request.Excluded.ToHashSet(); var replacements = new List<EquipmentReplacement>(); uint cost = 0;
                foreach (var item in targets.Where(i => !excluded.Contains(i.Address)))
                {
                    var rule = inventory.Rule(item.Item);
                    if (rule?.Durability is not int maximum || maximum <= 0 || rule.Type.Contains("avatar", StringComparison.OrdinalIgnoreCase) ||
                        rule.Type == "[creature]" || item.State.Length != 212 ||
                        BinaryPrimitives.ReadUInt16LittleEndian(item.State.AsSpan(11)) >= maximum) continue;
                    if (!useCoupon)
                    {
                        var script = inventory.Equipment(item.Item) ?? throw new InvalidDataException("Missing repair equipment PVF");
                        cost = checked(cost + pricing.Value.Cost(script, item.State, quick));
                    }
                    byte[] repaired = item.State.ToArray();
                    BinaryPrimitives.WriteUInt16LittleEndian(repaired.AsSpan(11), checked((ushort)maximum));
                    replacements.Add(new(item, repaired));
                }
                if (replacements.Count == 0) throw new RepairFailure(190, "Equipment already fully repaired");
                uint gold = checked((uint)items.Gold(account, id));
                if (gold < cost) throw new RepairFailure(10, "Insufficient repair gold");
                if (!connection.Session.Owns(stamp)) return;
                result = Cn110EquipmentRepair.Success(gold - cost, request);
                EquipmentMaterialConsumption[] consumed = coupon != null ? [new(coupon, 1u)] : [];
                result = (items.EnhanceOnce(account, id, key, request.Identity, null, null, consumed, gold, cost, [], result,
                    cooldown: cooldown, replacements: replacements) ?? throw new RepairFailure(19, "Repair inventory or wallet changed")).Response;
                log.Write(ProtocolLogLevel.Info, "REPAIR", coupon != null
                    ? $"character={id} pieces={replacements.Count} coupon={coupon.Item} slot={coupon.Address.Slot}"
                    : $"character={id} pieces={replacements.Count} cost={cost}", connection.ConnectionId);
            }
        }
        catch (Exception ex) when (ex is RepairFailure or ArgumentException or InvalidDataException or SqliteException or OverflowException or FileNotFoundException)
        {
            result = Cn110EquipmentRepair.Failure(ex is RepairFailure failure ? failure.Status : (ushort)19);
            log.Write(ProtocolLogLevel.Warn, "REPAIR", "No repair: " + ex.Message, connection.ConnectionId);
        }
        if (!connection.Session.Owns(stamp)) return;
        await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 23, Cn115PacketCipher.Transform(keys, 23, result, true)),
            "CN115 equipment repair", ct).ConfigureAwait(false);
        await inventory.SendBagsAsync(connection, character, ct).ConfigureAwait(false);
        await inventory.RefreshAsync(connection, character, ct).ConfigureAwait(false);
    }
}
