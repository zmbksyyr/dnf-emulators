using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115OculusPreparation
{
    private readonly Dictionary<(string Run, long Connection), byte[]> stateViews = new();

    // A state-1 packet starts the client's countdown animation. Grid/counter
    // changes must not restart it, even if a different packet in the batch failed.
    private async Task SendOculusState(GameConnectionState c, OculusRun run, CancellationToken ct)
    {
        var key = (run.Id.ToString("N"), c.ConnectionId);
        var body = Cn115OculusState.State(run, Clock.GetUtcNow(), resultViews.Contains(key));
        if (run.State == OculusRun.RunState.Countdown && stateViews.TryGetValue(key, out var previous)
            && body.AsSpan().SequenceEqual(previous)) return;
        var ownerR620 = c.Session.ReadIdentity();
        if (ownerR620.Account is not { } account || ownerR620.Character is not { } character ||
            !c.Session.Owns(ownerR620) || !run.Owns(account,character,c.ConnectionId) ||
            c.Disconnected.IsCancellationRequested) return;
        await Send(c, 0, 1763, body, ct);
        if (!c.Session.Owns(ownerR620) || !run.Owns(account,character,c.ConnectionId) ||
            c.Disconnected.IsCancellationRequested) return;
        stateViews[key] = body;
    }

    private async Task SendEntranceImage(GameConnectionState c, CancellationToken ct)
    {
        var owner = Owner(c);
        var counts = Cn115OculusState.Counts(catalog, counters, owner, period(Clock.GetUtcNow()),
            NativeAdditionalCounters, GuideImage?.Invoke(owner) ?? 0, runs.Access);
        await Send(c, 0, 1761, counts, ct);
    }

    internal async Task<bool> ExitWaitingArea(GameConnectionState c, uint town, uint area, CancellationToken ct)
    {
        var party = parties.Find(c);
        if (!Cn110WaitingRoomPolicy.OwnsParty(c, party) || !Matches(party!) || c.QuestAdventure != null)
            return false;
        var mode = catalog.Modes[party!.Options.ModeValue];
        if (!Cn110WaitingRoomPolicy.InArea(c, mode.Waiting.Town, mode.Waiting.Index) ||
            town != mode.Recruiting.Town || area != mode.Recruiting.Index) return false;
        return await LeaveCampAsync(c, ct);
    }

    private static bool InCamp(GameConnectionState c, PvfOculusCatalog.Mode mode) =>
        Cn110WaitingRoomPolicy.InArea(c, mode.Recruiting.Town, mode.Recruiting.Index) ||
        Cn110WaitingRoomPolicy.InArea(c, mode.Waiting.Town, mode.Waiting.Index);
}

internal static class Cn110OculusCombat
{
    // Only the actor team differs from the old checkpoint. No change to slot,
    // actor ID, map, room, attempt, kill set or display rank.
    internal static void SetEncounterTeam(byte[] record, bool eventSpawn, bool legacy) =>
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(17), eventSpawn || !legacy ? 100u : 0u);
}
