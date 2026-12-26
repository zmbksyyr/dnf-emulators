using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115AsrahanPrePreparation
{
    private sealed partial class Departure
    {
        public bool Result;
        public LogicalSession.IdentityStamp Identity;
    }

    private static Departure CreateDeparture(Cn115PartyDirectory.Snapshot party, Cn115PartyDirectory.Member member) =>
        new(party, member) { Identity = member.Connection.Session.ReadIdentity() };

    private sealed record ResultDepartureReceipt(LogicalSession.IdentityStamp Identity,
        ushort Party, string Run);

    // Connection lifetime bounds the receipts. Selection generations prevent a delayed
    // C13 from removing a newly selected character or a later party on that connection.
    private readonly ConditionalWeakTable<GameConnectionState, Dictionary<ushort, ResultDepartureReceipt>> resultDepartures = new();

    private bool HasResultDeparture(GameConnectionState c, ReadOnlyMemory<byte> frame) =>
        (frame.Length == 13 || frame.Length == 21) && resultDepartures.TryGetValue(c, out var receipts) &&
        receipts.ContainsKey(BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)));

    private async Task<bool> ReplayResultDeparture(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
        if (!resultDepartures.TryGetValue(c, out var receipts) || !receipts.TryGetValue(sequence, out var receipt))
            return false;
        if (!c.Session.Owns(receipt.Identity))
            throw new InvalidDataException("Asrahan departure belongs to an earlier character selection");
        var current = parties.Find(c);
        if (current != null && (current.Id != receipt.Party || current.RunId != receipt.Run))
            throw new InvalidDataException("Asrahan departure belongs to an earlier party");
        await RetryDepartures(ct);
        return true;
    }

    private async Task<bool> LeaveResultParty(GameConnectionState c, Cn115PartyDirectory.Snapshot party,
        ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (party.RunId == null) return false;
        var owner = Owner(c);
        var run = runs.Find(owner, party.RunId, Clock.GetUtcNow())
            ?? throw new InvalidDataException("Missing Asrahan departure run");
        if (run.State is not (AsrahanPreRun.RunState.Succeeded or AsrahanPreRun.RunState.Complete))
            return false;

        var member = run.Members.Single(m => m.Character == owner.Character && m.Account == owner.Account);
        if (!Live(c, member) || (member.Connection != 0 && member.Connection != c.ConnectionId))
            throw new InvalidDataException("Asrahan departure connection changed");

        // Native 9ece60 also reaches the ordinary result submit path when the
        // client asks to leave before the automatic result projection has set
        // Exited. Claim is independently receipted by AsrahanPreRunStore, while
        // the spiral quest grant has its own run receipt. Keeping both retryable
        // lets a second C13 finish task synchronization after a full quest bag or
        // a broken result response without drawing the raid reward twice.
        if (!run.Exited.Contains(owner.Character))
        {
            var stamp = c.Session.ReadIdentity();
            var now = Clock.GetUtcNow();
            if (!await PrepareMistClaimAsync(runs, rewards, SpiralQuest, characters, owner, party.RunId, now,
                () => c.Session.Owns(stamp) && !c.Disconnected.IsCancellationRequested,
                () => Task.CompletedTask)) return true;
            if (!c.Session.Owns(stamp) || c.Disconnected.IsCancellationRequested) return true;

            // Do not mark Exited until both inventory and quest projections were
            // delivered. The durable reward/task receipts make this safe to replay.
            var character = characters.Find(owner.Account, owner.Character);
            if (character == null) return true;
            await inventory.SendBagsAsync(c, character, ct);
            await adventure.PublishAsrahanPreQuests(c, ct);
            if (!c.Session.Owns(stamp) || c.Disconnected.IsCancellationRequested) return true;
            if (!Commit(owner, party.RunId, RequestKey(c, frame, "result-leave"), now, next =>
                {
                    if (!next.Exited.Contains(owner.Character) && !next.Exit(owner.Character))
                        throw new InvalidDataException("Asrahan result departure exit changed");
                })) return true;
            run = runs.Find(owner, party.RunId, now)
                ?? throw new InvalidDataException("Missing committed Asrahan result departure");
        }
        if (!run.Claims.Contains(owner.Character))
            throw new InvalidDataException("Asrahan departure reward pending");

        await FinishPartyDeparture(c, party, run, frame, result: true, ct);
        return true;
    }

    private async Task FinishPartyDeparture(GameConnectionState c, Cn115PartyDirectory.Snapshot party,
        AsrahanPreRun run, ReadOnlyMemory<byte> frame, bool result, CancellationToken ct)
    {
        var owner = Owner(c);
        var departing = party.Members.Single(m => m.Character == owner.Character && m.Account == owner.Account && m.Connection == c);
        var activeMembers = run.Members.Where(m => !m.Expired && !run.Exited.Contains(m.Character))
            .Select(m => m.Character).ToHashSet();
        var remaining = party.Members.Where(m => m.Character != owner.Character && activeMembers.Contains(m.Character))
            .OrderBy(m => m.Seat).ToArray();
        long leader = remaining.Any(m => m.Character == party.Leader)
            ? party.Leader : remaining.FirstOrDefault()?.Character ?? run.Leader;
        parties.PruneRun(party.RunId, leader, remaining.Select(m => m.Character).ToHashSet());
        if (run.Closed) parties.ReleaseRun(party.RunId, disband: false);
        if (battles.TryGetValue(party.RunId, out var battle))
            battle.Roster.RemoveAll(m => m.Character == owner.Character && m.Connection == c);
        if (connections.TryGetValue(owner.Character, out var connection) && connection == c)
            connections.Remove(owner.Character);

        var departure = CreateDeparture(party, departing);
        departure.Result = result;
        departures[(c.ConnectionId, owner.Character)] = departure;
        ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
        resultDepartures.GetOrCreateValue(c)[sequence] = new(c.Session.ReadIdentity(), party.Id, party.RunId);
        StartTimer();
        await RetryDepartures(ct);
    }
}
