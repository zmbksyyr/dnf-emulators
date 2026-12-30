#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Member = DNF115CN.Game.Protocol.Cn115PartyDirectory.Member;
using Snapshot = DNF115CN.Game.Protocol.Cn115PartyDirectory.Snapshot;

namespace DNF115CN.Game.Protocol;

// N11 for human peers. Raid squads own a separate relay instance. Every ordered pair has a distinct local
// port. Only the port of the TCP peer's UDP source is learned, never a target
// from the packet body, the launcher, or a client-supplied address.
public sealed class Cn115PeerRelay : IDisposable
{
    private sealed class Leg(Member owner, Socket socket, ushort port)
    {
        public readonly Member Owner = owner;
        public readonly IPAddress Address = owner.Connection!.PeerAddress!.MapToIPv4();
        public readonly Socket Socket = socket;
        public readonly ushort Port = port;
        public volatile IPEndPoint? Source;
    }

    private sealed class Team(Snapshot party, Member[] members)
    {
        public readonly byte Server = party.Server, Channel = party.Channel;
        public readonly Member[] Members = members;
        public readonly Dictionary<(long Self, long Peer), Leg> Legs = new();
        public volatile bool Closed;
    }

    private readonly object gate = new();
    private readonly Dictionary<ushort, Team> teams = new();
    private readonly Dictionary<IPEndPoint, Member> sources = new();
    private readonly IPAddress bind;
    private readonly int first, count;
    private int cursor;
    private bool disposed;

    public Cn115PeerRelay(IPAddress bind, int firstPort, int portCount)
    {
        ArgumentNullException.ThrowIfNull(bind);
        if (bind.AddressFamily != AddressFamily.InterNetwork ||
            (!bind.Equals(IPAddress.Any) && !Unicast(bind)))
            throw new ArgumentException("Expected an IPv4 game bind address.", nameof(bind));
        if (firstPort is < 1024 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(firstPort));
        if (portCount < 2 || portCount > 65536 - firstPort)
            throw new ArgumentOutOfRangeException(nameof(portCount));
        this.bind = bind;
        first = firstPort;
        count = portCount;
    }

    private static bool Unicast(IPAddress address) =>
        (address.AddressFamily == AddressFamily.InterNetwork || address.IsIPv4MappedToIPv6) &&
        address.MapToIPv4().GetAddressBytes()[0] is > 0 and < 224;

    private static bool Same(Team team, Snapshot party)
    {
        if (party.Closing || party.Options.Mode != 0 || party.Members.Length != team.Members.Length ||
            party.Channel != team.Channel || party.Server != team.Server) return false;
        int seen = 0;
        foreach (var m in party.Members)
        {
            // Capture() retains the member objects. Rejoining the same seat
            // must never inherit the old UDP source, even on the same TCP link.
            if (m.Connection == null || !m.Current || m.Connection.Cn115ServerNo != party.Server ||
                m.Connection.Cn115ChannelNo != party.Channel || !team.Members.Contains(m, ReferenceEqualityComparer.Instance) ||
                (seen & (1 << m.Seat)) != 0) return false;
            seen |= 1 << m.Seat;
        }
        return true;
    }

    public bool Matches(Snapshot party)
    {
        lock (gate)
            return teams.TryGetValue(party.Id, out var team) && Same(team, party);
    }

    public ushort[] ActivePartyIds()
    {
        lock (gate) return teams.Keys.ToArray();
    }

    // Replacing any connection/selection/seat invalidates all old paths. An
    // unchanged publication (for example a HUD refresh) preserves learned ports.
    public bool TryBind(Snapshot party) => TryBind(party, 4);

    internal bool TryBindRaid(Snapshot party) => TryBind(party, 8);

    private bool TryBind(Snapshot party, int capacity)
    {
        lock (gate)
        {
            if (disposed) return false;
            HashSet<ushort>? retired = null;
            if (teams.TryGetValue(party.Id, out var previous))
            {
                if (Same(previous, party)) return true;
                // Don't let late datagrams from the old roster pin the freshly
                // published paths when the allocation cursor wraps around.
                retired = previous.Legs.Values.Select(leg => leg.Port).ToHashSet();
                Remove(party.Id);
            }
            if (party.Id is 0 or ushort.MaxValue || party.Closing || party.Options.Mode != 0 ||
                party.Members.Length < 2 || party.Members.Length > capacity) return false;
            var players = party.Members.ToArray();
            if (players.Length * (players.Length - 1) > count - (retired?.Count ?? 0) - teams.Values.Sum(t => t.Legs.Count) ||
                players.Any(m => m.Account <= 0 || m.Character is <= 0 or >= ushort.MaxValue || m.Seat >= capacity ||
                    m.Connection?.PeerAddress is not { } ip || !Unicast(ip)) ||
                players.DistinctBy(m => m.Account).Count() != players.Length ||
                players.DistinctBy(m => m.Character).Count() != players.Length ||
                players.DistinctBy(m => m.Connection!.ConnectionId).Count() != players.Length ||
                teams.Values.Any(t => t.Members.Any(active => players.Any(m =>
                    m.Character == active.Character || m.Connection!.ConnectionId == active.Connection!.ConnectionId))))
                return false;
            var team = new Team(party, players);
            if (!Same(team, party)) return false;
            try
            {
                foreach (var self in players)
                foreach (var peer in players)
                {
                    if (self == peer) continue;
                    if (Open(self, retired) is not { } leg) return false;
                    team.Legs.Add((self.Character, peer.Character), leg);
                }
                if (!Same(team, party)) return false;
                teams.Add(party.Id, team);
            }
            catch (SocketException) { return false; }
            finally
            {
                if (!teams.ContainsKey(party.Id)) Close(team);
            }
            foreach (var (pair, leg) in team.Legs)
                _ = ReceiveAsync(party.Id, team, leg, team.Legs[(pair.Peer, pair.Self)]);
            return !team.Closed;
        }
    }

    public ushort? Port(ushort partyId, long selfCharacter, long peerCharacter)
    {
        lock (gate)
            return teams.TryGetValue(partyId, out var team) &&
                team.Legs.TryGetValue((selfCharacter, peerCharacter), out var leg) && team.Members.All(m => m.Current)
                ? leg.Port : null;
    }

    private Leg? Open(Member owner, HashSet<ushort>? retired)
    {
        for (int i = 0; i < count; i++)
        {
            ushort port = (ushort)(first + cursor);
            cursor = (cursor + 1) % count;
            if (retired?.Contains(port) == true) continue;
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            try
            {
                socket.ExclusiveAddressUse = true;
                socket.Bind(new IPEndPoint(bind, port));
                return new Leg(owner, socket, port);
            }
            catch (SocketException ex) when (ex.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied)
            {
                socket.Dispose();
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
        return null;
    }

    // Keep the first source fixed until a roster change. One player may use
    // the same local socket for several party members, but another may not.
    private bool Accept(Team team, Leg leg, IPEndPoint source)
    {
        if (leg.Source is { } known) return source.Equals(known);
        if (!source.Address.Equals(leg.Address) || source.Port < 1024) return false;
        lock (gate)
        {
            if (team.Closed || !leg.Owner.Current ||
                (sources.TryGetValue(source, out var member) && member != leg.Owner)) return false;
            sources[source] = leg.Owner;
            leg.Source = source;
            return true;
        }
    }

    private async Task ReceiveAsync(ushort id, Team team, Leg incoming, Leg outgoing)
    {
        byte[] buffer = new byte[2049];
        var any = new IPEndPoint(IPAddress.Any, 0);
        while (!team.Closed)
        {
            try
            {
                var result = await incoming.Socket.ReceiveFromAsync(buffer.AsMemory(), SocketFlags.None, any).ConfigureAwait(false);
                if (team.Closed || result.ReceivedBytes is 0 or > 2048 ||
                    !incoming.Owner.Current || !outgoing.Owner.Current ||
                    !Accept(team, incoming, (IPEndPoint)result.RemoteEndPoint) ||
                    outgoing.Source is not { } target) continue;
                await outgoing.Socket.SendToAsync(buffer.AsMemory(0, result.ReceivedBytes), SocketFlags.None, target)
                    .ConfigureAwait(false);
            }
            catch (SocketException ex) when (ex.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionRefused
                or SocketError.MessageSize) { }
            catch (Exception ex) when (ex is ObjectDisposedException or SocketException)
            {
                if (team.Closed) return;
                lock (gate)
                    if (teams.TryGetValue(id, out var current) && team == current) Remove(id);
                return;
            }
        }
    }

    private void Close(Team team)
    {
        team.Closed = true;
        foreach (var leg in team.Legs.Values)
        {
            if (leg.Source is { } source) sources.Remove(source);
            leg.Socket.Dispose();
        }
    }

    public void Remove(ushort partyId)
    {
        lock (gate)
            if (teams.Remove(partyId, out var team)) Close(team);
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            foreach (var team in teams.Values) Close(team);
            teams.Clear();
        }
    }
}
