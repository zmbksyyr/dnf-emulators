using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

internal static class Cn110HellChallengeReward
{
    // The entitlement is the completed quest checked by Cn115LegacyHell.Prepare.
    // The single PVF marker is not an item ID or a second claimable reward.
    public static bool Matches(JsonElement sections) =>
        PvfQuestChain.RewardType(sections) == "[hell challenge]" &&
        sections.TryGetProperty("[reward int data]", out var rows) &&
        rows.GetArrayLength() == 1 && rows[0].GetArrayLength() == 1 &&
        rows[0][0].TryGetInt32(out int marker) && marker == 1;
}

public sealed partial class Cn115GravePreparation
{
    private Task SendCommittedFloor(GameConnectionState c, GraveRun run, GraveRun.Award[] awards, CancellationToken ct)
    {
        var player = characters.Find(run.Owner.Account, run.Owner.Character)
            ?? throw new System.IO.InvalidDataException("Missing Grave reward owner");
        // The death transaction creates a pending floor. Its 'best' counter and items
        // belong to the second, atomic ClaimFloor transaction and may still be pending on login.
        int committed = run.Cleared - (run.PendingFloor ? 1 : 0);
        int best = runs.Best(run.Owner, run.Period);
        var items = awards.Select(a => new GraveCn115.Item(checked((uint)a.Item),
            checked((uint)Math.Min(a.Count, ushort.MaxValue)))).ToArray();
        byte[] body = GraveCn115.Clear(player.NameBytes, checked((byte)committed), checked((byte)best),
            checked((ushort)runs.Coins(run.Owner.Account, run.Period)), items);
        return Send(c, 0, 2045, body, ct);
    }
}

public sealed partial class Cn115BlackPurgatoryPreparation
{
    private readonly HashSet<(string Run, long Connection)> countdownSent = new();

    private async Task SendBlackPurgatoryState(GameConnectionState c, BlackPurgatoryRun run, CancellationToken ct)
    {
        var key = (run.Id.ToString("N"), c.ConnectionId);
        bool countdown = run.State == BlackPurgatoryRun.RunState.Countdown;
        // N1994 is part of a larger retryable directory update. Replaying the directory
        // after a partial write must not restart this player's countdown animation.
        if (countdown && countdownSent.Contains(key)) return;
        var body = Cn115BlackPurgatoryState.State(run, Clock.GetUtcNow(), NativeStateValue, resultViews.Contains(key));
        var ownerR600 = c.Session.ReadIdentity();
        if (!c.Session.Owns(ownerR600) || c.Disconnected.IsCancellationRequested) return;
        await Send(c, 0, BlackPurgatoryCn115.State, body, ct);
        if (!c.Session.Owns(ownerR600) || c.Disconnected.IsCancellationRequested) return;
        if (countdown) countdownSent.Add(key);
    }
}
