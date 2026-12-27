#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Authoritative inventory expansion service for C422 (<c>ENUM_CMDPACKET_UPGRADE_INVENTORY</c>)
/// tickets (<c>[upgrade inventory]</c> and legacy inventory expansion tickets).
/// </summary>
public sealed class Cn115InventoryUpgrade(
    SqliteInventoryStore store,
    PvfContentStore stackables,
    Cn115Inventory inventory)
{
    public sealed record Result(
        InventoryUseResult Receipt,
        ushort? PreviousExpansion,
        ushort NewExpansion);

    private sealed class InventoryUpgradeException(ushort errorCode, string message) : IOException(message)
    {
        public ushort ErrorCode { get; } = errorCode;
    }

    internal static IOException CreateFailure(ushort errorCode, string message)
    {
        return new InventoryUpgradeException(errorCode, message);
    }

    internal static ushort FailureCode(Exception ex)
    {
        return ex is InventoryUpgradeException typed
            ? typed.ErrorCode
            : InventoryUpgradeCn115.ErrorCannotUpgrade;
    }

    public Result Upgrade(
        CharacterRecord character,
        InventoryUpgradeCn115.Request request,
        string key,
        byte[] identity,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(request);

        short ticketSlot = checked((short)request.TicketSlot);
        if (ticketSlot < 0)
        {
            throw new InventoryUpgradeException(
                InventoryUpgradeCn115.ErrorInvalidItem,
                "Invalid inventory upgrade ticket slot");
        }

        InventoryUseResult? replayed = store.FindUse(character.AccountId, character.Id, key, identity);
        if (replayed != null)
        {
            return new Result(replayed, null, inventory.Expansion(character));
        }

        InventoryItemRecord source = store.List(character.AccountId, character.Id)
            .SingleOrDefault(i => i.Address == new ItemAddress(0, ticketSlot))
            ?? throw new InventoryUpgradeException(
                InventoryUpgradeCn115.ErrorInvalidItem,
                "Missing inventory upgrade ticket");

        if (source.State.Length != 212
            || BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(2)) != source.Item
            || source.Sockets.Length != 0
            || source.Auxiliary.Length != 0
            || source.Fusion is { Length: > 0 })
        {
            throw new InventoryUpgradeException(
                InventoryUpgradeCn115.ErrorInvalidItem,
                "Invalid inventory upgrade ticket state");
        }

        uint count = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6));
        if (count == 0)
        {
            throw new InventoryUpgradeException(
                InventoryUpgradeCn115.ErrorInvalidItem,
                "Empty inventory upgrade ticket");
        }

        PvfContentRecord script = stackables.FindStackable(source.Item)
            ?? throw new InventoryUpgradeException(
                InventoryUpgradeCn115.ErrorInvalidItem,
                "Missing inventory upgrade ticket PVF");

        PvfInventoryUpgradeTicket.Rule rule;
        try
        {
            rule = PvfInventoryUpgradeTicket.Read(script, inventory.ItemsNeverExpire);
        }
        catch (InvalidDataException ex)
        {
            throw new InventoryUpgradeException(
                InventoryUpgradeCn115.ErrorInvalidItem,
                ex.Message);
        }

        if (character.Level < rule.Use.MinimumLevel)
        {
            throw new InventoryUpgradeException(
                InventoryUpgradeCn115.ErrorInvalidItem,
                "Character level too low for inventory upgrade ticket");
        }

        string? jobToken = null;
        if (rule.Use.Jobs.Length != 0 && !rule.Use.Jobs.Contains("[all]"))
        {
            jobToken = inventory.JobToken(character);
            if (jobToken == null || !rule.Use.Jobs.Contains(jobToken))
            {
                throw new InventoryUpgradeException(
                    InventoryUpgradeCn115.ErrorInvalidItem,
                    "Character job cannot use inventory upgrade ticket");
            }
        }

        if (rule.PossibleJobAndGrowTypes.Length != 0)
        {
            jobToken ??= inventory.JobToken(character);
            if (jobToken == null || !rule.PossibleJobAndGrowTypes.Contains((jobToken, (int)character.Growth)))
            {
                throw new InventoryUpgradeException(
                    InventoryUpgradeCn115.ErrorInvalidItem,
                    "Character profession branch cannot use inventory upgrade ticket");
            }
        }

        DateTimeOffset utcNow = now ?? store.Clock.GetUtcNow();
        if (Cn115ItemExpiration.IsExpired(source.State, rule.Use.ExpirationLocal, utcNow, inventory.ItemsNeverExpire))
        {
            throw new InventoryUpgradeException(
                InventoryUpgradeCn115.ErrorInvalidItem,
                "Expired inventory upgrade ticket");
        }

        if (!inventory.ItemsNeverExpire && (rule.PeriodDays.HasValue || rule.HasWeeklyDelete))
        {
            uint deadline = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(Cn115ItemExpiration.Offset));
            if (deadline is 0u or uint.MaxValue)
            {
                throw new InventoryUpgradeException(
                    InventoryUpgradeCn115.ErrorInvalidItem,
                    "Timed inventory upgrade ticket has no instance deadline");
            }
        }

        ushort currentExpansion = inventory.Expansion(character);
        ushort? targetExpansion = rule.ResolveNextExpansion(currentExpansion);
        if (!targetExpansion.HasValue)
        {
            throw new InventoryUpgradeException(
                InventoryUpgradeCn115.ErrorCannotUpgrade,
                rule.TargetExpansion.HasValue
                    ? $"Inventory expansion {currentExpansion} cannot advance to fixed target {rule.TargetExpansion.Value}"
                    : $"Inventory expansion {currentExpansion} is already at maximum capacity");
        }

        byte[]? remaining;
        if (count == 1)
        {
            remaining = null;
        }
        else
        {
            remaining = source.State.ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(remaining.AsSpan(6), count - 1);
        }

        InventoryUseCooldown? cooldown = null;
        if (rule.Use.CooldownMilliseconds != 0)
        {
            string cooldownKey = rule.Use.CooldownGroup is { } group
                ? $"group:{group}"
                : $"item:{source.Item}";
            long nowMs = utcNow.ToUnixTimeMilliseconds();
            cooldown = new InventoryUseCooldown(cooldownKey, nowMs, checked(nowMs + rule.Use.CooldownMilliseconds));
        }

        InventoryExpansionGrant grant = new InventoryExpansionGrant(currentExpansion, targetExpansion.Value);
        InventoryUseResult used = store.UseOnce(
            character.AccountId,
            character.Id,
            key,
            identity,
            source,
            remaining,
            Array.Empty<InventoryGrant>(),
            InventoryUpgradeCn115.Success(),
            cooldown: cooldown,
            inventoryExpansion: grant)
            ?? throw new InventoryUpgradeException(
                InventoryUpgradeCn115.ErrorCannotUpgrade,
                "Inventory expansion or ticket state changed before commit");

        if (used.Replayed)
        {
            return new Result(used, null, inventory.Expansion(character));
        }

        return new Result(used, currentExpansion, targetExpansion.Value);
    }

    public Task SendExpansionAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
    {
        if (connection.Cn115KeyMaterial is not { Length: 334 } keys)
        {
            return Task.CompletedTask;
        }
        ushort expansion = inventory.Expansion(character);
        byte[] payload = InventoryUpgradeCn115.BuildNotification(expansion);
        return connection.Sink.SendAsync(
            GamePacketCn115.Seal(
                InventoryUpgradeCn115.NotificationCategory,
                InventoryUpgradeCn115.NotificationOpCode,
                Cn115PacketCipher.Transform(keys, InventoryUpgradeCn115.NotificationOpCode, payload, encrypt: true)),
            "CN115 persisted inventory expansion capacity",
            ct);
    }
}
