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
using DNF115CN.Pvf;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>Use the sole exchangeable line, not unrestricted access to channel or NPC offers.</summary>
public sealed class Cn115RaidMaterialExchange(SqliteCashShopStore cash, Cn115Inventory inventory,
    Cn115ShopInventory delivery, Func<IReadOnlyList<PvfToken>> read)
{
    // [SERVER_POLICY] Row 0 only. Flag 0 quotes availability, flag 1 spends a full lot for one shared unit.
    // The ratio, input and output come from raidshopinventory.etc. Refuse a different schema rather than
    // silently using a default price. No gold, CERA, raid entry, or extra completion reward is granted.
    internal bool Apply(CharacterRecord role, string key, byte[] body, Action ensureCurrent)
    {
        if (!RawTransfer1496Cn115.TryRead(body, out var request) || request is null || request.Raw0 != 0 || request.Raw1 > 1)
            throw new InvalidDataException("Unknown raid exchange row");
        var tokens = read();
        if (tokens.Count != 5 || tokens[0].Label != "exchangeable" || tokens[4].Label != "/exchangeable"
            || !tokens[1].IsInteger || !tokens[2].IsInteger || tokens[1].Bits <= 0 || tokens[2].Bits <= 0
            || tokens[3].Kind != (byte)PvfTokenType.Single || !float.IsFinite(tokens[3].Single)
            || tokens[3].Single <= 0 || tokens[3].Single > 1)
            throw new InvalidDataException("Unexpected raid material table");
        uint input = checked((uint)tokens[1].Bits), output = checked((uint)tokens[2].Bits);
        uint lot = checked((uint)Math.Round(1d / tokens[3].Single));
        if (lot == 0 || Math.Abs(lot * (double)tokens[3].Single - 1d) > 0.000001 || input == output
            || !SqliteAccountMaterialStore.Contains(output) || SqliteAccountMaterialStore.Contains(input)
            || delivery.Stackable(input) is not { } source || PvfStackableInventoryRules.Read(source).Type != "[material]"
            || delivery.Stackable(output) is not { } target || PvfStackableInventoryRules.Read(target).Type != "[material]")
            throw new InvalidDataException("Unsupported raid material pair");
        if (request.Raw1 == 0) return false;
        if (cash.FindPurchase(role.AccountId, role.Id, key, body) is { } previous)
        {
            if (previous.Status != CashShopStatus.Replayed) throw new InvalidDataException("Conflicting raid order");
            return true;
        }
        var balances = inventory.SharedMaterials(role);
        if (balances.GetValueOrDefault(output) >= int.MaxValue) throw new InvalidDataException("Shared ledger full");
        var payment = Cn115NpcPurchase.Plan(target, 1, inventory.MaterialItems(role), balances, delivery,
            inventory.ItemsNeverExpire, offerCosts: new Dictionary<uint, uint> { [input] = lot });
        if (payment.Materials is null || payment.Gold != 0 || payment.Limit != null)
            throw new InvalidDataException("Unexpected raid payment");
        var plan = delivery.Plan(payment.Remaining, [(output, 1u)]) ?? throw new InvalidDataException("No destination for exchange");
        if (plan.NewItems.Length != 1 || plan.Updates.Length != 0 || plan.NewItems[0].Address.Space != 36)
            throw new InvalidDataException("Raid exchange must reach shared materials");
        var receipt = cash.Purchase(role.AccountId, role.Id, key, output, 0, plan.NewItems, requestIdentity: body,
            materials: payment.Materials, ensureCurrentSelection: ensureCurrent);
        if (receipt.Status is not (CashShopStatus.Applied or CashShopStatus.Replayed))
            throw new InvalidDataException("Raid exchange was not committed");
        return true;
    }
}

public sealed class Cn115ShopPassPanelHandler(ushort op, ICharacterStore characters, Cn115Inventory inventory,
    IProtocolLog log, Cn115PassEvents? passes = null, Cn115RaidMaterialExchange? shop = null) : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode { get; } = (op == 1496 && shop != null) || (op == 1769 && passes != null)
        ? op : throw new ArgumentOutOfRangeException(nameof(op));
    private readonly string instance = Guid.NewGuid().ToString("N");

    public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (c.Session.State != SessionState.CharacterSelected || c.Cn115KeyMaterial is not { Length: 334 } keys
            || c.Session.AccountId is not long account || c.Session.SelectedCharacterId is not long id
            || characters.Find(account, id) is not { } role) return;
        bool Current() => !ct.IsCancellationRequested && c.Session.State == SessionState.CharacterSelected
            && c.Session.SelectedCharacterId == id && c.Session.AccountId == account && ReferenceEquals(c.Cn115KeyMaterial, keys);
        void EnsureCurrent() { if (!Current()) throw new InvalidDataException("Stale town selection"); }
        byte[] reply;
        int edition = 0;
        bool refreshBags = false;
        try
        {
            bool valid = OpCode == 1496 ? RawTransfer1496Cn115.IsValidRequestFrame(frame.Span) : RawTransfer1769Cn115.IsValidRequestFrame(frame.Span);
            if (!valid || !role.TutorialCompleted || role.IsOdyssey || !c.QuestTownId.HasValue || c.QuestAdventure != null
                || c.QuestDungeonMenu || (c.SceneEntrySent && !c.TutorialReturnSent)) throw new InvalidDataException("Town required");
            byte[] body = Cn115PacketCipher.Transform(keys, OpCode, frame.Span[13..], encrypt: false);
            EnsureCurrent();
            if (OpCode == 1496)
            {
                ushort seq = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[11..]);
                refreshBags = shop!.Apply(role, $"raid-material:{instance}:{c.ConnectionId}:{seq}", body, EnsureCurrent);
            }
            else
            {
                if (!RawTransfer1769Cn115.TryRead(body, out var request) || request is null)
                    throw new InvalidDataException("Invalid pass panel request");
                edition = passes!.ApplyPanel(role, request);
            }
            log.Write(ProtocolLogLevel.Info, "SHOPPASS", $"[SERVER_POLICY] op={OpCode} role={id} season={edition} bags={refreshBags}", c.ConnectionId);
            reply = [1];
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "SHOPPASS", $"op={OpCode} not applied: {ex.Message}", c.ConnectionId);
            reply = [0, 1, 0];
        }
        if (!Current()) return;
        await c.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, reply, encrypt: true)), "CN115 shop or pass", ct);
        if (refreshBags && Current()) await inventory.SendBagsAsync(c, role, ct, Current);
        if (edition != 0 && Current()) await passes!.SendEventsAsync(c, account, [edition], ct);
    }
}
