using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // Native client 4B8B136 registers with {U16 kind=0,U16 size=13,
    // U32 source,U32 destination,U8 compressed=0}; both IDs are its login ID.
    // 4B8B775 sends kind=2 keepalives. 4B8B89D..4B8B8A3 explicitly
    // sets data kind=1 before compression/send. Data is delivered
    // to 4341D30, which checks destination@8 before consuming the peer payload.
    private sealed record RelayConnection(GameSession Owner, TcpClient Client, SemaphoreSlim WriteGate);
    private sealed record PendingDuelRelayFrame(GameSession Owner, byte[] Frame, DateTime CreatedUtc);
    private readonly ConcurrentDictionary<uint, RelayConnection> _relayClients = new();
    private readonly ConcurrentDictionary<uint, ConcurrentQueue<PendingDuelRelayFrame>> _pendingDuelRelayFrames = new();
    private readonly SemaphoreSlim _relayCapacity = new(64, 64);
    private int _relayRejectedHeaders;

    public async Task RunRelayAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(ct); }
            catch (OperationCanceledException) { break; }
            if (!_relayCapacity.Wait(0)) { client.Dispose(); continue; }
            _ = HandleRelayAsync(client, ct);
        }
    }

    private static async Task<byte[]> ReadRelayFrameAsync(Stream stream, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        byte[] header = new byte[13];
        await stream.ReadExactlyAsync(header, timeout.Token);
        int length = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(2));
        if (length < 13 || length > 8192) throw new InvalidDataException("relay frame bounds");
        byte[] frame = new byte[length];
        header.CopyTo(frame, 0);
        if (length > 13) await stream.ReadExactlyAsync(frame.AsMemory(13), timeout.Token);
        return frame;
    }

    // LOGIN sends a connection-specific 32-bit ID to its owner. Party/duel
    // N11 only publishes Peer. Never accept a teammate's public ID as a login.
    private readonly ConcurrentDictionary<int, GameSession> _relayLogins = new();

    private int ReserveRelayLogin(GameSession s)
    {
        int id;
        do { id = System.Security.Cryptography.RandomNumberGenerator.GetInt32(65536, int.MaxValue); }
        while (id == s.Peer || !_relayLogins.TryAdd(id, s));
        return s.RelayLoginId = id;
    }

    private GameSession? FindRelayOwner(uint login, string address)
    {
        if (!_relayLogins.TryGetValue((int)login, out var s) || s.RelayLoginId != login ||
            s.Stream == null || !CurrentPlayer(s)) return null;
        // A launcher-verified account (including its one-use channel handoff)
        // may route the relay through a different or changing network.
        if (s.LauncherAccount.Length != 0)
            return s.LauncherAccount == s.Account ? s : null;
        return s.RemoteAddress == address ? s : null;
    }

    private static byte[] RelayDelivery(byte[] frame, GameSession destination)
    {
        var outgoing = (byte[])frame.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(outgoing.AsSpan(8), (uint)destination.RelayLoginId);
        return outgoing;
    }

    private bool RelayMembers(GameSession from, GameSession to)
    {
        if (!CurrentPlayer(from) || !CurrentPlayer(to) || from == to ||
            from.GamePort != to.GamePort ||
            (from.DungeonId != to.DungeonId && !(from.Phase=="Town" && to.Phase=="Town"))) return false;

        // Free-duel room members are not party members. Keep their native P2P
        // combat relay scoped to the exact same server-owned room instead of
        // dropping every frame on the party-only path below.
        if (_duelMembership.TryGetValue(from, out var fromDuelRoom) &&
            _duelMembership.TryGetValue(to, out var toDuelRoom) &&
            ReferenceEquals(fromDuelRoom, toDuelRoom) &&
            from.Phase == "DuelRoom" && to.Phase == "DuelRoom") return true;

        if (from.PartyId == 0 || from.PartyId != to.PartyId) return false;
        var members = _parties.Members(from.PartyId);
        return members.Any(m => m.Item1 == from.Account && m.Item2 == (uint)from.Selected!.Id) &&
               members.Any(m => m.Item1 == to.Account && m.Item2 == (uint)to.Selected!.Id);
    }

    private bool SameSpecialParty(GameSession a, GameSession b, uint party)
    {
        return party != 0 && a != b && a.GamePort == b.GamePort &&
            a.PartyId == party && b.PartyId == party &&
            a.SpecialRunPartyId == party && b.SpecialRunPartyId == party &&
            a.SpecialRunKind != 0 && a.SpecialRunKind == b.SpecialRunKind &&
            CurrentPlayer(a) && CurrentPlayer(b);
    }

    // C16/C42 own _partyGate while moving members individually between town
    // and a dungeon. Keep a reliable frame on the original reader until that
    // operation finishes so a later sequence number cannot overtake it.
    private async ValueTask<bool> RelayAfterTransitionAsync(GameSession a, GameSession b, CancellationToken ct)
    {
        uint party = a.PartyId;
        if (a.PartyId == b.PartyId && a.Phase == "Town" && b.Phase == "Town")
            return RelayMembers(a, b);
        if (!SameSpecialParty(a, b, party)) return false;
        uint dungeon = a.DungeonId != 0 ? a.DungeonId : b.DungeonId;
        if (a.DungeonId != 0 && b.DungeonId != 0 && a.DungeonId != b.DungeonId)
            return false;
        // If dispatch completed between the first check and this snapshot,
        // still validate both sessions against the original destination.
        if (!await _partyGate.WaitAsync(TimeSpan.FromSeconds(2), ct)) return false;
        try
        {
            if (a.PartyId != party || b.PartyId != party || !RelayMembers(a, b)) return false;
            bool town = a.Phase == "Town" && b.Phase == "Town" && a.DungeonId == 0 && b.DungeonId == 0;
            if (!town && (!SameSpecialParty(a, b, party) || dungeon == 0 || a.DungeonId != dungeon || b.DungeonId != dungeon ||
                a.Phase is not ("DungeonSelect" or "Dungeon") || b.Phase is not ("DungeonSelect" or "Dungeon"))) return false;
            _log.Write($"DIAG relay-transition-resumed party={party} dungeon={a.DungeonId} from={a.Selected.Id} to={b.Selected.Id}");
            return true;
        }
        finally { _partyGate.Release(); }
    }

    // C16 and a relay reconnect can also overlap. Only wait for a known,
    // still-online party member. Never deliver to a replacement game session.
    private async ValueTask<RelayConnection?> WaitForSpecialRelayAsync(GameSession owner, uint peer, CancellationToken ct)
    {
        uint party = owner.PartyId;
        if (party == 0 || owner.SpecialRunPartyId != party || owner.SpecialRunKind == 0) return null;
        var member = SpecialMembers(owner).FirstOrDefault(p => (uint)p.Peer == peer);
        if (member == null || !SameSpecialParty(owner, member, party)) return null;
        for (int attempt = 0; attempt < 25; attempt++)
        {
            await Task.Delay(20, ct);
            if (!SameSpecialParty(owner, member, party) || (uint)member.Peer != peer) return null;
            if (_relayClients.TryGetValue(peer, out var link))
                return link.Owner == member ? link : null;
        }
        return null;
    }

    private async Task HandleRelayAsync(TcpClient client, CancellationToken ct)
    {
        uint identity = 0;
        RelayConnection? connection = null;
        string remote = client.Client.RemoteEndPoint?.ToString() ?? "?";
        int received = 0, forwarded = 0, heartbeats = 0, missing = 0, denied = 0;
        try
        {
            using (client)
            {
                var stream = client.GetStream();
                byte[] first = await ReadRelayFrameAsync(stream, ct);
                uint login = BinaryPrimitives.ReadUInt32LittleEndian(first.AsSpan(4));
                var address = ((IPEndPoint)client.Client.RemoteEndPoint!).Address.ToString();
                if (first.Length != 13 || BinaryPrimitives.ReadUInt16LittleEndian(first) != 0 || first[12] != 0 ||
                    login == 0 || BinaryPrimitives.ReadUInt32LittleEndian(first.AsSpan(8)) != login)
                    throw new InvalidDataException("relay registration rejected");
                var owner = FindRelayOwner(login, address);
                if (owner == null) throw new InvalidDataException("relay registration rejected: no verified online session");
                identity = (uint)owner.Peer;
                connection = new RelayConnection(owner, client, new SemaphoreSlim(1, 1));
                if (!_relayClients.TryAdd(identity, connection)) throw new InvalidDataException("relay identity already connected");
                string route = owner.RemoteAddress == address ? "direct" : "launcher-session";
                _log.Write($"DIAG relay-registered peer={identity} char={owner.Selected!.Id} remote={remote} route={route}");
                await FlushPendingDuelRelayFramesAsync(identity, connection, ct);
                uint auditedMap=0;int auditCount=0;
                while (!ct.IsCancellationRequested && CurrentPlayer(owner))
                {
                    byte[] frame = await ReadRelayFrameAsync(stream, ct);
                    ushort kind = BinaryPrimitives.ReadUInt16LittleEndian(frame);
                    uint source = BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(4));
                    uint target = BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(8));
                    if (kind == 2 && frame.Length == 13 && source == 0 && target == 0 && frame[12] == 0) { heartbeats++; continue; }
                    if (kind != 1 || frame.Length == 13 || source != login || frame[12] > 1)
                    {
                        if (Interlocked.Increment(ref _relayRejectedHeaders) <= 16)
                            _log.Write($"DIAG relay-rejected-header peer={identity} bytes={frame.Length} kind={kind} sourceMatches={source==login} flag={frame[12]}");
                        throw new InvalidDataException("relay data header rejected");
                    }
                    BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(4), identity);
                    if (++received <= 4)
                        _log.Write($"DIAG relay-received peer={identity} kind={kind} target={target} bytes={frame.Length} compressed={frame[12]}");
                    RelayConnection[] destinations;
                    bool discovery = target == 0;
                    if (discovery && owner.Phase == "DuelRoom" && _duelMembership.TryGetValue(owner, out var duelRoom))
                    {
                        destinations = duelRoom.Members.Where(member => member != owner)
                            .Select(member => _relayClients.TryGetValue((uint)member.Peer, out var link) && link.Owner == member ? link : null)
                            .Where(link => link != null).Cast<RelayConnection>().ToArray();
                        if (received <= 8)
                            _log.Write($"DIAG duel-relay-discovery room={duelRoom.Id} source={identity} targets=[{string.Join(",", destinations.Select(d => d.Owner.Peer))}]");
                    }
                    else if (discovery)
                    {
                        var members = _parties.Members(owner.PartyId);
                        int sourceSlot = members.FindIndex(m => m.Item1 == owner.Account && m.Item2 == (uint)owner.Selected!.Id);
                        // Captured 34-byte bootstrap: native type2, payload size12,
                        // source slot@20 (4B88E65), stream slot0@21. This is the
                        // bounded initial discovery control, not arbitrary data.
                        if (members.Count < 2 || members.Count > 4 || frame.Length != 34 || frame[12] != 0 ||
                            frame[13] != 2 || BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(18)) != 12 ||
                            sourceSlot < 0 || frame[20] != sourceSlot || frame[21] != 0)
                        {
                            if (++missing <= 4) _log.Write($"DIAG relay-drop-bootstrap source={identity} party={owner.PartyId} sourceSlot={sourceSlot}");
                            continue;
                        }
                        destinations = members.Where(m => m.Item1 != owner.Account)
                            .Select(m => _online.TryGetValue((int)m.Item2, out var member) && member.Account == m.Item1 &&
                                _relayClients.TryGetValue((uint)member.Peer, out var link) && link.Owner == member ? link : null)
                            .Where(link => link != null).Cast<RelayConnection>().ToArray();
                        if (received <= 4)
                            _log.Write($"DIAG relay-bootstrap-routing source={identity} slot={sourceSlot} party={owner.PartyId} targets=[{string.Join(",",destinations.Select(d=>d.Owner.Peer))}]");
                    }
                    else if (_relayClients.TryGetValue(target, out var link)) destinations = new[] { link };
                    else if (await WaitForSpecialRelayAsync(owner, target, ct) is {} recovered) destinations = new[] { recovered };
                    else
                    {
                        if (owner.Phase == "DuelRoom" && TryQueueDuelRelayFrame(owner, target, frame))
                        {
                            if (missing++ < 4)
                                _log.Write($"DIAG duel-relay-queued source={identity} target={target} bytes={frame.Length}");
                            // Registration may race the queue insertion. Recheck and
                            // drain immediately if the peer appeared in that window.
                            if (_relayClients.TryGetValue(target, out var appeared))
                                await FlushPendingDuelRelayFramesAsync(target, appeared, ct);
                            continue;
                        }
                        if (++missing <= 4)
                            _log.Write($"DIAG relay-drop-target peer={identity} target={target} connected=[{string.Join(",",_relayClients.Keys.Order())}]");
                        continue;
                    }
                    foreach (var destination in destinations)
                    {
                    target = (uint)destination.Owner.Peer;
                    await destination.WriteGate.WaitAsync(ct);
                    try
                    {
                        // Re-check membership after acquiring the writer so a queued
                        // frame cannot be forwarded after either player leaves.
                        if ((!RelayMembers(owner, destination.Owner) &&
                             !await RelayAfterTransitionAsync(owner, destination.Owner, ct)) ||
                            !_relayClients.TryGetValue(target, out var current) || current != destination)
                        {
                            if (++denied <= 4)
                                _log.Write($"DIAG relay-drop-members source={identity} target={target} fromChar={owner.Selected?.Id} toChar={destination.Owner.Selected?.Id} parties={owner.PartyId}/{destination.Owner.PartyId} ports={owner.GamePort}/{destination.Owner.GamePort} phases={owner.Phase}/{destination.Owner.Phase} dungeons={owner.DungeonId}/{destination.Owner.DungeonId}");
                            continue;
                        }
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        timeout.CancelAfter(TimeSpan.FromSeconds(3));
                        byte[] outgoing = RelayDelivery(frame, destination.Owner);
                        if(owner.Phase=="Dungeon"){
                            if(auditedMap!=owner.MapId){auditedMap=owner.MapId;auditCount=0;}
                            if(auditCount++<16){var slots=_parties.Members(owner.PartyId);int fromSlot=slots.FindIndex(m=>m.Item2==(uint)owner.Selected.Id);int toSlot=slots.FindIndex(m=>m.Item2==(uint)destination.Owner.Selected.Id);
                             _log.Write($"DIAG combat-relay party={owner.PartyId} dungeon={owner.DungeonId} map={owner.MapId} sourceChar={owner.Selected.Id} sourcePeer={identity} sourceSlot={fromSlot} targetChar={destination.Owner.Selected.Id} targetPeer={target} targetSlot={toSlot} compressed={outgoing[12]} bytes={outgoing.Length} payload64={Convert.ToHexString(outgoing.AsSpan(13,Math.Min(64,outgoing.Length-13)))} sha256={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(outgoing))}");
                            }
                        }
                        await destination.Client.GetStream().WriteAsync(outgoing, timeout.Token);
                        if (++forwarded <= 4)
                            _log.Write($"DIAG relay-forward source={identity} target={target} bytes={frame.Length}");
                    }
                    finally { destination.WriteGate.Release(); }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or SocketException or OperationCanceledException or ObjectDisposedException)
        { _log.Write($"DIAG relay-closed peer={identity} remote={remote} reason={ex.Message}"); }
        finally
        {
            client.Dispose();
            if (connection != null)
                _log.Write($"DIAG relay-summary peer={identity} received={received} forwarded={forwarded} heartbeats={heartbeats} missingTarget={missing} deniedMembership={denied}");
            if (connection != null)
                ((System.Collections.Generic.ICollection<System.Collections.Generic.KeyValuePair<uint, RelayConnection>>)_relayClients)
                    .Remove(new(identity, connection));
            _relayCapacity.Release();
        }
    }

    private bool TryQueueDuelRelayFrame(GameSession owner, uint target, byte[] frame)
    {
        if (target == 0 || frame.Length <= 13 || frame.Length > 64 || frame[12] != 0 || !_duelMembership.TryGetValue(owner, out var room) ||
            !room.Members.Any(member => (uint)member.Peer == target)) return false;

        var queue = _pendingDuelRelayFrames.GetOrAdd(target, _ => new ConcurrentQueue<PendingDuelRelayFrame>());
        // Initial P2P setup is a short burst. Keep a small, bounded queue and
        // expire it quickly; never retain arbitrary combat traffic for a peer
        // that is not connected.
        while (queue.Count >= 32) queue.TryDequeue(out _);
        queue.Enqueue(new PendingDuelRelayFrame(owner, (byte[])frame.Clone(), DateTime.UtcNow));
        return true;
    }

    private async Task FlushPendingDuelRelayFramesAsync(uint target, RelayConnection destination, CancellationToken ct)
    {
        if (!_pendingDuelRelayFrames.TryRemove(target, out var queue)) return;
        while (queue.TryDequeue(out var pending))
        {
            if (DateTime.UtcNow - pending.CreatedUtc > TimeSpan.FromSeconds(5) ||
                !RelayMembers(pending.Owner, destination.Owner)) continue;

            await destination.WriteGate.WaitAsync(ct);
            try
            {
                if (!RelayMembers(pending.Owner, destination.Owner) ||
                    !_relayClients.TryGetValue(target, out var current) || current != destination) continue;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                await destination.Client.GetStream().WriteAsync(RelayDelivery(pending.Frame, destination.Owner), timeout.Token);
                _log.Write($"DIAG duel-relay-replay source={pending.Owner.Peer} target={target} bytes={pending.Frame.Length}");
            }
            finally { destination.WriteGate.Release(); }
        }
    }
}
