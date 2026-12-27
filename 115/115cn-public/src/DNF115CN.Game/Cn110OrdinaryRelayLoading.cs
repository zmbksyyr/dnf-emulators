#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using Participant = DNF115CN.Game.Protocol.Cn110OrdinaryPartyR175.Participant;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    // Only the ordinary relay route needs a shared start. The native C37 handler
    // still validates each connection and owns fatigue, drops and all N30 effects.
    private sealed record LoadReport(Participant Owner, int Room, int Layer, int Generation, byte[] Frame)
    {
        public bool Applies(Participant p) => ReferenceEquals(Owner, p) && p.Current &&
            !p.State.Loaded && Room == p.State.Room && Layer == p.State.Layer && Generation == p.State.RoomGeneration;
    }

    private readonly ConditionalWeakTable<Cn110OrdinaryPartyR175, Dictionary<byte, LoadReport>> pendingLoads = new();

    // The ordinary relay map is shared. A tuner, training or other dedicated
    // adventure still needs the native per-recipient map position.
    private bool SharedRelayMap(QuestAdventureState run) =>
        OrdinaryPartyPublisher?.PeerRelay != null && run.TunerBattle == null &&
        OrdinaryPartiesR175?.FindRun(run.RunId) is { Closing: false } party &&
        Cn110OrdinaryPartyR175.SharesRoom(party.Options.Mode, run.Profile);

    internal async Task<bool> QueueRelayLoadAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var run = c.QuestAdventure;
        if (OrdinaryPartyPublisher?.PeerRelay == null || run?.OrdinaryPartyR175 is not { } team ||
            run.Loaded || frame.Length != 29 || OrdinaryPartiesR175?.FindRun(run.RunId) is not { } party ||
            !Cn110OrdinaryPartyR175.SharesRoom(party.Options.Mode, run.Profile)) return false;
        if (c.Cn115KeyMaterial is not { Length: 334 } material ||
            Cn115PacketCipher.Transform(material, 37, frame.Span[13..], encrypt: false).AsSpan().IndexOfAnyExcept((byte)0) >= 0)
            return true;
        ct.ThrowIfCancellationRequested();
        lock (team.Gate)
        {
            Participant? owner = team.Members.FirstOrDefault(m => m.Connection == c && m.State == run && m.Current);
            if (owner == null || !party.Members.Any(m => m.Connection == c && m.Current)) return true;
            pendingLoads.GetOrCreateValue(team)[owner.Seat] = new(owner, run.Room, run.Layer, run.RoomGeneration, frame.ToArray());
        }
        await ReleaseRelayLoadAsync(run, ct);
        return true;
    }

    // Called after a valid report, a disconnect, or an explicit in-dungeon leave.
    // Never wait inside the dispatcher: it serializes input from all connections.
    public async Task ReleaseRelayLoadAsync(QuestAdventureState? run, CancellationToken ct)
    {
        if (run?.OrdinaryPartyR175 is not { } team || !pendingLoads.TryGetValue(team, out var reports)) return;
        var ready = new List<LoadReport>();
        lock (team.Gate)
        {
            foreach (var p in team.Members)
            {
                if (!p.Current || p.State.Loaded) continue;
                if (!reports.TryGetValue(p.Seat, out var report) || !report.Applies(p)) return;
                ready.Add(report);
            }
            reports.Clear();
        }
        foreach (var report in ready)
        {
            var member = report.Owner;
            if (!report.Applies(member) || !team.Members.Any(p => ReferenceEquals(p, member))) continue;
            try
            {
                using var peer = CancellationTokenSource.CreateLinkedTokenSource(member.Connection.Disconnected);
                peer.CancelAfter(TimeSpan.FromSeconds(3));
                await HandleAsync(member.Connection, 37, report.Frame, peer.Token);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException)
            {
                _log.Write(ProtocolLogLevel.Warn, "PARTY", "Isolated interrupted C37 delivery", member.Connection.ConnectionId);
            }
        }
        ct.ThrowIfCancellationRequested();
    }

    private async Task PrepareRelayMemberEntryAsync(Participant member, CancellationToken ct)
    {
        if (!member.Current) return;
        await EnterDungeonGateAsync(member.Connection, member.Player, ct);
        if (member.Current) await Send(member.Connection, 0, 27, Convert.FromHexString(member.State.Profile.SelectionHex), ct);
    }

    private async Task RelayPartyMenuAsync(GameConnectionState leader, long actor, bool open, CancellationToken ct)
    {
        if (OrdinaryPartyPublisher?.PeerRelay is not { } relay ||
            OrdinaryPartiesR175?.Find(leader) is not { RunId: null } party ||
            party.Leader != actor || !relay.Matches(party)) return;
        byte[] notice = new byte[16];
        notice[0] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(notice.AsSpan(1), checked((ushort)actor));
        notice[3] = open ? (byte)1 : (byte)0;
        foreach (var member in party.Members)
        {
            if (!member.Current || member.Connection == leader || member.Connection!.QuestAdventure != null) continue;
            try
            {
                await Send(member.Connection, 0, 3, notice, ct);
            }
            catch (IOException)
            {
                _log.Write(ProtocolLogLevel.Warn, "PARTY", "Interrupted peer menu notification");
            }
        }
    }
}
