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
    public const uint UpgradePersonalCargoEtcAction = 45;

    public const uint UpgradeSecondPersonalCargoEtcAction = 323;

    public sealed record PersonalCargoUpgradeResult(
        StorageReceipt Receipt,
        byte? UpgradedSpace,
        ushort? PreviousCapacity,
        ushort? NewCapacity);

    private sealed class PersonalCargoUpgradeException(ushort errorCode, string message) : IOException(message)
    {
        public ushort ErrorCode { get; } = errorCode;
    }

    internal static IOException CreatePersonalCargoFailure(ushort errorCode, string message)
    {
        return new PersonalCargoUpgradeException(errorCode, message);
    }

    internal static ushort PersonalCargoFailureCode(Exception ex)
    {
        return ex is PersonalCargoUpgradeException typed
            ? typed.ErrorCode
            : PersonalCargoUpgradeTicketCn115.ErrorCannotUpgrade;
    }

    public PersonalCargoUpgradeResult UpgradePersonalByTicket(
        CharacterRecord character,
        PersonalCargoUpgradeTicketCn115.Request request,
        string key,
        byte[] identity,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        return UpgradePersonalByTicket(
            character,
            checked((short)request.TicketSlot),
            key,
            identity,
            PersonalCargoUpgradeTicketCn115.Success(),
            expectedItemId: null,
            expectedSpace: null,
            now: now);
    }

    public PersonalCargoUpgradeResult UpgradePersonalByTicket(
        CharacterRecord character,
        short ticketSlot,
        string key,
        byte[] identity,
        byte[] successResponse,
        uint? expectedItemId = null,
        byte? expectedSpace = null,
        DateTimeOffset? now = null)
    {
        if (ticketSlot < 0)
        {
            throw new PersonalCargoUpgradeException(
                PersonalCargoUpgradeTicketCn115.ErrorInvalidItem,
                "Invalid personal-cargo upgrade ticket slot");
        }
        if (successResponse == null || successResponse.Length == 0)
        {
            throw new ArgumentException("Success response must be non-empty", nameof(successResponse));
        }

        byte? upgradedSpace = null;
        ushort? previousCapacity = null;
        ushort? newCapacity = null;

        StorageReceipt receipt = store.Apply(character.AccountId, character.Id, key, identity, null, (StorageSnapshot s) =>
        {
            InventoryItemRecord source = s.Items.SingleOrDefault(i => i.Address == new ItemAddress(0, ticketSlot))
                ?? throw new PersonalCargoUpgradeException(
                    PersonalCargoUpgradeTicketCn115.ErrorInvalidItem,
                    "Missing personal-cargo upgrade ticket");
            if (expectedItemId.HasValue && source.Item != expectedItemId.Value)
            {
                throw new PersonalCargoUpgradeException(
                    PersonalCargoUpgradeTicketCn115.ErrorInvalidItem,
                    "Personal-cargo upgrade ticket item mismatch");
            }
            if (source.State.Length != 212
                || BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(2)) != source.Item
                || source.Sockets.Length != 0
                || source.Auxiliary.Length != 0
                || source.Fusion is { Length: > 0 })
            {
                throw new PersonalCargoUpgradeException(
                    PersonalCargoUpgradeTicketCn115.ErrorInvalidItem,
                    "Invalid personal-cargo upgrade ticket state");
            }
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6));
            if (count == 0)
            {
                throw new PersonalCargoUpgradeException(
                    PersonalCargoUpgradeTicketCn115.ErrorInvalidItem,
                    "Empty personal-cargo upgrade ticket");
            }
            PvfContentRecord script = delivery.Stackable(source.Item)
                ?? throw new PersonalCargoUpgradeException(
                    PersonalCargoUpgradeTicketCn115.ErrorInvalidItem,
                    "Missing personal-cargo upgrade ticket PVF");
            PvfPersonalCargoUpgradeTicket.Rule rule;
            try
            {
                rule = PvfPersonalCargoUpgradeTicket.Read(script, inventory.ItemsNeverExpire);
            }
            catch (InvalidDataException ex)
            {
                throw new PersonalCargoUpgradeException(
                    PersonalCargoUpgradeTicketCn115.ErrorInvalidItem,
                    ex.Message);
            }

            if (expectedSpace.HasValue && rule.Space != expectedSpace.Value)
            {
                throw new PersonalCargoUpgradeException(
                    PersonalCargoUpgradeTicketCn115.ErrorInvalidItem,
                    $"Personal-cargo upgrade ticket targets space {rule.Space}, expected {expectedSpace.Value}");
            }

            if (character.Level < rule.Use.MinimumLevel)
            {
                throw new PersonalCargoUpgradeException(
                    PersonalCargoUpgradeTicketCn115.ErrorInvalidItem,
                    "Character level too low for personal-cargo upgrade ticket");
            }
            if (rule.Use.Jobs.Length != 0 && !rule.Use.Jobs.Contains("[all]"))
            {
                string? jobToken = inventory.JobToken(character);
                if (jobToken == null || !rule.Use.Jobs.Contains(jobToken))
                {
                    throw new PersonalCargoUpgradeException(
                        PersonalCargoUpgradeTicketCn115.ErrorInvalidItem,
                        "Character job cannot use personal-cargo upgrade ticket");
                }
            }
            DateTimeOffset utcNow = now ?? inventory.Store.Clock.GetUtcNow();
            if (Cn115ItemExpiration.IsExpired(source.State, rule.Use.ExpirationLocal, utcNow, inventory.ItemsNeverExpire))
            {
                throw new PersonalCargoUpgradeException(
                    PersonalCargoUpgradeTicketCn115.ErrorInvalidItem,
                    "Expired personal-cargo upgrade ticket");
            }
            if (!inventory.ItemsNeverExpire && rule.PeriodDays.HasValue)
            {
                uint deadline = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(Cn115ItemExpiration.Offset));
                if (deadline is 0u or uint.MaxValue)
                {
                    throw new PersonalCargoUpgradeException(
                        PersonalCargoUpgradeTicketCn115.ErrorInvalidItem,
                        "Timed personal-cargo upgrade ticket has no instance deadline");
                }
            }

            if (rule.RequiresFirstCargoMaxed && s.FirstCapacity < PvfPersonalCargoUpgradeTicket.MaxCapacity)
            {
                throw new PersonalCargoUpgradeException(
                    PersonalCargoUpgradeTicketCn115.ErrorCannotUpgrade,
                    "First personal cargo must reach maximum capacity before upgrading second cargo");
            }
            ushort current = Capacity(s, rule.Space);
            ushort? target = rule.ResolveNextCapacity(s.FirstCapacity, s.SecondCapacity);
            if (!target.HasValue)
            {
                throw new PersonalCargoUpgradeException(
                    PersonalCargoUpgradeTicketCn115.ErrorCannotUpgrade,
                    rule.TargetCapacity.HasValue
                        ? $"Personal cargo space {rule.Space} capacity {current} is already at or above ticket target {rule.TargetCapacity.Value}"
                        : $"Personal cargo space {rule.Space} is already at maximum capacity");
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

            upgradedSpace = rule.Space;
            previousCapacity = current;
            newCapacity = target.Value;

            StorageItemChange[] changes = [new StorageItemChange(source.Instance, remaining)];
            return new StoragePlan(
                changes,
                Array.Empty<InventoryItemRecord>(),
                successResponse,
                FirstCapacity: rule.Space == PvfPersonalCargoUpgradeTicket.FirstSpace ? target.Value : null,
                SecondCapacity: rule.Space == PvfPersonalCargoUpgradeTicket.SecondSpace ? target.Value : null);
        });

        return new PersonalCargoUpgradeResult(receipt, upgradedSpace, previousCapacity, newCapacity);
    }

    public bool HandlesPersonalCargoEtcAction(CharacterRecord character, EtcItemCn115.Request request)
    {
        if (request.Action is UpgradePersonalCargoEtcAction or UpgradeSecondPersonalCargoEtcAction)
        {
            return true;
        }
        bool isKnownTicketId = PvfPersonalCargoUpgradeTicket.IsFixedTierItem(request.Action)
            || PvfPersonalCargoUpgradeTicket.Matches(delivery.Stackable(request.Action));
        if (!isKnownTicketId)
        {
            return false;
        }
        // Small legacy item IDs (e.g. 58 = safe_upgradekit3, 68 = safe_upgradekitgold) can numerically
        // overlap with unrelated C507 action IDs (e.g. action 58 = PvfFatigueRecovery).
        // Only claim action == itemId when the owned source slot actually holds that ticket item
        // (or for high modern item IDs >= 10000 that never collide with C507 action IDs).
        if (request.Action >= 10000u)
        {
            return true;
        }
        if (request.SourceSpace != 0 || request.SourceSlot < 0)
        {
            return false;
        }
        InventoryItemRecord? source = inventory.Items(character)
            .SingleOrDefault(i => i.Address == new ItemAddress(0, request.SourceSlot));
        return source != null && source.Item == request.Action;
    }

    /// <summary>
    /// Reusable C507 (<c>EtcItemCn115</c>) entry point for legacy personal cargo tickets that send
    /// <c>action == itemId</c> or action <c>45</c>/<c>323</c>. Shares <see cref="UpgradePersonalByTicket"/>
    /// with <c>Cn115UpgradeCargoHandler</c> (C400).
    /// </summary>
    public async Task<bool> TryUsePersonalCargoEtcAsync(
        GameConnectionState connection,
        CharacterRecord character,
        EtcItemCn115.Request request,
        byte[] identity,
        ushort seq,
        IProtocolLog log,
        CancellationToken ct)
    {
        if (!HandlesPersonalCargoEtcAction(character, request))
        {
            return false;
        }
        LogicalSession.IdentityStamp stamp = connection.Session.ReadIdentity();
        if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp))
        {
            return true;
        }
        PersonalCargoUpgradeResult? result = null;
        byte[] response;
        try
        {
            if (request.SourceSpace != 0 || request.SourceSlot < 0 || request.TargetSpace != 0 || request.TargetSlot != 0)
            {
                throw new PersonalCargoUpgradeException(
                    PersonalCargoUpgradeTicketCn115.ErrorInvalidItem,
                    "Invalid personal-cargo upgrade ticket source/target");
            }
            if (connection.QuestAdventure != null || connection.QuestDungeonMenu || (connection.SceneEntrySent && !connection.TutorialReturnSent))
            {
                throw new PersonalCargoUpgradeException(
                    PersonalCargoUpgradeTicketCn115.ErrorInvalidState,
                    "Personal-cargo upgrade ticket requires town");
            }
            if (!connection.Session.Owns(stamp))
            {
                return true;
            }
            uint? expectedItemId = request.Action is UpgradePersonalCargoEtcAction or UpgradeSecondPersonalCargoEtcAction
                ? null
                : request.Action;
            byte? expectedSpace = request.Action switch
            {
                UpgradePersonalCargoEtcAction => PvfPersonalCargoUpgradeTicket.FirstSpace,
                UpgradeSecondPersonalCargoEtcAction => PvfPersonalCargoUpgradeTicket.SecondSpace,
                _ => null,
            };
            string key = Cn110ConsumableWireReplayR134.Key(character.AccountId, character.Id, "personal-cargo-ticket", seq, identity);
            result = UpgradePersonalByTicket(
                character,
                request.SourceSlot,
                key,
                identity,
                EtcItemCn115.Result(request),
                expectedItemId: expectedItemId,
                expectedSpace: expectedSpace);
            response = result.Receipt.Response;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or OverflowException or SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "STORAGE", $"Personal-cargo etc ticket not consumed (action={request.Action}, slot={request.SourceSlot}): {ex.Message}", connection.ConnectionId);
            response = EtcItemCn115.Result(request, options.AvatarChangeFailureCode);
        }
        if (!connection.Session.Owns(stamp) || connection.Cn115KeyMaterial is not { Length: 334 } keys)
        {
            return true;
        }
        await connection.Sink.SendAsync(
            GamePacketCn115.Seal(1, 507, Cn115PacketCipher.Transform(keys, 507, response, encrypt: true)),
            result != null ? "CN115 personal-cargo etc ticket committed" : "CN115 personal-cargo etc ticket rejected",
            ct);
        if (result != null && response.Length > 0 && response[0] == 1)
        {
            if (connection.Session.Owns(stamp))
            {
                if (result.UpgradedSpace.HasValue)
                {
                    await SendPersonalCapacityAsync(connection, character, result.UpgradedSpace.Value, ct);
                }
                else
                {
                    await SendPersonalCapacityAsync(connection, character, PvfPersonalCargoUpgradeTicket.FirstSpace, ct);
                    if (connection.Session.Owns(stamp))
                    {
                        await SendPersonalCapacityAsync(connection, character, PvfPersonalCargoUpgradeTicket.SecondSpace, ct);
                    }
                }
            }
            if (connection.Session.Owns(stamp))
            {
                await inventory.SendBagsAsync(connection, character, ct);
            }
            log.Write(
                ProtocolLogLevel.Info,
                "STORAGE",
                $"Personal-cargo etc ticket committed action={request.Action} slot={request.SourceSlot} space={result.UpgradedSpace} capacity={result.PreviousCapacity}->{result.NewCapacity} replay={result.Receipt.Replayed}",
                connection.ConnectionId);
        }
        return true;
    }
}
