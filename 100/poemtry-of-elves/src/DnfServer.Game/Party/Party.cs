// A party (队伍): up to 4 players, the first member in join order is
// the leader. In-memory only (the TownRoom pattern): a party lives
// while its members are online; no DB rows. Same-town only for now
// (the invite target must be visible in the sender's town room).
//
// Design source: the S4 CSV opcode names ONLY (cmd 12 SET_PARTY_INFO,
// cmd 13 LEAVE_PARTY, cmd 14 WALKOUT_PARTY_MEMBER, cmd 706
// ENTRY_INTO_PARTY, cmd 707 ENTRY_INTO_PARTY_FINISH; noti 9
// PARTY_INFO, noti 658 ENTRY_PARTY_WAIT, noti 659
// ENTRY_INTO_PARTY_FINISH). The S4 protocol doc has no party section
// and no capture carries a party packet, so every body layout in
// PartyPackets is a first-principles design, UNVERIFIED against the
// real S4 client -- a real-client test must confirm the client
// renders noti 9 and accepts the invite flow. No 37.8 source was
// consulted for this design.

namespace DnfServer.Game.Party;

public sealed class Party
{
    internal Party(Guid id)
    {
        Id = id;
    }

    public Guid Id { get; }

    // Join order; Members[0] is always the leader. Mutated only under
    // PartyManager's lock; readers take snapshots via MembersOf.
    internal List<GameSession> Members { get; } = new();

    internal GameSession Leader => Members[0];

    internal int Count => Members.Count;

    internal bool IsFull => Count >= PartyManager.MaxMembers;
}

public sealed class PartyManager
{
    public const int MaxMembers = 4;

    private readonly object _gate = new();
    private readonly Dictionary<Guid, Party> _bySession = new();
    private readonly Dictionary<Guid, Party> _pendingInvites = new(); // target session id -> party

    public Party? GetParty(GameSession session)
    {
        lock (_gate)
            return _bySession.TryGetValue(session.Id, out Party? p) ? p : null;
    }

    // Create a party with `leader` as its first (leader) member.
    // Null when the leader is already in a party.
    public Party? Create(GameSession leader)
    {
        lock (_gate)
        {
            if (_bySession.ContainsKey(leader.Id))
                return null;
            var party = new Party(Guid.NewGuid());
            party.Members.Add(leader);
            _bySession[leader.Id] = party;
            return party;
        }
    }

    // Invite `target` into `leader`'s party. Only the party leader may
    // invite; the target must be party-free and without a pending
    // invite, and the party must not be full. Records the invite; the
    // target accepts with AcceptInvite (cmd 707).
    public bool Invite(GameSession leader, GameSession target)
    {
        lock (_gate)
        {
            if (!_bySession.TryGetValue(leader.Id, out Party? party) || party.Leader.Id != leader.Id)
                return false;
            if (party.IsFull || _bySession.ContainsKey(target.Id) || _pendingInvites.ContainsKey(target.Id))
                return false;
            _pendingInvites[target.Id] = party;
            return true;
        }
    }

    // Atomically consume a pending invite and add the invitee to the
    // party (pending-invite check + add under one lock, so two accepts
    // cannot race past the 4-member cap). Null when there is no pending
    // invite, the party is gone, or it is full.
    public Party? AcceptInvite(GameSession invitee)
    {
        lock (_gate)
        {
            if (!_pendingInvites.TryGetValue(invitee.Id, out Party? party))
                return null;
            _pendingInvites.Remove(invitee.Id);
            if (party.IsFull || _bySession.ContainsKey(invitee.Id))
                return null;
            party.Members.Add(invitee);
            _bySession[invitee.Id] = party;
            return party;
        }
    }

    // Remove `session` from its party. Returns the remaining members
    // (join order, new leader first), or null when the session was in
    // no party. An empty array means the party disbanded (last member
    // left). The leader leaving promotes the next member in join order
    // (Members[0] is always the leader). Pending invites to a
    // disbanded party are cleared. Also clears a pending invite
    // addressed to this session (decline-by-leaving).
    public GameSession[]? Leave(GameSession session)
    {
        lock (_gate)
        {
            _pendingInvites.Remove(session.Id);
            if (!_bySession.TryGetValue(session.Id, out Party? party))
                return null;
            _bySession.Remove(session.Id);
            party.Members.Remove(session);
            if (party.Count == 0)
            {
                foreach (Guid targetId in _pendingInvites.Where(kv => kv.Value == party).Select(kv => kv.Key).ToList())
                    _pendingInvites.Remove(targetId);
                return Array.Empty<GameSession>();
            }
            return party.Members.ToArray();
        }
    }

    // Kick the member with `targetCharacterId` out of `leader`'s party.
    // Only the leader may kick, and never themself (use Leave).
    // Returns the kicked session, or null when invalid.
    public GameSession? Kick(GameSession leader, int targetCharacterId)
    {
        lock (_gate)
        {
            if (!_bySession.TryGetValue(leader.Id, out Party? party) || party.Leader.Id != leader.Id)
                return null;
            GameSession? target = party.Members.FirstOrDefault(m => m.SelectedCharacter?.Id == targetCharacterId);
            if (target == null || target.Id == leader.Id)
                return null;
            party.Members.Remove(target);
            _bySession.Remove(target.Id);
            _pendingInvites.Remove(target.Id);
            return target;
        }
    }

    // Snapshot of the party's members (join order, leader first).
    // Empty when the session is in no party.
    public GameSession[] MembersOf(GameSession session)
    {
        lock (_gate)
            return _bySession.TryGetValue(session.Id, out Party? p) ? p.Members.ToArray() : Array.Empty<GameSession>();
    }
}
