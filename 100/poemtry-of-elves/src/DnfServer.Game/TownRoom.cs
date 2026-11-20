// A town room: the set of sessions currently visible together in one
// town area. This is the ONLY shared mutable structure in the game layer,
// and it is explicit: sessions join on town entry and leave on exit or
// disconnect. Town 38/0 (Elvenguard street) is the shared town; 38/1
// (Seria's room) is private by design, one session per room.

namespace DnfServer.Game;

public sealed class TownRoom
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, GameSession> _members = new();

    public TownRoom(int townId, int areaId)
    {
        TownId = townId;
        AreaId = areaId;
    }

    public int TownId { get; }
    public int AreaId { get; }
    public bool IsPrivate { get; init; }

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
            session.CurrentRoom = this;
        }
    }

    public void Leave(GameSession session)
    {
        lock (_gate)
        {
            _members.Remove(session.Id);
            if (session.CurrentRoom == this)
                session.CurrentRoom = null;
        }
    }
}

// Registry of town rooms, keyed by (townId, areaId). Private rooms (38/1)
// get one room per session; shared rooms (38/0) get one room per area.
public sealed class TownRoomRegistry
{
    private readonly object _gate = new();
    private readonly Dictionary<(int Town, int Area), TownRoom> _shared = new();

    public TownRoom GetOrCreateShared(int townId, int areaId)
    {
        lock (_gate)
        {
            if (!_shared.TryGetValue((townId, areaId), out TownRoom? room))
            {
                room = new TownRoom(townId, areaId);
                _shared[(townId, areaId)] = room;
            }
            return room;
        }
    }

    public TownRoom CreatePrivate(int townId, int areaId)
        => new(townId, areaId) { IsPrivate = true };
}
