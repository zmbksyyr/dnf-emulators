#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using DNF115CN.Protocol.Game;
using Member = DNF115CN.Game.Protocol.Cn115PartyDirectory.Member;
using Snapshot = DNF115CN.Game.Protocol.Cn115PartyDirectory.Snapshot;

namespace DNF115CN.Game.Protocol;

// Owned by the game operation gate. The dedicated relay shares the configured
// port range, not the ordinary party id space or its reconciliation loop.
public sealed class Cn115RaidLinks(Cn115PeerRelay relay, IPAddress advertised) : IDisposable
{
    public readonly record struct Scope(uint Raid, byte Party);
    public readonly record struct Peer(byte Seat, ushort Actor, GameConnectionState Connection);

    private sealed class Squad(Peer[] peers, Snapshot party)
    {
        internal readonly Peer[] Peers = peers;
        internal readonly Snapshot Party = party;
        internal readonly byte[] Reports = new byte[8];
        internal readonly HashSet<Peer> Pending = new(peers);
        internal bool Confirmed;
    }

    private readonly Dictionary<Scope, Squad> squads = new();
    private ushort nextId;

    // A relay id is local only. Never truncate a raid key or use it as a party id.
    private ushort Allocate()
    {
        var used = relay.ActivePartyIds().ToHashSet();
        for (int i = 0; i < ushort.MaxValue - 1; i++)
        {
            nextId = nextId >= ushort.MaxValue - 1 ? (ushort)1 : (ushort)(nextId + 1);
            if (!used.Contains(nextId)) return nextId;
        }
        throw new InvalidDataException("No free combat squad id");
    }

    public bool Bind(Scope scope, IReadOnlyList<Peer> roster)
    {
        var peers = roster.OrderBy(p => p.Seat).ToArray();
        if (scope.Raid == 0 || scope.Party == 0 || peers.Length > 8 ||
            peers.Any(p => p.Seat >= 8 || p.Actor is 0 or ushort.MaxValue || p.Connection == null) ||
            peers.DistinctBy(p => p.Seat).Count() != peers.Length ||
            peers.DistinctBy(p => p.Actor).Count() != peers.Length ||
            peers.DistinctBy(p => p.Connection.ConnectionId).Count() != peers.Length)
        {
            Remove(scope);
            throw new InvalidDataException("Invalid combat squad peer mapping");
        }
        squads.TryGetValue(scope, out var previous);
        if (peers.Length < 2)
        {
            Remove(scope);
            return previous != null;
        }
        if (previous != null && previous.Peers.SequenceEqual(peers) && relay.Matches(previous.Party))
            return false;

        var leader = peers[0].Connection;
        var members = peers.Select(p => new Member(p.Connection.Session.AccountId ?? 0, p.Actor, p.Seat, p.Connection)).ToArray();
        var snapshot = new Snapshot(previous?.Party.Id ?? Allocate(), leader.Cn115ServerNo, leader.Cn115ChannelNo,
            peers[0].Actor, new(0, 0, [], 8, 0, 0, 0, 0, 0, 0, [], 0, 0, 0, 0, 0), members, null);
        // The relay reserves every directed leg or none. On rebind it retires
        // all old ports and rechecks the selection stamps, even for reused TCP.
        if (!relay.TryBindRaid(snapshot))
        {
            Remove(scope);
            return false;
        }
        squads[scope] = new Squad(peers, snapshot);
        return true;
    }

    public byte[]? Endpoints(Scope scope, Peer recipient)
    {
        if (!squads.TryGetValue(scope, out var squad) || !squad.Peers.Contains(recipient) ||
            !relay.Matches(squad.Party)) return null;
        var rows = new List<PartyCn115.UdpEndpoint>();
        foreach (var other in squad.Peers)
        {
            if (recipient == other) continue;
            if (relay.Port(squad.Party.Id, recipient.Actor, other.Actor) is not ushort port) return null;
            rows.Add(new PartyCn115.UdpEndpoint(other.Actor, advertised, advertised, port, NatType: 5, Mtu: 1472));
        }
        return PartyCn115.EncodeUserUdpEndpoints(rows);
    }

    // C2116 and N2373 use positions in the N9 combat roster, not global raid seats.
    public IReadOnlyDictionary<Peer, byte[]>? Report(Scope scope, Peer sender, ReadOnlySpan<byte> report)
    {
        if (!squads.TryGetValue(scope, out var squad) || squad.Confirmed || !squad.Peers.Contains(sender) ||
            report.Length != 16 || report[7] is not (2 or 3) || !relay.Matches(squad.Party)) return null;
        byte target = report[5];
        if (target == sender.Seat || !squad.Peers.Any(p => p.Seat == target)) return null;
        squad.Reports[sender.Seat] |= (byte)(1 << target);
        foreach (var owner in squad.Peers)
        foreach (var other in squad.Peers)
            if (other != owner && (squad.Reports[owner.Seat] & (1 << other.Seat)) == 0) return null;

        var result = new Dictionary<Peer, byte[]>();
        foreach (var owner in squad.Peers)
        {
            byte[] body = new byte[24];
            foreach (var other in squad.Peers)
            {
                if (other == owner) continue;
                body[1 + 2 * other.Seat] = 2;
                body[2 + 2 * other.Seat] = 1;
            }
            result.Add(owner, body);
        }
        squad.Confirmed = true;
        return result;
    }

    internal bool NeedsEndpoints(Scope scope, Peer peer) =>
        squads.TryGetValue(scope, out var squad) && squad.Pending.Contains(peer);

    internal void Published(Scope scope, Peer peer)
    {
        if (squads.TryGetValue(scope, out var squad)) squad.Pending.Remove(peer);
    }

    internal void RetryConfirmation(Scope scope)
    {
        if (squads.TryGetValue(scope, out var squad)) squad.Confirmed = false;
    }

    public void Remove(Scope scope)
    {
        if (squads.Remove(scope, out var squad)) relay.Remove(squad.Party.Id);
    }

    public void Dispose()
    {
        squads.Clear();
        relay.Dispose();
    }
}
