using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class QuestAdventureState
{
    // A client view, never saved in a checkpoint or used by payment / pickup.
    internal IReadOnlyDictionary<uint,uint>? FreeRetryCosts { get; set; }
}

public sealed partial class Cn115Inventory
{
    internal IReadOnlyList<InventoryItemRecord> RetryBagView(IReadOnlyList<InventoryItemRecord> owned,
        IReadOnlyDictionary<uint,uint> costs)
    {
        var missing = new List<(uint Item,uint Count)>();
        foreach (var (id, count) in costs)
        {
            long have = owned.Where(i => i.Address.Space == 0 && i.Address.Slot >= 2 && i.Item == id)
                .Sum(i => (long)BinaryPrimitives.ReadUInt32LittleEndian(i.State.AsSpan(6)));
            if (have < count) missing.Add((id, (uint)(count - have)));
        }
        if (missing.Count == 0) return owned;
        // Only serialize a temporary main-bag view. Never commit the plan or mutate real stacks.
        var plan = new Cn115ShopInventory(stackables ?? content, this, options).Plan(owned, missing);
        if (plan == null || plan.NewItems.Any(i => i.Address.Space != 0) ||
            plan.Updates.Any(i => i.Before.Address.Space != 0)) return owned;
        var updates = plan.Updates.ToDictionary(u => u.Before.Address, u => u.After);
        return owned.Select(i => updates.TryGetValue(i.Address, out var state) ? i with { State = state } : i)
            .Concat(plan.NewItems.Select(i => new InventoryItemRecord(0, i.Item, i.Address, i.State, i.Sockets, i.Auxiliary)))
            .ToArray();
    }

    internal async Task SendRetryBag(GameConnectionState c, CharacterRecord player, CancellationToken ct)
    {
        var fresh = store.ReadCraftState(player.AccountId, player.Id);
        var frame = BuildBags(c, player, fresh.Items, fresh.Gold, mainBagOnly:true)[0];
        c.FullInventorySent = null;
        await c.Sink.SendAsync(frame, "CN115 tuner retry bag", ct);
    }
}

public sealed partial class Cn115QuestAdventure
{
    // Client builds that disable F10 send no C72. Route an explicit command
    // through the same solo settlement handler, including normal payment.
    internal async Task<string?> RetrySettledAbyssAsync(GameConnectionState c, ushort sequence, CancellationToken ct)
    {
        var previous = c.QuestAdventure;
        if (previous is not { Settled: true, Clear: true, TunerBattle: { Members.Count: 1 } team } ||
            !Cn110TunerAdmission.Matches(previous.Profile.Id) ||
            !ReferenceEquals(team.Members[0].Connection, c) || !team.Members[0].Current ||
            c.Cn115KeyMaterial is not { Length: 334 } keys)
            return "请在单人深渊通关结算后、返回城镇前输入 #retry。";

        byte[] frame = new byte[29];
        frame[0] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(1), 72);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(11), sequence);
        byte[] body = new byte[16];
        body[0] = body[2] = 1;
        Cn115PacketCipher.Transform(keys, 72, body, encrypt: true).CopyTo(frame, 13);
        await HandleAsync(c, 72, frame, ct);
        bool entered = c.QuestAdventure is { TunerBattle: not null } next &&
            next.Profile.Id == previous.Profile.Id && next.RunId != previous.RunId;
        _log.Write(ProtocolLogLevel.Info, "TUNER", $"Chat retry dungeon={previous.Profile.Id} entered={entered}", c.ConnectionId);
        return entered ? null : "再战未成功，请检查入场材料、疲劳值和队伍状态。";
    }

    private async Task PrepareFreeRetry(GameConnectionState c, QuestAdventureState run, CancellationToken ct)
    {
        if (GmDrops?.Access.FreeEntryMaterials != true || TunerAdmission == null || _inventory == null ||
            run.TunerBattle is not { Members.Count: 1 } team || !team.Members[0].Current) return;
        var player = team.Members[0].Player;
        try
        {
            var costs = TunerAdmission.RetryCosts(run.Profile.Id);
            var owned = _inventory.Items(player);
            if (ReferenceEquals(owned, _inventory.RetryBagView(owned, costs))) return;
            run.FreeRetryCosts = costs;
            await _inventory.SendRetryBag(c, player, ct);
            _log.Write(ProtocolLogLevel.Info, "TUNER", $"Free retry bag projected dungeon={run.Profile.Id}", c.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or OverflowException)
        {
            run.FreeRetryCosts = null;
            _log.Write(ProtocolLogLevel.Warn, "TUNER", "Free retry view unavailable: " + ex.Message, c.ConnectionId);
        }
    }

    private async Task RestoreRetryBag(GameConnectionState c, QuestAdventureState? run, CharacterRecord player, CancellationToken ct)
    {
        if (run?.FreeRetryCosts == null) return;
        run.FreeRetryCosts = null;
        await _inventory!.SendRetryBag(c, player, ct);
    }
}
