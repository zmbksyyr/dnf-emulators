// Raid groups (团本队伍), S4 only. Shared across sessions like
// TownRoomRegistry: the router keeps no per-session raid state
// beyond GameSession.RaidGroupId, and the group itself lives here.
// Solo entry for now -- 待接组队: when the Party system lands,
// joining a raid group from a party plugs in here (Create takes
// the party's sessions instead of just the leader).

namespace DnfServer.Game.Raid;

public enum RaidState
{
    Waiting,
    Started,
    Finished,
}

public sealed class RaidGroup
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, GameSession> _members = new();

    public RaidGroup(int groupId, int raidId, GameSession leader, int bossMaxHp)
    {
        GroupId = groupId;
        RaidId = raidId;
        LeaderSessionId = leader.Id;
        BossMaxHp = bossMaxHp;
        State = RaidState.Waiting;
    }

    public int GroupId { get; }
    public int RaidId { get; }
    public Guid LeaderSessionId { get; }
    public int BossMaxHp { get; }
    public RaidState State { get; set; }

    // Reward cards (step 1): offered when the Boss dies (noti 601),
    // one pick per group -- the first successful claim wins and
    // later picks are rejected. Null until the Boss is dead.
    // Guarded by _gate with the members table.
    public IReadOnlyList<uint>? RewardCards { get; private set; }
    public bool RewardClaimed { get; private set; }

    // Offer the reward cards (Boss just died). Overwrites any
    // previous offer; resets the claimed flag.
    public void OfferRewards(IReadOnlyList<uint> cardItemIds)
    {
        lock (_gate)
        {
            RewardCards = cardItemIds.ToArray();
            RewardClaimed = false;
        }
    }

    // Atomically claim one card: succeeds only when cards were
    // offered, the index is in range, and nothing was claimed yet.
    // Returns the claimed item id, or false (no state change).
    public bool TryClaimReward(int cardIndex, out uint itemId)
    {
        lock (_gate)
        {
            itemId = 0;
            if (RewardCards == null || RewardClaimed
                || cardIndex < 0 || cardIndex >= RewardCards.Count)
                return false;
            itemId = RewardCards[cardIndex];
            RewardClaimed = true;
            return true;
        }
    }

    public GameSession[] Members
    {
        get
        {
            lock (_gate)
            {
                return _members.Values.ToArray();
            }
        }
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _members.Count;
            }
        }
    }

    public void Join(GameSession session)
    {
        lock (_gate)
        {
            _members[session.Id] = session;
        }
    }

    public void Leave(GameSession session)
    {
        lock (_gate)
        {
            _members.Remove(session.Id);
        }
    }
}

public static class RaidManager
{
    private static readonly object _gate = new();
    private static int _nextGroupId = 1;
    private static readonly Dictionary<int, RaidGroup> _groups = new();

    // Create a raid group for a raid definition; the leader is its
    // first (currently only) member. Group ids are process-wide
    // and increase monotonically.
    public static RaidGroup Create(int raidId, GameSession leader, int bossMaxHp)
    {
        lock (_gate)
        {
            var group = new RaidGroup(_nextGroupId++, raidId, leader, bossMaxHp);
            group.Join(leader);
            _groups[group.GroupId] = group;
            return group;
        }
    }

    public static bool TryGet(int groupId, out RaidGroup? group)
    {
        lock (_gate)
        {
            return _groups.TryGetValue(groupId, out group);
        }
    }

    // Remove one member; drops the group entirely when it becomes
    // empty. Returns false when the group does not exist.
    public static bool Leave(int groupId, GameSession session)
    {
        lock (_gate)
        {
            if (!_groups.TryGetValue(groupId, out RaidGroup? group))
                return false;
            group.Leave(session);
            if (group.Count == 0)
                _groups.Remove(groupId);
            return true;
        }
    }

    public static IReadOnlyList<RaidGroup> ListAll()
    {
        lock (_gate)
        {
            return _groups.Values.ToArray();
        }
    }
}
