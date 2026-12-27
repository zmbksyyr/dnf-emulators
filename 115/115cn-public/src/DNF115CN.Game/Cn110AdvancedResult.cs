using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

// Connection/scene-local presentation. Run checkpoints and ground receipts own all rewards.
internal sealed class Cn110AdvancedResult
{
    internal Cn110MovieDelivery Delivery { get; } = new();
    internal ushort ExitCommand;
    private readonly HashSet<ushort> replayActors = new();
    private readonly HashSet<uint> published = new();

    internal void RestoreActors(byte[][] records, IEnumerable<int> sourceSlots)
    {
        replayActors.Clear();
        foreach (int slot in sourceSlots.Distinct())
            if (Cn110AdvancedResultRecoveryR59.TryActor(records, slot, out ushort actor))
                replayActors.Add(actor);
    }

    internal bool Includes(byte[] record) =>
        Cn110AdvancedResultRecoveryR59.TryActor(record, out ushort actor) && replayActors.Contains(actor);

    internal void StartFullRoom() => published.Clear();

    internal async Task ShowDeath(Cn115QuestAdventure game, GameConnectionState c, ushort actor,
        DungeonDropCn115.Drop[] drops, bool boss, CancellationToken ct)
    {
        var ownerR520 = c.Session.ReadIdentity();
        bool CurrentR520() => !c.Disconnected.IsCancellationRequested && c.Session.Owns(ownerR520);
        if (!CurrentR520()) return;
        if (drops.Length == 0)
        {
            await game.SendTotalWarLootDeath(c, actor, [], boss, ct);
            return;
        }
        foreach (var chunk in drops.Where(d => !published.Contains(d.Key)).Chunk(255))
        {
            await game.SendTotalWarLootDeath(c, actor, chunk, boss, ct);
            if (!CurrentR520()) return;
            foreach (var drop in chunk) published.Add(drop.Key);
        }
    }
}

public sealed partial class Cn115QuestAdventure
{
    internal async Task LeaveAdvancedResult(SeonBattle.Participant p, bool acknowledgeRetreat, CancellationToken ct)
    {
        var flow = p.State.AdvancedResult!;
        flow.Delivery.Owner ??= p.Connection.Session.ReadIdentity();
        bool CurrentR520() => flow.Delivery.Owner is { } owner &&
            p.Connection.Session.Owns(owner) &&
            OwnsMovieScene(p.Connection, p.State, p.Account, p.Character);
        if (!CurrentR520()) return;
        if (flow.ExitCommand == 72 && !flow.Delivery.ReturnAckSent)
        {
            await AcknowledgeLegionResult(p.Connection, 1, 2, ct);
            if (!CurrentR520()) return;
            flow.Delivery.ReturnAckSent = true;
        }
        await ReturnPartyMovieScene(p.Connection, p.State, p.Account, p.Character, flow.Delivery,
            p.State.Seon!.Preparation.WaitingArea, acknowledgeRetreat || flow.ExitCommand == 42, ct);
    }
}
