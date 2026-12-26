#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

internal sealed class Cn110OrdinaryPartyR175
{
    internal sealed record Participant(
        long Account,
        long Character,
        byte Seat,
        GameConnectionState Connection,
        CharacterRecord Player,
        QuestAdventureState State,
        LogicalSession.IdentityStamp Identity)
    {
        internal bool Current => !Connection.StreamBroken && !Connection.Disconnected.IsCancellationRequested &&
            Connection.Session.Owns(Identity) && ReferenceEquals(Connection.QuestAdventure, State);
    }

    internal object Gate { get; } = new();
    internal bool SharedLoading { get; set; }
    internal Dictionary<QuestAdventureState, (int Room, int Layer, byte[] Frame)> Loading { get; } = new();
    internal List<Participant> Members { get; } = new();
    internal ConcurrentDictionary<(int Room, int Layer, ushort Actor), byte[]> Deaths { get; } = new();
}

public sealed partial class QuestAdventureState
{
    internal Cn110OrdinaryPartyR175? OrdinaryPartyR175 { get; set; }
}

public sealed partial class Cn115PartyDirectory
{
    // C42 closes the leaver's checkpoint first. Only detach that seat, keeping
    // the active run bound for its remaining owners until their own exit.
    internal Snapshot? DetachOrdinaryMember(GameConnectionState c, string runId)
    {
        using (gate.EnterScope())
        {
            Party? p = parties.Values.SingleOrDefault(p => p.RunId == runId);
            if (p == null || p.Options.Mode != 0 || p.Closing || p.Members.Count < 2) return null;
            Member? leaving = p.Members.SingleOrDefault(m => Owns(m, c));
            if (leaving == null) return null;
            p.Members.Remove(leaving);
            Member first = p.Members.MinBy(m => m.Seat)!;
            if (p.Leader == leaving.Character) p.Leader = first.Character;
            if (p.RunOwner?.Character == leaving.Character)
                p.RunOwner = new SavedMember(first.Account, first.Character, first.Seat);
            return p.Capture();
        }
    }

    internal bool TryStartOrdinaryR175(
        GameConnectionState leader,
        Snapshot expected,
        string runId,
        Func<bool> start)
    {
        using (gate.EnterScope())
        {
            if (!parties.TryGetValue(expected.Id, out Party? party) || party.Closing || party.RunId != null ||
                party.Leader != leader.Session.SelectedCharacterId || party.Leader != expected.Leader ||
                party.Server != leader.Cn115ServerNo || party.Channel != leader.Cn115ChannelNo ||
                (party.Options.Mode != expected.Options.Mode || (party.Options.Mode != 0 && party.Options.Mode != 32)) || !party.Capture().Members.SequenceEqual(expected.Members) ||
                !start()) return false;
            party.RunId = runId;
            party.RunOwner = expected.Members.OrderBy(member => member.Seat)
                .Select(member => new SavedMember(member.Account, member.Character, member.Seat)).First();
            party.Invitations.Clear();
            return true;
        }
    }
}

public sealed partial class Cn115QuestAdventure
{
    public Cn115PartyCreateHandler? OrdinaryPartyPublisher { get; set; }

    private async Task SendPartyMenuStateAsync(GameConnectionState c, long id, bool open, CancellationToken ct)
    {
        var party = OrdinaryPartiesR175?.Find(c);
        if (party == null || party.Options.Mode != 0 || party.Leader != id || party.Members.Length < 2) return;
        byte[] body = new byte[16];
        body[0] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), checked((ushort)id));
        body[3] = (byte)(open ? 1 : 0);
        foreach (var member in party.Members)
            if (member.Current && member.Connection != c && member.Connection!.QuestAdventure == null)
                await Send(member.Connection, 0, 3, body, ct);
    }

    // Buffer C37 outside the expanded per-character handler. Each player
    // still pays their own fatigue and runs their own normal load sequence.
    internal async Task<bool> DispatchOrdinaryAsync(GameConnectionState c, ushort op, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var run = c.QuestAdventure;
        if (op != 37 || frame.Length != 29 || run == null || run.Loaded ||
            run.OrdinaryPartyR175 is not { SharedLoading: true } team)
            return await HandleAsync(c, op, frame, ct);
        if (c.Cn115KeyMaterial is not { Length: 334 } keys ||
            Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), false).AsSpan().IndexOfAnyExcept((byte)0) >= 0)
            return true;
        lock (team.Gate)
        {
            if (!team.Members.Any(m => m.Current && m.Connection == c && m.State == run)) return true;
            team.Loading[run] = (run.Room, run.Layer, frame.ToArray());
        }
        await ReleaseOrdinaryLoadingAsync(run, ct);
        return true;
    }

    public async Task ReleaseOrdinaryLoadingAsync(QuestAdventureState? run, CancellationToken ct)
    {
        if (run?.OrdinaryPartyR175 is not { SharedLoading: true } team) return;
        List<(Cn110OrdinaryPartyR175.Participant Member, byte[] Frame)> ready = new();
        lock (team.Gate)
        {
            if (team.Loading.Count == 0) return;
            foreach (var member in team.Members)
            {
                if (!member.Current || member.State.Loaded) continue;
                if (!team.Loading.TryGetValue(member.State, out var load) ||
                    load.Room != member.State.Room || load.Layer != member.State.Layer) return;
                ready.Add((member, load.Frame));
            }
            team.Loading.Clear();
        }
        foreach (var (member, frame) in ready)
        {
            if (!member.Current || member.State.Loaded) continue;
            try
            {
                await HandleAsync(member.Connection, 37, frame, ct);
            }
            catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
            {
                _log.Write(ProtocolLogLevel.Warn, "PARTY", "Ordinary load deferred: " + ex.Message, member.Connection.ConnectionId);
            }
        }
    }

    private async Task LeaveOrdinaryEarlyAsync(GameConnectionState c, QuestAdventureState run, CancellationToken ct)
    {
        if (run.Settled || run.OrdinaryPartyR175 is not { SharedLoading: true } || OrdinaryPartyPublisher == null) return;
        var remaining = OrdinaryPartiesR175?.DetachOrdinaryMember(c, run.RunId);
        if (remaining == null) return;
        if (Cn110OrdinaryPartyPersistenceR175.TryGetValue(run, out var binding))
        {
            lock (binding.Cohort.Gate)
                binding.Cohort.States.Remove((binding.Account, binding.Character));
        }
        await Cn115PartyCreateHandler.Send(c, 0, PartyCn115.Roster, PartyCn115.EncodeDisband(remaining.Id, remaining.Server, remaining.Channel), ct);
        await OrdinaryPartyPublisher.PublishAsync(remaining, ct);
        await ReleaseOrdinaryLoadingAsync(run, ct);
    }
}
