#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115Storage
{
    public const byte AccountCargoSpace = 12;

    public sealed record CargoTransportResult(
        StorageReceipt Receipt,
        uint StoneItemId,
        int RuleIndex,
        byte SourceSpace,
        short SourceSlot,
        uint TargetItemId,
        short DestinationSlot,
        short RemainingStoneCount);

    private sealed class CargoTransportException(ushort errorCode, string message) : IOException(message)
    {
        public ushort ErrorCode { get; } = errorCode;
    }

    internal static IOException CreateCargoTransportFailure(ushort errorCode, string message)
    {
        return new CargoTransportException(errorCode, message);
    }

    internal static ushort CargoTransportFailureCode(Exception ex)
    {
        return ex is CargoTransportException typed
            ? typed.ErrorCode
            : CargoTransportCn115.ErrorCannotTransport;
    }

    public Task SendAsync(GameConnectionState connection, CharacterRecord character, byte space, CancellationToken ct)
    {
        if (!IsStorage(space))
        {
            throw new ArgumentOutOfRangeException(nameof(space), $"Unknown storage space {space}");
        }
        return SendAsync(connection, character, selection: false, ct, onlySpace: space);
    }

    public CargoTransportResult TransportByStone(
        CharacterRecord character,
        CargoTransportCn115.Request request,
        string key,
        byte[] identity,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(request);

        short stoneSlot = checked((short)request.StoneSlot);
        short targetSlot = checked((short)request.TargetSlot);
        byte targetSpace = request.TargetSpace;

        if (stoneSlot < 0 || targetSlot < 0)
        {
            throw new CargoTransportException(
                CargoTransportCn115.ErrorInvalidSlot,
                "Invalid cargo transport stone or target slot");
        }
        if (targetSpace is not (0 or 1 or 2 or 7 or 49))
        {
            throw new CargoTransportException(
                CargoTransportCn115.ErrorCannotTransport,
                $"Unsupported cargo transport source space {targetSpace}");
        }
        if (targetSpace == 0 && stoneSlot == targetSlot)
        {
            throw new CargoTransportException(
                CargoTransportCn115.ErrorCannotTransport,
                "Cargo transport stone cannot target itself");
        }

        uint stoneItemId = 0;
        int ruleIndex = -1;
        short destinationSlot = -1;
        short remainingStoneCount = 0;

        StorageReceipt receipt = store.Apply(character.AccountId, character.Id, key, identity, null, (StorageSnapshot s) =>
        {
            if (s.AccountCapacity == 0)
            {
                throw new CargoTransportException(
                    CargoTransportCn115.ErrorStorageNotOpen,
                    "Account cargo must be unlocked before using a cargo transport stone");
            }
            if (targetSpace == 2 && targetSlot >= s.FirstCapacity)
            {
                throw new CargoTransportException(
                    CargoTransportCn115.ErrorInvalidSlot,
                    $"Personal cargo 1 slot {targetSlot} out of range (capacity={s.FirstCapacity})");
            }
            if (targetSpace == 49 && targetSlot >= s.SecondCapacity)
            {
                throw new CargoTransportException(
                    CargoTransportCn115.ErrorInvalidSlot,
                    $"Personal cargo 2 slot {targetSlot} out of range (capacity={s.SecondCapacity})");
            }

            InventoryItemRecord stone = s.Items.SingleOrDefault(i => i.Address == new ItemAddress(0, stoneSlot))
                ?? throw new CargoTransportException(
                    CargoTransportCn115.ErrorInvalidItem,
                    "Missing cargo transport stone");
            if (stone.State.Length != 212
                || BinaryPrimitives.ReadUInt32LittleEndian(stone.State.AsSpan(2)) != stone.Item
                || stone.Sockets.Length != 0
                || stone.Auxiliary.Length != 0
                || stone.Fusion is { Length: > 0 }
                || stone.State[109] != 0
                || Cn110InventorySortLocks.Locked(stone.State))
            {
                throw new CargoTransportException(
                    CargoTransportCn115.ErrorInvalidItem,
                    "Invalid or locked cargo transport stone state");
            }
            uint stoneCount = BinaryPrimitives.ReadUInt32LittleEndian(stone.State.AsSpan(6));
            if (stoneCount == 0)
            {
                throw new CargoTransportException(
                    CargoTransportCn115.ErrorInvalidItem,
                    "Empty cargo transport stone stack");
            }

            PvfContentRecord stoneScript = delivery.Stackable(stone.Item)
                ?? throw new CargoTransportException(
                    CargoTransportCn115.ErrorInvalidItem,
                    "Missing cargo transport stone PVF");
            PvfCargoTransportStone.Rule rule;
            try
            {
                rule = PvfCargoTransportStone.Read(stoneScript, inventory.ItemsNeverExpire);
            }
            catch (InvalidDataException ex)
            {
                throw new CargoTransportException(CargoTransportCn115.ErrorInvalidItem, ex.Message);
            }

            if (character.Level < rule.Use.MinimumLevel)
            {
                throw new CargoTransportException(
                    CargoTransportCn115.ErrorInvalidItem,
                    "Character level too low for cargo transport stone");
            }
            if (rule.Use.Jobs.Length != 0 && !rule.Use.Jobs.Contains("[all]"))
            {
                string? jobToken = inventory.JobToken(character);
                if (jobToken == null || !rule.Use.Jobs.Contains(jobToken))
                {
                    throw new CargoTransportException(
                        CargoTransportCn115.ErrorInvalidItem,
                        "Character job cannot use cargo transport stone");
                }
            }

            DateTimeOffset utcNow = now ?? inventory.Store.Clock.GetUtcNow();
            if (!rule.UsableExpired
                && Cn115ItemExpiration.IsExpired(stone.State, rule.Use.ExpirationLocal, utcNow, inventory.ItemsNeverExpire))
            {
                throw new CargoTransportException(
                    CargoTransportCn115.ErrorInvalidItem,
                    "Expired cargo transport stone");
            }
            if (!inventory.ItemsNeverExpire && !rule.UsableExpired && rule.PeriodDays.HasValue)
            {
                uint deadline = BinaryPrimitives.ReadUInt32LittleEndian(stone.State.AsSpan(Cn115ItemExpiration.Offset));
                if (deadline is 0u or uint.MaxValue)
                {
                    throw new CargoTransportException(
                        CargoTransportCn115.ErrorInvalidItem,
                        "Timed cargo transport stone has no instance deadline");
                }
            }

            InventoryItemRecord target = s.Items.SingleOrDefault(i => i.Address == new ItemAddress(targetSpace, targetSlot))
                ?? throw new CargoTransportException(
                    CargoTransportCn115.ErrorInvalidSlot,
                    $"Missing target item at space={targetSpace} slot={targetSlot}");
            if (target.Instance == stone.Instance)
            {
                throw new CargoTransportException(
                    CargoTransportCn115.ErrorCannotTransport,
                    "Cargo transport stone cannot target itself");
            }
            if (target.Item != request.TargetItemId)
            {
                throw new CargoTransportException(
                    CargoTransportCn115.ErrorInvalidItem,
                    $"Target item mismatch (expected={request.TargetItemId}, actual={target.Item})");
            }
            if (target.State.Length != 212
                || BinaryPrimitives.ReadUInt32LittleEndian(target.State.AsSpan(2)) != target.Item)
            {
                throw new CargoTransportException(
                    CargoTransportCn115.ErrorInvalidItem,
                    "Invalid target item state");
            }
            if (target.Sockets.Length != 0 || target.Auxiliary.Length != 0)
            {
                throw new CargoTransportException(
                    CargoTransportCn115.ErrorCannotTransport,
                    "Target item with socket/auxiliary payloads cannot be stored in account cargo");
            }
            if (target.Fusion is { Length: > 0 }
                || EquipmentFusionCn115.StoneId(target.State) != 0
                || (target.State[123] & 0x04) != 0)
            {
                throw new CargoTransportException(
                    CargoTransportCn115.ErrorCannotTransport,
                    "Fused equipment cannot be transported to account cargo");
            }
            if ((target.State[123] & 0x02) != 0)
            {
                throw new CargoTransportException(
                    CargoTransportCn115.ErrorRestricted,
                    "Inherited or engraved equipment cannot be transported to account cargo");
            }
            if (target.State[109] != 0 || Cn110InventorySortLocks.Locked(target.State))
            {
                throw new CargoTransportException(
                    CargoTransportCn115.ErrorCannotTransport,
                    "Locked item cannot be transported to account cargo");
            }
            if (s.LinkedInstances.Contains(target.Instance))
            {
                throw new CargoTransportException(
                    CargoTransportCn115.ErrorCannotTransport,
                    "Appearance-linked item cannot be transported to account cargo");
            }
            if (inventory.TrainingRestrictions?.Restricts(target, "restrict cargo transport") == true)
            {
                throw new CargoTransportException(
                    CargoTransportCn115.ErrorRestricted,
                    "Training item is restricted from cargo transport");
            }

            PvfContentRecord targetScript = inventory.Equipment(target.Item)
                ?? throw new CargoTransportException(
                    CargoTransportCn115.ErrorCannotTransport,
                    "Cargo transport stone only supports equipment items");
            PvfEquipmentRules.Rule targetEquip = inventory.Rule(target.Item)
                ?? throw new CargoTransportException(
                    CargoTransportCn115.ErrorCannotTransport,
                    "Missing target equipment rules");
            if (inventory.Shape(target.Item) == TownEquipmentCn115.Shape.Avatar || targetEquip.Type == "[odd]")
            {
                throw new CargoTransportException(
                    CargoTransportCn115.ErrorCannotTransport,
                    $"Equipment type {targetEquip.Type} cannot be stored in account cargo");
            }

            if (!PvfCargoTransportStone.ValidateTarget(
                    rule,
                    targetScript,
                    targetEquip,
                    target.State,
                    utcNow,
                    inventory.ItemsNeverExpire,
                    out ushort failureCode,
                    out string? failureReason))
            {
                throw new CargoTransportException(
                    failureCode,
                    failureReason ?? "Target item is not eligible for this cargo transport stone");
            }

            HashSet<short> occupied = s.Items
                .Where(i => i.Address.Space == AccountCargoSpace)
                .Select(i => i.Address.Slot)
                .ToHashSet();
            short freeSlot = -1;
            int maxSlot = Math.Min((int)s.AccountCapacity, (int)short.MaxValue + 1);
            for (int slot = 0; slot < maxSlot; slot++)
            {
                if (!occupied.Contains((short)slot))
                {
                    freeSlot = (short)slot;
                    break;
                }
            }
            if (freeSlot < 0)
            {
                throw new CargoTransportException(
                    CargoTransportCn115.ErrorAccountCargoFull,
                    "Account cargo is full");
            }

            uint nextStoneCount = stoneCount - 1;
            InventoryItemRecord? remainingStone;
            if (nextStoneCount == 0)
            {
                remainingStone = null;
            }
            else
            {
                byte[] nextStoneState = stone.State.ToArray();
                BinaryPrimitives.WriteUInt32LittleEndian(nextStoneState.AsSpan(6), nextStoneCount);
                remainingStone = stone with { State = nextStoneState };
            }
            short wireRemainCount = nextStoneCount > (uint)short.MaxValue
                ? short.MaxValue
                : (short)nextStoneCount;

            byte[] nextTargetState = target.State.ToArray();
            BinaryPrimitives.WriteInt16LittleEndian(nextTargetState, freeSlot);
            InventoryItemRecord movedTarget = target with
            {
                Address = new ItemAddress(AccountCargoSpace, freeSlot),
                State = nextTargetState,
            };

            byte[] response = CargoTransportCn115.Success(
                request.StoneSlot,
                request.TargetSlot,
                wireRemainCount,
                checked((ushort)freeSlot),
                request.TargetSpace);

            stoneItemId = stone.Item;
            ruleIndex = rule.RuleIndex;
            destinationSlot = freeSlot;
            remainingStoneCount = wireRemainCount;

            StorageItemChange[] changes =
            [
                new StorageItemChange(stone.Instance, remainingStone),
                new StorageItemChange(target.Instance, movedTarget),
            ];
            return new StoragePlan(changes, Array.Empty<InventoryItemRecord>(), response);
        });

        if (receipt.Replayed && receipt.Response.Length >= 10 && receipt.Response[0] == 1)
        {
            remainingStoneCount = BinaryPrimitives.ReadInt16LittleEndian(receipt.Response.AsSpan(5));
            destinationSlot = checked((short)BinaryPrimitives.ReadUInt16LittleEndian(receipt.Response.AsSpan(7)));
        }

        return new CargoTransportResult(
            receipt,
            stoneItemId,
            ruleIndex,
            targetSpace,
            targetSlot,
            request.TargetItemId,
            destinationSlot,
            remainingStoneCount);
    }
}
