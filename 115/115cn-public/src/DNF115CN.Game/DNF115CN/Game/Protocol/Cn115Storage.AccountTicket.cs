#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115Storage
{
    public const uint UpgradeAccountCargoAction = 147;

    public StorageReceipt UpgradeAccountWithTicket(
        CharacterRecord character,
        EtcItemCn115.Request request,
        string key,
        byte[] identity,
        DateTimeOffset? now = null)
    {
        if (request.Action != UpgradeAccountCargoAction)
        {
            throw new InvalidDataException("Invalid account-cargo upgrade action");
        }
        if (request.SourceSpace != 0 || request.SourceSlot < 0 || request.TargetSpace != 0 || request.TargetSlot != 0)
        {
            throw new InvalidDataException("Invalid account-cargo upgrade ticket source/target");
        }
        return store.Apply(character.AccountId, character.Id, key, identity, null, (StorageSnapshot s) =>
        {
            if (rules == null)
            {
                throw new InvalidDataException("Account storage rules unavailable");
            }
            if (s.AccountCapacity == 0)
            {
                throw new InvalidDataException("Account storage must be unlocked before using an upgrade ticket");
            }
            InventoryItemRecord source = s.Items.SingleOrDefault(i => i.Address == new ItemAddress(0, request.SourceSlot))
                ?? throw new InvalidDataException("Missing account-cargo upgrade ticket");
            if (source.State.Length != 212
                || BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(2)) != source.Item
                || source.Sockets.Length != 0
                || source.Auxiliary.Length != 0
                || source.Fusion is { Length: > 0 })
            {
                throw new InvalidDataException("Invalid account-cargo upgrade ticket state");
            }
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6));
            if (count == 0)
            {
                throw new InvalidDataException("Empty account-cargo upgrade ticket");
            }
            PvfContentRecord script = delivery.Stackable(source.Item)
                ?? throw new InvalidDataException("Missing account-cargo upgrade ticket PVF");
            PvfAccountCargoUpgradeTicket.Rule rule = PvfAccountCargoUpgradeTicket.Read(script, inventory.ItemsNeverExpire);
            if (character.Level < rule.Use.MinimumLevel)
            {
                throw new InvalidDataException("Character level too low for account-cargo upgrade ticket");
            }
            if (rule.Use.Jobs.Length != 0 && !rule.Use.Jobs.Contains("[all]"))
            {
                string? jobToken = inventory.JobToken(character);
                if (jobToken == null || !rule.Use.Jobs.Contains(jobToken))
                {
                    throw new InvalidDataException("Character job cannot use account-cargo upgrade ticket");
                }
            }
            DateTimeOffset utcNow = now ?? TimeProvider.System.GetUtcNow();
            if (Cn115ItemExpiration.IsExpired(source.State, rule.Use.ExpirationLocal, utcNow, inventory.ItemsNeverExpire))
            {
                throw new InvalidDataException("Expired account-cargo upgrade ticket");
            }
            PvfStorageRules.Tier? nextTier = rules.Tiers
                .Where(t => t.Capacity > s.AccountCapacity)
                .OrderBy(t => t.Capacity)
                .FirstOrDefault();
            if (nextTier == null)
            {
                throw new InvalidDataException("Account storage is already at maximum capacity");
            }
            InventoryItemRecord? remaining;
            if (count == 1)
            {
                remaining = null;
            }
            else
            {
                byte[] nextState = source.State.ToArray();
                BinaryPrimitives.WriteUInt32LittleEndian(nextState.AsSpan(6), count - 1);
                remaining = source with { State = nextState };
            }
            StorageItemChange[] changes = [new StorageItemChange(source.Instance, remaining)];
            return new StoragePlan(
                changes,
                Array.Empty<InventoryItemRecord>(),
                EtcItemCn115.Result(request),
                AccountCapacity: nextTier.Capacity);
        });
    }

    public async Task<bool> TryUseAccountCargoUpgradeAsync(
        GameConnectionState connection,
        CharacterRecord character,
        EtcItemCn115.Request request,
        byte[] identity,
        ushort seq,
        IProtocolLog log,
        CancellationToken ct)
    {
        if (request.Action != UpgradeAccountCargoAction)
        {
            return false;
        }
        LogicalSession.IdentityStamp stamp = connection.Session.ReadIdentity();
        if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp))
        {
            return true;
        }
        StorageReceipt? receipt = null;
        byte[] response;
        try
        {
            if (connection.QuestAdventure != null || connection.QuestDungeonMenu || (connection.SceneEntrySent && !connection.TutorialReturnSent))
            {
                throw new InvalidDataException("Account-cargo upgrade ticket requires town");
            }
            if (!connection.Session.Owns(stamp))
            {
                return true;
            }
            string key = Cn110ConsumableWireReplayR134.Key(character.AccountId, character.Id, "account-cargo-ticket", seq, identity);
            receipt = UpgradeAccountWithTicket(character, request, key, identity);
            response = receipt.Response;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException or OverflowException or SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "STORAGE", $"Account-cargo upgrade ticket not consumed (slot={request.SourceSlot}): {ex.Message}", connection.ConnectionId);
            response = EtcItemCn115.Result(request, options.AvatarChangeFailureCode);
        }
        if (!connection.Session.Owns(stamp) || connection.Cn115KeyMaterial is not { Length: 334 } keys)
        {
            return true;
        }
        await connection.Sink.SendAsync(
            GamePacketCn115.Seal(1, 507, Cn115PacketCipher.Transform(keys, 507, response, encrypt: true)),
            receipt != null ? "CN115 account-cargo upgrade ticket committed" : "CN115 account-cargo upgrade ticket rejected",
            ct);
        if (receipt != null && response.Length > 0 && response[0] == 1)
        {
            if (connection.Session.Owns(stamp))
            {
                await inventory.SendBagsAsync(connection, character, ct);
            }
            if (connection.Session.Owns(stamp))
            {
                await SendAsync(connection, character, ct);
            }
            log.Write(ProtocolLogLevel.Info, "STORAGE", $"Account-cargo upgrade ticket committed slot={request.SourceSlot} capacity={receipt.Snapshot.AccountCapacity} replay={receipt.Replayed}", connection.ConnectionId);
        }
        return true;
    }
}
