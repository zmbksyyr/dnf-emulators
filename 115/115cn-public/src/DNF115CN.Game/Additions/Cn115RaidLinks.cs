#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

// Owned by the game operation gate, just like the surrounding raid directory.
// Ordinary parties allocate 1..65534. Bucket 0 is reserved for the combat squads;
// its per-seat handles are local relay routing ids, never actor ids on the wire.
public sealed class Cn115RaidLinks(Cn115PeerRelay relay, IPAddress advertised) : IDisposable
{
    public readonly record struct Scope(uint Raid, byte Party);
    public readonly record struct Peer(byte Seat, ushort Actor, long Connection);
    private const ushort RelayBucket = 0;
    private sealed class Squad(Peer[] peers, long[] handles)
    {
        internal readonly Peer[] Peers = peers;
        internal readonly long[] Handles = handles;
        internal readonly byte[] Reports = new byte[8];
    }

    private long nextHandle;
    private readonly Dictionary<Scope, Squad> squads = new();

    public bool Bind(Scope scope, IReadOnlyList<Peer> roster)
    {
        Peer[] peers = roster.OrderBy(p => p.Seat).ToArray();
        if (scope.Raid == 0 || scope.Party == 0 || peers.Length > 8 ||
            peers.Any(p => p.Seat >= 8 || p.Actor is 0 or ushort.MaxValue) ||
            peers.Select(p => p.Seat).Distinct().Count() != peers.Length ||
            peers.Select(p => p.Actor).Distinct().Count() != peers.Length ||
            peers.Select(p => p.Connection).Distinct().Count() != peers.Length)
            throw new InvalidDataException("Invalid combat squad peer mapping");
        if (squads.TryGetValue(scope, out var old) && old.Peers.SequenceEqual(peers)) return false;
        if (peers.Length < 2)
        {
            Remove(scope);
            return old != null;
        }
        // Preserve links between unchanged seats, but never reuse a ready mask
        // or the old UDP socket of a reconnected player.
        long[] handles = peers.Select(p =>
        {
            int index = old == null ? -1 : Array.IndexOf(old.Peers, p);
            return index < 0 ? checked(++nextHandle) : old!.Handles[index];
        }).ToArray();
        squads[scope] = new Squad(peers, handles);
        if (old != null) Prune();
        return true;
    }

    public byte[]? Endpoints(Scope scope, Peer recipient)
    {
        if (!squads.TryGetValue(scope, out var squad)) return null;
        int self = Array.IndexOf(squad.Peers, recipient);
        if (self < 0) return null;
        List<PartyCn115.UdpEndpoint> rows = new();
        // Reserve the complete mesh before showing its first endpoint. A
        // shortage must not leave a half-created squad holding the port pool.
        for (int i = 0; i < squad.Peers.Length; i++)
        for (int j = i + 1; j < squad.Peers.Length; j++)
        {
            int source = self == j ? j : i;
            int target = self == j ? i : j;
            var endpoint = relay.Endpoint(RelayBucket, squad.Handles[source], squad.Handles[target]);
            if (endpoint == null)
            {
                Remove(scope);
                return null;
            }
            if (source == self)
                rows.Add(new PartyCn115.UdpEndpoint(squad.Peers[target].Actor, advertised, advertised,
                    checked((ushort)endpoint.Value.Port), NatType: 5, Mtu: 1472));
        }
        return PartyCn115.EncodeUserUdpEndpoints(rows);
    }

    // Same second-path handshake as Cn115PartyLinkHandler. C2116 and N2373
    // name positions in N9, not the global seats of the attacking force.
    public IReadOnlyDictionary<Peer, byte[]>? Report(Scope scope, Peer sender, ReadOnlySpan<byte> report)
    {
        if (!squads.TryGetValue(scope, out var squad) || !squad.Peers.Contains(sender) ||
            report.Length < 8 || (report[7] & 2) == 0) return null;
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
        return result;
    }

    public void Remove(Scope scope)
    {
        if (squads.Remove(scope)) Prune();
    }

    private void Prune() => relay.Retain(RelayBucket, squads.Values.SelectMany(s => s.Handles).ToHashSet());

    public void Dispose()
    {
        squads.Clear();
        Prune();
    }
}
