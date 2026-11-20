// Game packet router: one opcode at a time, per session.
// Login flow (measured from the 11-16 server + HF capture):
//   on connect: server sends op1 (392B channel info) + op1 (72B login channel)
//   op1554 prelogin -> reply op1554 (type 1, 1 byte {1}); stores PreloginMid
//   op8 roster admission -> resolve account (no reply)
//   op1 C2S login -> parse Mid, resolve account (no reply)
//   op2 character list (subtype 2) -> reply op2 subtype-2 (the roster)
// Town entry (measured from game-24):
//   op4 select character (2B body: slot u16) -> set character + spawn,
//     join the town room, reply: op2 subtype-0, op2 subtype-1, op1367,
//     op23, op24 (in that order).
//   op120 town ready (0B body) -> reply op124 scene complete.
// Account resolution order: launcher-verified Mid for this IP
// (login_sessions) -> login MidText (op1 only) -> PreloginMid -> "10000001".
// Spawn rule (user, 2026-11-20): before quest 3149, select -> 38/0
// (1677,222). Quest tracking is not implemented yet, so every fresh
// character spawns at 38/0 for now.

using DnfServer.Game;
using DnfServer.Game.Dungeon;
using DnfServer.Game.Town;
using DnfServer.Infrastructure;
using DnfServer.Protocol;

namespace DnfServer.Host;

public sealed class GamePacketRouter
{
    private const string ExpectedMid = "10000001";

    private readonly GameSession _session;
    private readonly AccountStore _accounts;
    private readonly CharacterStore _characters;
    private readonly TownRoomRegistry _rooms;

    public GamePacketRouter(GameSession session, AccountStore accounts, CharacterStore characters, TownRoomRegistry rooms)
    {
        _session = session;
        _accounts = accounts;
        _characters = characters;
        _rooms = rooms;
        Cipher = new PlaintextGameCipher();
    }

    // Cipher for this session's game traffic. Plaintext until the op1
    // key exchange negotiates the session cipher.
    public IGameCipher Cipher { get; set; }

    // Handle one decoded client packet. Returns the replies to send,
    // in order (empty = no reply).
    public IReadOnlyList<GameReply> Handle(ushort opcode, byte[] body)
    {
        switch (opcode)
        {
            case Opcodes.ChannelList: // op1554 prelogin
                return HandlePrelogin(body);
            case Opcodes.LoginHello: // op1 C2S login
                return HandleLogin(body);
            case 8: // op8 roster admission
                return HandleRosterAdmission(body);
            case Opcodes.GetUserInfo: // op2 character list / user info
                return HandleUserInfo(body);
            case Opcodes.CharacterSelect: // op4 select character -> town entry
                return HandleCharacterSelect(body);
            case Opcodes.TownReady: // op120 town ready -> scene complete
                return HandleTownReady(body);
            case Opcodes.EnterSelectDungeon: // op15 enter dungeon selection
                return HandleEnterSelectDungeon(body);
            case Opcodes.SelectDungeon: // op16 select dungeon -> StartMap
                return HandleSelectDungeon(body);
            case Opcodes.MoveMap: // op45 C2S move between dungeon rooms -> next room's StartMap
                return HandleMoveMap(body);
            case Opcodes.DungeonProgress: // op143 C2S tutorial flag (6B) -- log only
                return HandleDungeonProgress(body);
            case Opcodes.FinishLoading: // op37 C2S finish loading (8B) -- log only
                return HandleFinishLoadingC2S(body);
            case Opcodes.EnterRoom: // op30 C2S (INCREASE_STATUS) -- never observed; log only
                Console.WriteLine($"[game] session={_session.Id} op30 C2S ({body.Length}B); logged, no reply");
                return Array.Empty<GameReply>();
            case Opcodes.DprotoCallback: // op1270 sync ping -- drains one room notice
            case Opcodes.Sync1715: // op1715 sync ping -- drains one room notice
                return HandleDungeonSync(opcode, body);
            case Opcodes.State1930: // op1930 state/movement sync -- parse header, log, NO reply
                return HandleState1930(body);
            case Opcodes.SetUserArea: // op36 C2S SET_USER_AREA (21B) -- log only, no reply
                return HandleSetUserArea(body);
            case Opcodes.UseSkill: // op38 C2S USE_SKILL (15B) -- log only, no reply
                return HandleUseSkill(body);
            default:
                Console.WriteLine($"[game] session={_session.Id} unhandled opcode {opcode}; ignored");
                return Array.Empty<GameReply>();
        }
    }

    private IReadOnlyList<GameReply> HandlePrelogin(byte[] body)
    {
        if (_session.PreloginAccepted)
            throw new InvalidDataException("Duplicate prelogin request.");
        (string mid, byte webSite) = Prelogin.Parse(body);
        _session.PreloginMid = mid;
        _session.PreloginAccepted = true;
        Console.WriteLine($"[game] session={_session.Id} prelogin mid={mid} website={webSite}");
        return new[] { new GameReply(Opcodes.ChannelList, 1, new byte[1] { 1 }) };
    }

    private IReadOnlyList<GameReply> HandleLogin(byte[] body)
    {
        LoginRequest login = LoginRequest.Parse(body);
        Console.WriteLine($"[game] session={_session.Id} login mid={login.MidText} version={login.VersionFront}/{login.VersionBack}/{login.PackedVersion} group={login.ServerGroup}");
        Account account = ResolveAccount(login.MidText);
        _session.Account = account;
        Console.WriteLine($"[game] session={_session.Id} login admitted accountId={account.Id} mid={account.Mid}");
        return Array.Empty<GameReply>();
    }

    private IReadOnlyList<GameReply> HandleRosterAdmission(byte[] body)
    {
        if (_session.Account == null)
        {
            Account account = ResolveAccount(null);
            _session.Account = account;
            Console.WriteLine($"[game] session={_session.Id} roster admission accountId={account.Id} mid={account.Mid}");
        }
        return Array.Empty<GameReply>();
    }

    private IReadOnlyList<GameReply> HandleUserInfo(byte[] body)
    {
        // C2S op2 request (31 bytes): subtype byte at [12], name length
        // u32 at [15:19], account name at [19:19+len].
        if (body.Length < 19)
        {
            Console.WriteLine($"[game] session={_session.Id} op2 request too short ({body.Length}B); ignored");
            return Array.Empty<GameReply>();
        }
        byte subtype = body[12];
        if (subtype != 2)
        {
            Console.WriteLine($"[game] session={_session.Id} op2 subtype {subtype} not implemented; ignored");
            return Array.Empty<GameReply>();
        }
        if (_session.Account == null)
            _session.Account = ResolveAccount(null);
        // Bootstrap: first login gets a default character so the client
        // can enter the town immediately (no create-character flow yet).
        _characters.EnsureDefaultCharacter(_session.Account.Id, _session.Account.Mid);
        IReadOnlyList<Character> roster = _characters.ListByAccount(_session.Account.Id);
        IReadOnlyDictionary<int, IReadOnlyList<AppearanceRow>> appearances = _characters.LoadAppearances(roster);
        byte[] rosterBody = CharacterListPacket.Build(roster, appearances);
        Console.WriteLine($"[game] session={_session.Id} op2 subtype-2 roster: {roster.Count} characters, {rosterBody.Length}B");
        return new[] { new GameReply(Opcodes.GetUserInfo, 0, rosterBody) };
    }

    private IReadOnlyList<GameReply> HandleCharacterSelect(byte[] body)
    {
        // C2S op4 body is 2 bytes: the roster slot (u16 LE) to enter with.
        if (body.Length < 2)
        {
            Console.WriteLine($"[game] session={_session.Id} op4 too short ({body.Length}B); ignored");
            return Array.Empty<GameReply>();
        }
        int slot = BitConverter.ToUInt16(body, 0);
        if (_session.Account == null)
            _session.Account = ResolveAccount(null);
        IReadOnlyList<Character> roster = _characters.ListByAccount(_session.Account.Id);
        Character? character = roster.FirstOrDefault(c => c.Slot == slot) ?? roster.FirstOrDefault();
        if (character == null)
        {
            Console.WriteLine($"[game] session={_session.Id} op4 slot {slot}: no character; ignored");
            return Array.Empty<GameReply>();
        }
        _session.SelectedCharacter = character;

        // Spawn: pre-quest-3149 -> 38/0 (1677,222). Quest tracking is not
        // implemented yet, so every character spawns here for now.
        (int townId, int areaId, int x, int y) = TownEntryPackets.PreQuest3149Spawn();
        _session.TownId = townId;
        _session.AreaId = areaId;
        _session.X = x;
        _session.Y = y;
        TownRoom room = _rooms.GetOrCreateShared(townId, areaId);
        room.Join(_session);
        Console.WriteLine($"[game] session={_session.Id} op4 slot {slot} char '{character.Name}' -> {townId}/{areaId} ({x},{y}) room members={room.Count}");

        // Push the updated roster to the members who were already here,
        // so the newcomer appears on their screen too. (The newcomer
        // gets the full roster in its own op24 reply below.)
        {
            var allPositions = room.Members.Select(m => (m.X, m.Y)).ToList();
            byte[] updated = TownEntryPackets.TownRoster(townId, allPositions);
            foreach (GameSession other in room.Members)
            {
                if (other.Id != _session.Id && other.SendAsync != null)
                    _ = other.SendAsync(new GameReply(Opcodes.Roster, 0, updated));
            }
        }

        // Town entry sequence (game-24 order): subtype-0, subtype-1,
        // op1367, op23, op24.
        IReadOnlyDictionary<int, IReadOnlyList<AppearanceRow>> appearances = _characters.LoadAppearances(new[] { character });
        IReadOnlyList<AppearanceRow> rows = appearances.TryGetValue(character.Id, out var found) ? found : Array.Empty<AppearanceRow>();
        byte groupId = 1;
        byte channelId = (byte)(_session.ChannelId);
        byte[] sub0 = SelfProfilePacket.Build(groupId, channelId, (ushort)_session.ServerId,
            character.Name, character.Job, character.GrowType, character.Level,
            _session.Account.Mid, rows);
        byte[] sub1 = Type1Packet.Build(groupId, channelId, (ushort)_session.ServerId,
            exp: 0, hp: 1800, mp: 1400);
        byte[] phase = TownEntryPackets.TownPhase(40);
        byte[] enter = TownEntryPackets.TownEnter(townId, areaId, x, y);
        var positions = room.Members.Select(m => (m.X, m.Y)).ToList();
        byte[] townRoster = TownEntryPackets.TownRoster(townId, positions);
        return new[]
        {
            new GameReply(Opcodes.GetUserInfo, 0, sub0),
            new GameReply(Opcodes.GetUserInfo, 0, sub1),
            new GameReply(Opcodes.TownPhase, 0, phase),
            new GameReply(Opcodes.TownInfo, 0, enter),
            new GameReply(Opcodes.Roster, 0, townRoster),
        };
    }

    private IReadOnlyList<GameReply> HandleTownReady(byte[] body)
    {
        Console.WriteLine($"[game] session={_session.Id} op120 town ready; scene complete");
        return new[] { new GameReply(Opcodes.SceneComplete, 0, TownEntryPackets.SceneComplete()) };
    }

    private IReadOnlyList<GameReply> HandleEnterSelectDungeon(byte[] body)
    {
        // C2S op15 body is a bare 4-byte u32 (the area id). Reply op27
        // (dungeon selection info); the client needs it before it will
        // send op16 (select dungeon). Minimal op27 is all zero; the
        // area id is recorded for the real mapping.
        uint areaId = body.Length >= 4 ? BitConverter.ToUInt32(body, 0) : 0;
        _session.SelectDungeonAreaId = areaId;
        byte[] select = DungeonSelectPacket.Build();
        Console.WriteLine($"[game] session={_session.Id} op15 enter-select-dungeon area={areaId} -> op27 selection info {select.Length}B");
        return new[] { new GameReply(Opcodes.DungeonSelectInfo, 0, select) };
    }

    private IReadOnlyList<GameReply> HandleSelectDungeon(byte[] body)
    {
        // C2S op16 body is a bare 21-byte body (padded 25/32 also seen):
        // [0:4] dungeonId u32, [4] difficulty u8 (<= 4).
        if (body.Length < 5)
        {
            Console.WriteLine($"[game] session={_session.Id} op16 select-dungeon too short ({body.Length}B); ignored");
            return Array.Empty<GameReply>();
        }
        uint dungeonId = BitConverter.ToUInt32(body, 0);
        byte difficulty = body[4];
        Console.WriteLine($"[game] session={_session.Id} op16 select-dungeon id={dungeonId} difficulty={difficulty}");

        // Minimal loop: room 1 is always map 76020, grid (0,0).
        // The requested dungeon id is logged, not yet mapped to a map.
        RoomActors.TryGetRoom(0, 0, out uint mapId, out var actors);
        _session.CurrentMapId = mapId;
        _session.CurrentGridX = 0;
        _session.CurrentGridY = 0;

        // Leave the town room (the character is no longer visible in
        // town) and push the updated roster to whoever remains.
        TownRoom? room = _session.CurrentRoom;
        if (room != null)
        {
            int townId = room.TownId;
            room.Leave(_session);
            var allPositions = room.Members.Select(m => (m.X, m.Y)).ToList();
            byte[] updated = TownEntryPackets.TownRoster(townId, allPositions);
            foreach (GameSession other in room.Members)
            {
                if (other.SendAsync != null)
                    _ = other.SendAsync(new GameReply(Opcodes.Roster, 0, updated));
            }
        }

        byte[] startMap = StartMapPacket.Build(0, 0, mapId, actors);
        Console.WriteLine($"[game] session={_session.Id} op29 StartMap map={mapId} grid=(0,0) {startMap.Length}B");
        // Queue the per-room notices (op143, op37, op30); the client
        // paces them with sync packets (op1270 / op1715). Refilled on
        // every StartMap, so each room gets its own set.
        foreach (GameReply notice in RoomInteractionPackets.RoomSequenceForRoom(0, 0,
            Opcodes.DungeonProgress, Opcodes.FinishLoading, Opcodes.EnterRoom))
            _session.PendingRoomNotices.Enqueue(notice);
        return new[] { new GameReply(Opcodes.StartMap, 0, startMap) };
    }

    private IReadOnlyList<GameReply> HandleMoveMap(byte[] body)
    {
        // C2S op45 (100B, game-19-10 recv-0047, sent once when the
        // player crosses to the next room): [0]=03, [3]=0x10,
        // [4]=target gridX, [5]=target gridY. The rest is movement
        // state (two varying u16s, fixed tail 08 00 38 04 ... 70 04)
        // and is not parsed yet. Reply (game-19-10 send-0094/0095):
        // S2C op45 (type 1, 16B, [0]=01) then op29 StartMap for the
        // target room, with its monsters.
        if (body.Length < 6)
        {
            Console.WriteLine($"[game] session={_session.Id} op45 move-map too short ({body.Length}B); ignored");
            return Array.Empty<GameReply>();
        }
        byte gridX = body[4];
        byte gridY = body[5];
        if (!RoomActors.TryGetRoom(gridX, gridY, out uint mapId, out var actors))
        {
            Console.WriteLine($"[game] session={_session.Id} op45 move-map to unmapped room ({gridX},{gridY}); ignored");
            return Array.Empty<GameReply>();
        }
        _session.CurrentMapId = mapId;
        _session.CurrentGridX = gridX;
        _session.CurrentGridY = gridY;
        byte[] startMap = StartMapPacket.Build(gridX, gridY, mapId, actors);
        Console.WriteLine($"[game] session={_session.Id} op45 move-map -> ({gridX},{gridY}) map={mapId} actors={actors.Count} StartMap {startMap.Length}B");
        foreach (GameReply notice in RoomInteractionPackets.RoomSequenceForRoom(gridX, gridY,
            Opcodes.DungeonProgress, Opcodes.FinishLoading, Opcodes.EnterRoom))
            _session.PendingRoomNotices.Enqueue(notice);
        return new[]
        {
            new GameReply(Opcodes.MoveMap, 1, RoomInteractionPackets.MoveMapNotice()),
            new GameReply(Opcodes.StartMap, 0, startMap),
        };
    }

    private IReadOnlyList<GameReply> HandleDungeonProgress(byte[] body)
    {
        // C2S op143 (6B): [0]=00, [1]=flag (0x1e=30 / 0x24=36 in
        // game-19-10), [2:5]=zeros, [5]=01. Town phase only; the
        // capture shows no S2C reply, so log and send nothing.
        byte flag = body.Length >= 2 ? body[1] : (byte)0;
        Console.WriteLine($"[game] session={_session.Id} op143 tutorial flag={flag} ({body.Length}B); logged, no reply");
        return Array.Empty<GameReply>();
    }

    private IReadOnlyList<GameReply> HandleFinishLoadingC2S(byte[] body)
    {
        // C2S op37 (8B, all zeros): finish loading a map. No
        // attributable S2C reply in game-19-10 (37.8); log and send
        // nothing. (S4 maps op37 -> noti 124; that is S4-only.)
        Console.WriteLine($"[game] session={_session.Id} op37 finish loading ({body.Length}B); logged, no reply");
        return Array.Empty<GameReply>();
    }

    private IReadOnlyList<GameReply> HandleState1930(byte[] body)
    {
        // C2S op1930 (96-212B): fire-and-forget client state sync.
        // Proven by game-19-10: NO S2C reply follows it (17 op1930s
        // in session 9fea80c7 -> 0 S2C op38; S2C op38 is DIE_MONSTER,
        // not a movement echo). Body = 22B fixed prefix + opaque
        // blob; no position is decodable, so nothing is updated.
        if (MovementPackets.TryParseState1930(body, out var header))
        {
            Console.WriteLine($"[game] session={_session.Id} op1930 state ({body.Length}B) wellFormed={header.IsWellFormed} lenField={header.LengthField} innerLen={header.InnerLength} field21={header.Field21}; logged, no reply");
        }
        else
        {
            Console.WriteLine($"[game] session={_session.Id} op1930 state too short ({body.Length}B); logged, no reply");
        }
        return Array.Empty<GameReply>();
    }

    private IReadOnlyList<GameReply> HandleSetUserArea(byte[] body)
    {
        // C2S op36 SET_USER_AREA (21B, game-19-10 9fea80c7 seq47):
        // no S2C reply follows it. Single sample, fields
        // unconfirmed -- log the raw bytes, do not parse position.
        string hex = body.Length > 0 ? Convert.ToHexString(body) : "(empty)";
        Console.WriteLine($"[game] session={_session.Id} op36 set-user-area ({body.Length}B) body={hex}; logged, no reply");
        return Array.Empty<GameReply>();
    }

    private IReadOnlyList<GameReply> HandleUseSkill(byte[] body)
    {
        // C2S op38 USE_SKILL (15B): [1:3]=skill id u16. No S2C
        // reply follows it in game-19-10. Log only.
        if (MovementPackets.TryParseUseSkill(body, out ushort skillId))
            Console.WriteLine($"[game] session={_session.Id} op38 use-skill id={skillId} ({body.Length}B); logged, no reply");
        else
            Console.WriteLine($"[game] session={_session.Id} op38 use-skill too short ({body.Length}B); logged, no reply");
        return Array.Empty<GameReply>();
    }

    private IReadOnlyList<GameReply> HandleDungeonSync(ushort opcode, byte[] body)
    {
        // C2S op1270 (0B) / op1715 (17B): client sync pings, sent
        // continuously in town and in dungeons. While in a dungeon
        // with queued room notices, each sync drains exactly one
        // (op143 -> op37 -> op30 per room, game-19-10). In town, or
        // with an empty queue, they are just pings: log and send nothing.
        if (_session.InDungeon && _session.PendingRoomNotices.Count > 0)
        {
            GameReply next = _session.PendingRoomNotices.Dequeue();
            Console.WriteLine($"[game] session={_session.Id} op{opcode} sync -> room notice op{next.Opcode} ({next.Body.Length}B, {_session.PendingRoomNotices.Count} left)");
            return new[] { next };
        }
        return Array.Empty<GameReply>();
    }

    // Resolve an account by Mid, creating it on first sight.
    // Order: launcher-verified Mid for this IP -> login MidText ->
    // PreloginMid -> the default ExpectedMid.
    private Account ResolveAccount(string? loginMidText)
    {
        string? mid = _accounts.GetMidByLoginSessionIp(_session.RemoteIp.ToString())
            ?? loginMidText
            ?? _session.PreloginMid;
        if (string.IsNullOrEmpty(mid) || mid == "0")
            mid = _session.PreloginMid;
        if (string.IsNullOrEmpty(mid) || mid == "0")
            mid = ExpectedMid;
        Account account = _accounts.GetOrCreateByMid(mid);
        _accounts.UpdateLastLogin(account.Id, _session.RemoteIp.ToString());
        return account;
    }
}
