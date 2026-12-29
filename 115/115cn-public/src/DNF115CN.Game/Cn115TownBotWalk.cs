#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115TownPresence
{
    public SemaphoreSlim? OperationGate { get; set; }

    // One clock per visible street, not per visitor. Replacing the view retires the
    // old clock; a squad change preserves all unrelated guests' journeys and rests.
    private async Task WalkStreetAsync(Projection viewer, Street street, SemaphoreSlim operations)
    {
        var c = viewer.Connection;
        var ct = c.Disconnected;
        using var clock = new PeriodicTimer(TimeSpan.FromMilliseconds(125));
        try
        {
            while (await clock.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (!ReferenceEquals(viewer.StreetView, street) || c.StreamBroken || !c.Session.Owns(street.Owner)) return;
                // Same order as GameDispatcher -> ReconcileAsync. Never queue behind gameplay.
                if (!operations.Wait(0)) continue;
                try
                {
                    if (!delivery.Wait(0)) continue;
                    try
                    {
                        if (!ReferenceEquals(viewer.StreetView, street) || !c.Session.Owns(street.Owner)) return;
                        if (c.QuestDungeonMenu || c.QuestAdventure != null || c.PendingReturnTownCharacterId.HasValue ||
                            viewer.CompanionViewScope != street.Scope || c.QuestTownId != street.Scope.Town ||
                            c.QuestTownArea != street.Scope.Area || c.Cn115ServerNo != street.Scope.Server ||
                            c.Cn115ChannelNo != street.Scope.Channel || viewer.ReloadEpoch != street.Scope.Reload)
                            continue;
                        var actor = Snapshot(viewer);
                        bool privateRoom = street.Scope is { Town: 38, Area: 1 } && !IsStreetArea(38, 1);
                        if (!privateRoom && (actor == null || actor.Identity != street.Owner)) continue;
                        if ((!privateRoom && TownPopulation() != street.Count)
                            || await WalkScriptsAsync(viewer, street, Environment.TickCount64, ct).ConfigureAwait(false))
                        {
                            await ReconcileTownCompanionsAsync(viewer, ct).ConfigureAwait(false);
                            return;
                        }
                        if (actor != null && street.Count > 0)
                            await WalkTickAsync(viewer, street, actor, Environment.TickCount64, ct).ConfigureAwait(false);
                    }
                    finally { delivery.Release(); }
                }
                finally { operations.Release(); }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e)
        {
            log.Write(ProtocolLogLevel.Warn, "AI-TOWN", $"Street walk stopped: {e.GetType().Name}", c.ConnectionId);
        }
    }

    private async Task WalkTickAsync(Projection viewer, Street street, Actor leader, long now, CancellationToken ct)
    {
        int moving = 0;
        foreach (Guest guest in street.Guests)
        {
            if (guest.Goal == 0 || !viewer.VisibleCompanions.TryGetValue(guest.Bot.Character.Id, out var prev)) continue;
            int dx = guest.Goal - guest.X;
            int distance = (int)(Math.Min(now - guest.Started, 1000L) * 223 / 1000);
            if (distance >= Math.Abs(dx))
            {
                await SendCompanionMotion(viewer, prev, guest.Goal, guest.Y, 5, 100, ct).ConfigureAwait(false);
                guest.X = guest.Goal;
                guest.Goal = 0;
                guest.Ready = now + Random.Shared.Next(12000, 50000);
                continue;
            }
            ++moving;
            ushort x = (ushort)(guest.X + Math.Sign(dx) * distance);
            if (Math.Abs(x - prev.X) >= 48)
                await SendCompanionMotion(viewer, prev, x, guest.Y, prev.Motion, 100, ct).ConfigureAwait(false);
        }

        int cap = Math.Clamp((street.Guests.Length + 19) / 20, 1, 5);
        if (moving >= cap || now < street.NextStart) return;
        var random = Random.Shared;
        street.NextStart = now + random.Next(2200, 5300) / cap;
        // The guest list is shuffled at placement, entrance visitors first. Rotate
        // through that order, leaving a quarter of a large crowd permanently at rest.
        for (int i = 0; i < street.Guests.Length; ++i)
        {
            int index = street.Cursor;
            street.Cursor = (index + 1) % street.Guests.Length;
            if (street.Guests.Length >= 12 && index % 4 == 3) continue;
            Guest guest = street.Guests[index];
            if (guest.Script != null) continue; // Scripted movement is never a random walk.
            long id = guest.Bot.Character.Id;
            if (guest.Goal != 0 || guest.Ready > now || Array.IndexOf(street.Followers, id) >= 0
                || !viewer.VisibleCompanions.TryGetValue(id, out var prev)) continue;
            int sign = random.Next(2) == 0 ? -1 : 1;
            // Prefer a substantial walk on open streets, shorter only in a narrow alley.
            for (int length = random.Next(130, 211); length >= 48; length /= 2)
            {
                int goal = guest.X + sign * length;
                if (!CanWalk(goal) && !CanWalk(goal = guest.X - sign * length)) continue;
                byte action = goal < guest.X ? (byte)4 : (byte)6;
                await SendCompanionMotion(viewer, prev, guest.X, guest.Y, action, 100, ct).ConfigureAwait(false);
                guest.Goal = (ushort)goal;
                guest.Started = now;
                return; // never start a synchronized wave
            }

            bool CanWalk(int x)
            {
                if (!botPlacement.CanWalk(street.Scope.Town, street.Scope.Area,
                    street.AnchorX, street.AnchorY, guest.X, guest.Y, x)) return false;
                // Don't stop on top of the player or another visitor's destination.
                if (Math.Abs(x - leader.X) < 60 && Math.Abs(guest.Y - leader.Y) < 30) return false;
                foreach (var other in street.Guests)
                {
                    if (other == guest || Math.Abs(guest.Y - other.Y) > 12) continue;
                    int end = other.Goal == 0 ? other.X : other.Goal;
                    if (Math.Abs(end - x) < 28) return false;
                }
                return true;
            }
        }
    }

    private async Task SendCompanionMotion(Projection viewer, SeenCompanion prev, ushort x, ushort y,
        byte action, ushort speed, CancellationToken ct)
    {
        await Send(viewer.Connection, 22, Cn110TownMotion.Notify(prev.Actor, new(x, y, action, speed)), ct).ConfigureAwait(false);
        viewer.VisibleCompanions[prev.Actor] = prev with { X = x, Y = y, Motion = action, Speed = speed };
    }
}
