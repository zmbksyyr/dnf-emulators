namespace Citris60.Server;

/// <summary>
/// PVP 决斗场房间注册表、快速加入、房间配置、决斗邀请与房间聊天/网络地址广播
/// （1:1 对应 C++ session/pvp_registry.h、session/pvp_registry.cpp 与 session/pvp_invitation.cpp）。
/// </summary>
public sealed partial class PvpRegistry
{
    private sealed class Room
    {
        public PvpRoomInfo Info { get; } = new();
        public byte Channel { get; set; }
        public string Password { get; set; } = string.Empty;
        public TownPresence.Connection?[] Members { get; } = new TownPresence.Connection?[8];
        public TownPresenceState[] TownStates { get; } =
        [
            new(), new(), new(), new(),
            new(), new(), new(), new(),
        ];
        public bool[] Alive { get; } = new bool[8];
        public bool[] Reported { get; } = new bool[8];
        public bool[] Ended { get; } = new bool[8];
        public uint[] Kills { get; } = new uint[8];
        public uint[] Deaths { get; } = new uint[8];
        public uint[] Scores { get; } = new uint[8];
        public ulong Started { get; set; }
        public ulong Deadline { get; set; }
        public ulong RelayTurnAt { get; set; }
        public byte[] RelayActive { get; } = [byte.MaxValue, byte.MaxValue];
        public bool ResultsRequested { get; set; }
        public bool ResultsSent { get; set; }
        public byte Winner { get; set; } = byte.MaxValue;
    }

    private sealed class Invitation
    {
        public TownPresence.Connection? Source { get; init; }
        public TownPresence.Connection? Target { get; init; }
        public long SourceCharacter { get; init; }
        public long TargetCharacter { get; init; }
        public ushort RoomId { get; init; }
        public ulong Expires { get; init; }
    }

    private readonly object _mutex = new();
    private readonly SortedDictionary<ushort, Room> _rooms = new();
    private readonly Dictionary<ushort, ushort> _membership = [];
    private readonly Dictionary<ushort, Invitation> _invitations = [];
    private ushort _nextId = 1;
    private readonly Random _random = new();

    private static bool IsAlive(TownPresence.Connection? conn) =>
        conn is not null && !conn.IsClosed;

    private static TownPresence.Connection? LockAlive(TownPresence.Connection? conn) =>
        conn is not null && !conn.IsClosed ? conn : null;

    private static void QuickJoinAccepted(TownPresence town, TownPresence.Connection player, bool quick)
    {
        if (!quick)
            return;

        town.Send(player, new WireFrame
        {
            Type = 1,
            ProtocolId = 101,
            Body = [1],
        });
    }

    private static void EnterRoomArea(TownPresence town, TownPresence.Connection player, TownPresenceState state)
    {
        town.Send(player, new WireFrame
        {
            ProtocolId = 23,
            Body = WorldAndPvpPackets.BuildUserArea(player.ActorId, state.Town, 254, state.X, state.Y, state.Direction),
        });
    }

    private static WireFrame BuildPvpPeerAddresses(TownPresence town, IReadOnlyList<TownPresence.Connection> members) =>
        RequestPackets.BuildPeerAddresses(
            members,
            (TownPresence.Connection member, out ushort actorId, out long accountId, out PeerAddress net, out byte stamina) =>
            {
                actorId = 0;
                accountId = 0;
                net = default;
                stamina = 0;
                if (!IsAlive(member) || !town.Snapshot(member, out TownPresenceState state, false))
                    return false;
                actorId = member.ActorId;
                accountId = state.AccountId;
                net = state.Network;
                stamina = state.Stamina;
                return true;
            });

    public void Chat(TownPresence town, TownPresence.Connection? player, WireFrame packet, bool teamOnly)
    {
        lock (_mutex)
        {
            Room? room = Find(player);
            if (room is null)
                return;

            int seat = Array.IndexOf(room.Members, player);
            if (seat < 0)
                return;

            byte team = room.Info.Seats[seat].Team;
            if (teamOnly && (room.Info.Mode <= 1 || team < 1 || team > 2))
                return;

            for (int i = 0; i < room.Members.Length; i++)
            {
                TownPresence.Connection? member = room.Members[i];
                if (member is not null && (!teamOnly || room.Info.Seats[i].Team == team))
                    town.Send(member, packet.Clone());
            }
        }
    }

    private Room? Find(TownPresence.Connection? player)
    {
        if (player is null)
            return null;
        if (!_membership.TryGetValue(player.ActorId, out ushort roomId))
            return null;
        if (!_rooms.TryGetValue(roomId, out Room? room))
            return null;
        return Array.IndexOf(room.Members, player) >= 0 ? room : null;
    }

    public bool Contains(TownPresence.Connection? player)
    {
        lock (_mutex)
        {
            return Find(player) is not null;
        }
    }

    private bool ValidMap(GameServices services, ushort map, byte mode)
    {
        if (services.Pvf is null)
            return false;

        var fields = DropRules.ReadDropSections(services.Pvf.ReadText("etc/pvpmapbasicdata.etc"));
        List<double> order = DropRules.DropNumbers(fields, "[pvp map order]");
        List<double> rows = DropRules.DropNumbers(fields, "[pvp map basic data]");
        if (map >= order.Count || order.Count > 256 || (rows.Count % 6) != 0)
            return false;
        if (map == 0)
            return true;

        for (int i = 0; i < rows.Count; i += 6)
        {
            if (rows[i] == order[map])
                return rows[i + 5] != 0 && ((mode == 4 || mode == 5) == (rows[i + 3] != 0));
        }
        return false;
    }

    private void Publish(TownPresence town, Room room, bool full)
    {
        var members = new List<TownPresence.Connection>(8);
        for (int i = 0; i < room.Members.Length; i++)
        {
            if (room.Members[i] is not null)
                members.Add(room.Members[i]!);
        }

        WireFrame packet = full
            ? WorldAndPvpPackets.BuildPvpRooms([room.Info])
            : WorldAndPvpPackets.BuildPvpSeats(room.Info);

        if (room.Info.Mode == 6)
        {
            foreach (TownPresence.Connection member in members)
                town.Send(member, packet.Clone());
        }
        else
        {
            town.Broadcast(room.Channel, packet, members);
        }
    }

    private void Network(TownPresence town, Room room)
    {
        var members = new List<TownPresence.Connection>(8);
        for (int i = 0; i < room.Members.Length; i++)
        {
            if (room.Members[i] is not null)
                members.Add(room.Members[i]!);
        }

        WireFrame packet = BuildPvpPeerAddresses(town, members);
        if (packet.Body.Length > 0 && packet.Body[0] != 0)
        {
            foreach (TownPresence.Connection member in members)
                town.Send(member, packet.Clone());
        }
    }

    public void RefreshNetwork(TownPresence town, TownPresence.Connection? player)
    {
        lock (_mutex)
        {
            Room? room = Find(player);
            if (room is not null)
                Network(town, room);
        }
    }

    public void List(TownPresence town, TownPresence.Connection? player)
    {
        lock (_mutex)
        {
            if (!IsAlive(player) || !town.Snapshot(player, out TownPresenceState state, false))
                return;

            var rooms = new List<PvpRoomInfo>();
            foreach (var entry in _rooms)
            {
                if (entry.Value.Channel == state.Channel && entry.Value.Info.Mode != 6)
                    rooms.Add(entry.Value.Info);
            }
            town.Send(player!, WorldAndPvpPackets.BuildPvpRooms(rooms));
        }
    }

    public byte Create(GameServices services, TownPresence.Connection? player, PvpCreateRequest request)
    {
        lock (_mutex)
        {
            return CreateLocked(services, player, request);
        }
    }

    private byte CreateLocked(GameServices services, TownPresence.Connection? player, PvpCreateRequest request, bool quick = false)
    {
        if (request is null || !IsAlive(player))
            return 19;

        TownPresence town = services.Town;
        if (Find(player) is not null ||
            !town.Snapshot(player, out TownPresenceState state) ||
            !ValidMap(services, request.Map, request.Practice ? (byte)6 : (byte)2))
        {
            return 19;
        }

        ushort id = 0;
        for (uint attempt = 0; attempt < ushort.MaxValue - 1u; attempt++)
        {
            ushort candidate = _nextId++;
            if (_nextId == ushort.MaxValue)
                _nextId = 1;
            if (!_rooms.ContainsKey(candidate))
            {
                id = candidate;
                break;
            }
        }
        if (id == 0)
            return 4;

        if (!services.Characters.Get(state.AccountId, state.Slot, out CharacterRecord current) ||
            current.CharacterId != state.CharacterId)
        {
            return 19;
        }

        var detail = new WireFrame
        {
            ProtocolId = 2,
            Body = WorldAndPvpPackets.BuildCharacterDetails(
                current,
                player!.ActorId,
                services.Characters.ListItems(current.CharacterId),
                state.Channel),
        };

        var room = new Room
        {
            Channel = state.Channel,
            Password = request.Password ?? string.Empty,
        };
        room.Info.Id = id;
        room.Info.Title = request.Title;
        room.Info.Name = request.Name ?? string.Empty;
        room.Info.Map = request.Map;
        room.Info.Password = !string.IsNullOrEmpty(room.Password);
        room.Info.Mode = request.Practice ? (byte)6 : (byte)2;
        room.Members[0] = player;
        room.TownStates[0] = state.Clone();
        room.Info.Seats[0] = new PvpSeatInfo(player.ActorId, 1, false);

        services.Parties.Leave(town, player);
        town.EnterPvp(player);
        _membership[player.ActorId] = id;
        _rooms[id] = room;

        QuickJoinAccepted(town, player, quick);
        town.Send(player, new WireFrame { ProtocolId = 2, Body = [.. state.Identity] });
        town.Send(player, detail);
        Network(town, room);
        Publish(town, room, true);
        EnterRoomArea(town, player, state);
        return 0;
    }

    public byte QuickJoin(GameServices services, TownPresence.Connection? player)
    {
        lock (_mutex)
        {
            if (!IsAlive(player) || Find(player) is not null || !services.Town.Snapshot(player, out TownPresenceState state))
                return 19;

            byte error = 4;
            bool found = false;
            foreach (var entry in _rooms)
            {
                Room room = entry.Value;
                if (room.Channel != state.Channel ||
                    room.Info.State != 1 ||
                    room.Info.Mode == 6 ||
                    !string.IsNullOrEmpty(room.Password))
                {
                    continue;
                }

                bool vacancy = false;
                for (int i = 0; i < room.Members.Length; i++)
                {
                    if (room.Members[i] is null && room.Info.Seats[i].Team == byte.MaxValue)
                    {
                        vacancy = true;
                        break;
                    }
                }
                if (!vacancy)
                    continue;

                error = JoinLocked(services, player, entry.Key, string.Empty, true);
                found = true;
                break;
            }

            if (!found)
            {
                var request = new PvpCreateRequest { Title = 1 };
                error = CreateLocked(services, player, request, true);
            }
            return error;
        }
    }

    public byte Join(GameServices services, TownPresence.Connection? player, ushort room, string password)
    {
        lock (_mutex)
        {
            return JoinLocked(services, player, room, password ?? string.Empty);
        }
    }

    private byte JoinLocked(GameServices services, TownPresence.Connection? player, ushort id, string password, bool quick = false)
    {
        if (!IsAlive(player))
            return 19;

        TownPresence town = services.Town;
        if (Find(player) is not null || !town.Snapshot(player, out TownPresenceState state))
            return 19;

        if (!_rooms.TryGetValue(id, out Room? room) || room.Channel != state.Channel)
            return 4;

        if (room.Info.State != 1 || room.Info.Mode == 6)
            return 19;
        if (room.Password != (password ?? string.Empty))
            return 6;

        int seat = room.Members.Length;
        Span<uint> teams = stackalloc uint[3];
        for (int i = 0; i < room.Members.Length; i++)
        {
            if (room.Members[i] is null && room.Info.Seats[i].Team == byte.MaxValue && seat == room.Members.Length)
                seat = i;
            if (room.Members[i] is not null && room.Info.Seats[i].Team <= 2)
                teams[room.Info.Seats[i].Team]++;
        }
        if (seat == room.Members.Length)
            return 4;

        var details = new List<WireFrame>(8);
        var participants = (TownPresence.Connection?[])room.Members.Clone();
        participants[seat] = player;
        for (int i = 0; i < participants.Length; i++)
        {
            TownPresence.Connection? member = participants[i];
            if (member is null)
                continue;

            if (!town.Snapshot(member, out TownPresenceState snapshot, false) ||
                !services.Characters.Get(snapshot.AccountId, snapshot.Slot, out CharacterRecord current) ||
                current.CharacterId != snapshot.CharacterId)
            {
                return 19;
            }

            details.Add(new WireFrame
            {
                ProtocolId = 2,
                Body = WorldAndPvpPackets.BuildCharacterDetails(
                    current,
                    member.ActorId,
                    services.Characters.ListItems(current.CharacterId),
                    snapshot.Channel),
            });
        }

        services.Parties.Leave(town, player);
        town.EnterPvp(player);
        QuickJoinAccepted(town, player!, quick);

        room.Members[seat] = player;
        room.TownStates[seat] = state.Clone();
        byte assignedTeam = room.Info.Mode is 1 or 4
            ? (byte)0
            : (teams[1] < teams[2] ? (byte)1 : (byte)2);
        room.Info.Seats[seat] = new PvpSeatInfo(player!.ActorId, assignedTeam, false);
        _membership[player.ActorId] = id;

        for (int i = 0; i < room.Members.Length; i++)
        {
            TownPresence.Connection? member = room.Members[i];
            if (member is null || !town.Snapshot(member, out TownPresenceState current, false))
                continue;

            var identity = new WireFrame
            {
                ProtocolId = 2,
                Body = [.. current.Identity],
            };
            for (int r = 0; r < room.Members.Length; r++)
            {
                if (room.Members[r] is not null)
                    town.Send(room.Members[r], identity.Clone());
            }
        }

        foreach (WireFrame detail in details)
            Send(town, room, detail);

        Network(town, room);
        town.Send(player, WorldAndPvpPackets.BuildPvpRooms([room.Info]));
        Publish(town, room, false);

        var replyBody = new byte[1 + room.Info.Seats.Length];
        replyBody[0] = 1;
        for (int i = 0; i < room.Info.Seats.Length; i++)
            replyBody[1 + i] = room.Info.Seats[i].Ready ? (byte)1 : (byte)0;

        town.Send(player, new WireFrame
        {
            Type = 1,
            ProtocolId = 54,
            Body = replyBody,
        });

        EnterRoomArea(town, player, state);
        return 0;
    }

    private void LeaveLocked(GameServices services, Room room, byte seat, bool restoreTown)
    {
        TownPresence.Connection? player = room.Members[seat];
        if (player is null)
            return;

        List<ushort>? removeInvites = null;
        foreach (var kv in _invitations)
        {
            if (ReferenceEquals(kv.Value.Source, player) || ReferenceEquals(kv.Value.Target, player))
            {
                removeInvites ??= [];
                removeInvites.Add(kv.Key);
            }
        }
        if (removeInvites is not null)
        {
            foreach (ushort key in removeInvites)
                _invitations.Remove(key);
        }

        TownPresenceState oldState = room.TownStates[seat].Clone();
        if (room.Info.Mode == 3 &&
            room.Info.State == 2 &&
            (room.RelayActive[0] == seat || room.RelayActive[1] == seat))
        {
            room.RelayTurnAt = ServerSession.TickMs() + 3000UL;
        }

        room.Alive[seat] = false;
        _membership.Remove(player.ActorId);
        room.Members[seat] = null;
        room.Info.Seats[seat] = PvpSeatInfo.Empty;

        if (room.Info.Host == seat)
        {
            int next = -1;
            for (int i = 0; i < room.Members.Length; i++)
            {
                if (room.Members[i] is not null)
                {
                    next = i;
                    break;
                }
            }

            if (next < 0)
                room.Info.State = 0;
            else
                room.Info.Host = (byte)next;
        }

        TownPresence town = services.Town;
        if (restoreTown)
            town.Enter(player, oldState);

        town.Send(player, WorldAndPvpPackets.BuildPvpSeats(room.Info));
        Publish(town, room, false);

        var recipients = new List<TownPresence.Connection>(9) { player };
        for (int i = 0; i < room.Members.Length; i++)
        {
            if (room.Members[i] is not null)
                recipients.Add(room.Members[i]!);
        }

        if (room.Info.Mode == 6)
            town.Send(player, WorldAndPvpPackets.BuildPvpRoomState(room.Info));
        else
            town.Broadcast(room.Channel, WorldAndPvpPackets.BuildPvpRoomState(room.Info), recipients);

        if (room.Info.State == 0)
            _rooms.Remove(room.Info.Id);
        else
            CheckWinner(town, room);
    }

    public void Leave(GameServices services, TownPresence.Connection? player, bool restoreTown)
    {
        lock (_mutex)
        {
            Room? room = Find(player);
            if (room is null)
                return;

            int seat = Array.IndexOf(room.Members, player);
            if (seat >= 0)
                LeaveLocked(services, room, (byte)seat, restoreTown);
        }
    }

    public byte SetSeat(GameServices services, TownPresence.Connection? player, byte seat, byte state)
    {
        lock (_mutex)
        {
            Room? room = Find(player);
            if (room is null || seat >= 8 || (state > 4 && state != 254 && state != 255))
                return 19;

            bool host = ReferenceEquals(room.Members[room.Info.Host], player);
            if ((state >= 254 && !host && !ReferenceEquals(room.Members[seat], player)) ||
                (state < 254 && !ReferenceEquals(room.Members[seat], player)))
            {
                return 8;
            }

            if (state == 254 && room.Members[seat] is not null)
            {
                LeaveLocked(services, room, seat, true);
                return 0;
            }

            if (room.Info.State != 1 || (state == 255 && room.Members[seat] is not null))
                return 19;
            if (state < 3 && ((room.Info.Mode == 1 || room.Info.Mode == 4) != (state == 0)))
                return 19;

            room.Info.Seats[seat].Team = state;
            room.Info.Seats[seat].Ready = false;
            Publish(services.Town, room, false);
            return 0;
        }
    }

    public byte SetMode(GameServices services, TownPresence.Connection? player, byte mode)
    {
        lock (_mutex)
        {
            Room? room = Find(player);
            if (room is null || room.Info.State != 1 || mode < 1 || mode > 5 || room.Info.Mode == 6)
                return 19;
            if (!ReferenceEquals(room.Members[room.Info.Host], player))
                return 8;
            if (!ValidMap(services, room.Info.Map, mode))
                return 19;

            room.Info.Mode = mode;
            byte team = 1;
            for (int i = 0; i < room.Members.Length; i++)
            {
                if (room.Members[i] is not null)
                {
                    room.Info.Seats[i].Team = mode is 1 or 4 ? (byte)0 : team;
                    room.Info.Seats[i].Ready = false;
                    team = team == 1 ? (byte)2 : (byte)1;
                }
            }

            Publish(services.Town, room, false);
            return 0;
        }
    }

    public byte SetMap(GameServices services, TownPresence.Connection? player, ushort map)
    {
        lock (_mutex)
        {
            Room? room = Find(player);
            if (room is null || room.Info.State != 1 || !ValidMap(services, map, room.Info.Mode))
                return 19;
            if (!ReferenceEquals(room.Members[room.Info.Host], player))
                return 8;

            room.Info.Map = map;
            var recipients = new List<TownPresence.Connection>(8);
            for (int i = 0; i < room.Members.Length; i++)
            {
                if (room.Members[i] is not null)
                    recipients.Add(room.Members[i]!);
            }

            if (room.Info.Mode == 6)
                Send(services.Town, room, WorldAndPvpPackets.BuildPvpRoomState(room.Info));
            else
                services.Town.Broadcast(room.Channel, WorldAndPvpPackets.BuildPvpRoomState(room.Info), recipients);
            return 0;
        }
    }

    // ---------------- session/pvp_invitation.cpp ----------------

    private void ExpireInvitations()
    {
        ulong now = ServerSession.TickMs();
        List<ushort>? expiredKeys = null;
        foreach (var kv in _invitations)
        {
            Invitation inv = kv.Value;
            if (inv.Expires <= now || !IsAlive(inv.Source) || !IsAlive(inv.Target))
            {
                expiredKeys ??= [];
                expiredKeys.Add(kv.Key);
            }
        }

        if (expiredKeys is not null)
        {
            foreach (ushort key in expiredKeys)
                _invitations.Remove(key);
        }
    }

    public byte Invite(GameServices services, TownPresence.Connection? player, ushort target, uint argument)
    {
        lock (_mutex)
        {
            ExpireInvitations();
            Room? room = Find(player);
            TownPresence town = services.Town;
            if (room is null || room.Info.State != 1 || room.Info.Mode == 6)
                return 19;

            if (!IsAlive(player) ||
                !town.Snapshot(player, out TownPresenceState sourceState, false) ||
                !town.LookupChannel(player, target, out TownPresenceState targetState, out TownPresence.Connection? targetConn, false) ||
                !IsAlive(targetConn) ||
                ReferenceEquals(targetConn, player))
            {
                return 3;
            }

            if (Find(targetConn) is not null ||
                !town.Snapshot(targetConn, out TownPresenceState lobby) ||
                lobby.Channel != room.Channel)
            {
                return 18;
            }

            if (_invitations.ContainsKey(target))
                return 18;

            bool hasFreeSeat = false;
            for (int i = 0; i < room.Info.Seats.Length; i++)
            {
                if (room.Info.Seats[i].Actor == ushort.MaxValue && room.Info.Seats[i].Team == byte.MaxValue)
                {
                    hasFreeSeat = true;
                    break;
                }
            }
            if (!hasFreeSeat)
                return 4;

            if (!town.Send(targetConn, new WireFrame { ProtocolId = 2, Body = [.. sourceState.Identity] }))
                return 3;

            var body = new ByteBuffer(7);
            body.U16(player!.ActorId);
            body.U8(2);
            body.U32(argument);

            if (!town.Send(targetConn, new WireFrame { ProtocolId = 7, Body = body.Raw() }))
                return 3;

            _invitations[target] = new Invitation
            {
                Source = player,
                Target = targetConn,
                SourceCharacter = sourceState.CharacterId,
                TargetCharacter = targetState.CharacterId,
                RoomId = room.Info.Id,
                Expires = ServerSession.TickMs() + 30_000UL,
            };
            return 0;
        }
    }

    public byte ReplyInvitation(GameServices services, TownPresence.Connection? player, ushort source, bool rejected)
    {
        lock (_mutex)
        {
            ExpireInvitations();
            if (!IsAlive(player))
                return 19;

            if (!_invitations.TryGetValue(player!.ActorId, out Invitation? invitation))
                return 19;

            TownPresence.Connection? sourceConn = LockAlive(invitation.Source);
            if (sourceConn is null ||
                sourceConn.ActorId != source ||
                !ReferenceEquals(LockAlive(invitation.Target), player))
            {
                return 19;
            }

            TownPresence town = services.Town;
            if (!town.Snapshot(sourceConn, out TownPresenceState sourceState, false) ||
                !town.Snapshot(player, out TownPresenceState targetState) ||
                sourceState.CharacterId != invitation.SourceCharacter ||
                targetState.CharacterId != invitation.TargetCharacter)
            {
                return 19;
            }

            _invitations.Remove(player.ActorId);

            if (rejected)
            {
                var reply = new WireFrame
                {
                    Type = 1,
                    ProtocolId = 11,
                    Body = [0, 0x83, 2],
                };
                return town.Send(sourceConn, reply) ? (byte)0 : (byte)3;
            }

            Room? room = Find(sourceConn);
            if (room is null || room.Info.Id != invitation.RoomId || room.Channel != targetState.Channel)
                return 19;

            return JoinLocked(services, player, room.Info.Id, room.Password);
        }
    }
}
