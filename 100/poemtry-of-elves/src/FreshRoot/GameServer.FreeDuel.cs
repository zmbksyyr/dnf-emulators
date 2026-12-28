using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private const byte DuelClosed = 0xFE;
    private const byte DuelEmpty = 0xFF;
    private const int DuelSeatCount = 8;
    // In this client's PVP map list, 0 is Random and entries 1–7 are playable.
    private const short LastDuelMap = 7;
    private const int DuelRoomLimit = 128;
    private const byte DuelIndividualMode = 1;
    private const byte DuelTeamMode = 2;
    private const byte DuelPracticeMode = 6;
    private readonly SemaphoreSlim _duelGate = new(1, 1);
    private readonly Dictionary<ushort, DuelRoom> _duelRooms = new();
    private readonly HashSet<GameSession> _duelLobby = new();
    private readonly Dictionary<GameSession, DuelRoom> _duelMembership = new();
    private ushort _nextDuelRoom;

    private enum DuelRound { Waiting, Fighting, Ranking, Results }

    private sealed class DuelSeat
    {
        public byte Index { get; init; }
        public byte State { get; set; } = DuelEmpty;
        public GameSession? Player { get; set; }
        public ushort UserId { get; set; }
        public bool Ready { get; set; }
        public bool Alive { get; set; }
        public bool Acknowledged { get; set; }
        public int Kills { get; set; }
        public int Deaths { get; set; }
        public bool Departed { get; set; }
        public bool Combatant => Player != null && State <= 2;
    }

    private sealed class DuelRoom(ushort id, byte nameType, byte[] name, short map, byte[]? password, byte mode, bool isPractice = false)
    {
        public ushort Id { get; } = id;
        public byte NameType { get; } = nameType;
        public byte[] Name { get; } = name;
        public short Map { get; set; } = map;
        public byte[]? Password { get; } = password;
        public byte Mode { get; set; } = mode;
        public DuelRound Round { get; set; }
        public DuelSeat? Winner { get; set; }
        public int RoundVersion { get; set; }
        public DuelSeat[] Seats { get; } = Enumerable.Range(0, DuelSeatCount).Select(index => new DuelSeat { Index = (byte)index }).ToArray();
        public IEnumerable<DuelSeat> Occupied => Seats.Where(seat => seat.Player != null);
        public IEnumerable<DuelSeat> Connected => Occupied.Where(seat => !seat.Departed);
        public IEnumerable<GameSession> Members => Connected.Select(seat => seat.Player!);
        public byte OwnerIndex { get; set; }
        public DuelSeat Owner => Seats[OwnerIndex];
        public bool IsPractice { get; } = isPractice;
        public bool TeamMode => Mode == DuelTeamMode;
    }

    private static bool IsDuelChannel(GameSession player) => player.GamePort == ChannelTable.FreeDuelPort;

    private async Task SendDuelAsync(GameSession player, ushort op, byte[] body, byte cls = 0)
    {
        if (player.Stream is not Stream stream) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await SendAsync(stream, player, cls, op, body, "duel-" + op, cancellationToken: timeout.Token);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            _log.Write($"DIAG duel-send-failed char={player.Selected?.Id} op={op}: {ex.Message}");
            stream.Dispose();
        }
    }

    private Task PublishDuelAsync(IEnumerable<GameSession> viewers, ushort op, byte[] body) =>
        Task.WhenAll(viewers.Select(viewer => SendDuelAsync(viewer, op, body)));

    private IEnumerable<GameSession> DuelObservers(DuelRoom room) =>
        room.IsPractice ? room.Members : _duelLobby;

    private async Task EnterDuelLobbyAsync(GameSession player)
    {
        await _duelGate.WaitAsync();
        try
        {
            player.Phase = "DuelLobby";
            player.ChannelReconnect = false;
            if (player.Selected != null && player.Account != null)
            {
                player.Selected = _store.EnsureDuelSkillProfile(player.Account, player.Selected);
                int rosterIndex = player.Roster.FindIndex(c => c.Id == player.Selected.Id);
                if (rosterIndex >= 0) player.Roster[rosterIndex] = player.Selected;
            }
            SetChannelEntryTown(player);
            _duelLobby.Add(player);
            await SendDuelAsync(player, 23, Packets.UserArea((uint)player.Selected!.Id, player.Town, player.Area, player.X, player.Y, player.Dir));
            await SendDuelAsync(player, 24, Packets.AreaUsersSelf(player.Town, player.Area, (uint)player.Selected.Id, player.X, player.Y, player.Dir));
            await SendDuelUserInfoAsync(player, player);
            await SendDuelInventoryAsync(player);
            foreach (var room in _duelRooms.Values.Where(room => !room.IsPractice))
                foreach (var member in room.Members)
                    await SendDuelPreviewAsync(player, member);
            await SendDuelAsync(player, 41, DuelRoomList(_duelRooms.Values.Where(room => !room.IsPractice)));
            _log.Write($"DIAG duel-lobby char={player.Selected?.Id} town={player.Town} area={player.Area} rooms={_duelRooms.Count}");
        }
        finally { _duelGate.Release(); }
    }

    // Selecting a character on the duel channel skips TownBurstAsync, which normally
    // initializes the client's inventory UI. Send the same persisted item snapshots
    // here so the duel lobby doesn't look as if unequipped items were deleted.
    private async Task SendDuelInventoryAsync(GameSession player)
    {
        if (player.Selected == null || player.Stream is not Stream stream) return;

        var selected = player.Selected;
        uint gold = (uint)Math.Max(0, CharStore.GetGold(selected));
        var inventory = CharStore.GetInventory(selected);
        ushort extraSlots = CharStore.GetExpansionExtraSlots(selected);
        await SendDuelAsync(player, 13, Packets.ItemHead13());
        await SendDuelAsync(player, 13, Packets.ItemContainer13(47u));
        await SendDuelAsync(player, 13, Packets.ItemMain13Town(gold, inventory, extraSlots,
            CharStore.GetUnsealed(selected), CharStore.GetDurability(selected), null, CharStore.GetBagSortLocks(selected)));
        await SendAvatarInventoryAsync(stream, player);
        await SendPetsAsync(stream, player);
        await SendDuelAsync(player, 13, Packets.ItemContainer13(31u));
        await SendDuelAsync(player, 13, MedalInventory(selected));
        await SendDuelAsync(player, 13, TalismanInventory(selected));
        foreach (var talisman in CharStore.GetWornTalismans(selected))
            await SendDuelAsync(player, 14, TalismanWorn14(talisman));
        await SendDuelAsync(player, 13, Packets.ItemContainer13(48u));
        await SendDuelAsync(player, 13, Packets.PersonalCargo13(selected));
        await SendDuelAsync(player, 13, AccountCargo13(player));

        // Duel character selection also skips the normal town skill-tree snapshot.
        // Without op19 the client can show a blank skill tree while persisted SP
        // remains spent, making learned skills appear to have vanished.
        int availableSp = AvailableSp(player, selected.Level);
        int availableTp = CharStore.AvailableDuelTp(selected);
        await SendDuelAsync(player, 19, Packets.SkillInfoTown(availableSp, SkillList(player), availableTp));
        _log.Write($"DIAG duel-inventory char={selected.Id} items={inventory.Count} gold={gold} extraSlots={extraSlots}");
        _log.Write($"DIAG duel-skill-snapshot char={selected.Id} skills={SkillList(player).Count} sp={availableSp} tp={availableTp}");
    }

    private async Task LeaveDuelAsync(GameSession player, bool disconnected)
    {
        if (!IsDuelChannel(player)) return;
        await _duelGate.WaitAsync();
        try
        {
            if (disconnected) _duelLobby.Remove(player);
            if (_duelMembership.TryGetValue(player, out var room)) await RemoveDuelMemberAsync(room, player);
        }
        finally { _duelGate.Release(); }
    }

    private async Task<bool> RouteDuelAsync(GameSession player, ushort op, byte[] body)
    {
        if (op is 3 or 4 or 7)
        {
            // Clear room state before normal exit, handoff, or character selection changes the session.
            if (op != 4 || player.Authed && body.Length >= 2 && BinaryPrimitives.ReadUInt16LittleEndian(body) < player.Roster.Count)
                await LeaveDuelAsync(player, disconnected: true);
            return false;
        }
        if (op is not (15 or 16 or 36 or >= 50 and <= 59 or 112 or 298 or 299)) return false;
        await _duelGate.WaitAsync();
        try
        {
            if (!CurrentPlayer(player) || !_duelLobby.Contains(player)) return true;
            _duelMembership.TryGetValue(player, out var room);
            var seat = room?.Occupied.Single(s => s.Player == player);
            switch (op)
            {
                case 36:
                    await SendDuelAreaAsync(player, room != null);
                    break;
                case 50 when room == null:
                    await CreateDuelRoomAsync(player, body);
                    break;
                case 51 when room == null:
                    await JoinDuelRoomAsync(player, body);
                    break;
                case 52 when room != null && body.Length == 2:
                    await ChangeDuelSeatAsync(room, seat!, body[0], body[1]);
                    break;
                case 53 when room?.Round == DuelRound.Waiting && body.Length == 1:
                    await SetDuelReadyAsync(room, seat!, body[0] != 0);
                    break;
                case 54 when room?.Round == DuelRound.Waiting && !room.IsPractice && seat == room.Owner && body.Length == 1 && body[0] is DuelIndividualMode or DuelTeamMode:
                    await SetDuelModeAsync(room, body[0]);
                    break;
                case 55 when room?.Round == DuelRound.Fighting && seat!.Combatant && seat.Alive && body.Length is 2 or 5 or 12
                    && BinaryPrimitives.ReadUInt16LittleEndian(body) == seat.UserId:
                    if (!TryResolveDuelKiller(room, seat, body, out var killer))
                    {
                        _log.Write($"DIAG duel-death55-invalid account={player.Account} char={player.Selected?.Id} body={Convert.ToHexString(body)}");
                        break;
                    }
                    _log.Write($"DIAG duel-death55 room={room.Id} victim={seat.UserId} killer={killer?.UserId.ToString() ?? "none"} body={Convert.ToHexString(body)}");
                    await RecordDuelDeathAsync(room, seat, killer);
                    break;
                case 56 when room?.Round == DuelRound.Fighting && seat!.Combatant && body.Length == 32:
                    await BeginDuelRankingAsync(room, null);
                    break;
                case 57 when room?.Round == DuelRound.Results && body.Length == 0:
                case 58 when room?.Round == DuelRound.Ranking && body.Length is 70 or 78:
                    seat!.Acknowledged = true;
                    if (room.Connected.All(member => member.Acknowledged)) await AdvanceDuelSettlementAsync(room);
                    break;
                case 59 when room?.Round == DuelRound.Waiting && seat == room.Owner && body.Length == 2:
                    await SetDuelMapAsync(room, player, BinaryPrimitives.ReadInt16LittleEndian(body));
                    break;
                case 54:
                    _log.Write($"DIAG duel-mode-rejected room={room?.Id} requesterSeat={seat?.Index} ownerSeat={room?.OwnerIndex} round={room?.Round} requested={(body.Length == 1 ? body[0] : -1)}");
                    await SendDuelAsync(player, op, Packets.Fail(19), cls: 1);
                    break;
                case >= 50 and <= 53:
                case 59:
                    await SendDuelAsync(player, op, Packets.Fail(19), cls: 1);
                    break;
                // The client sends load and P2P status with no normal-match reply.
            }
            return true;
        }
        finally { _duelGate.Release(); }
    }

    private static bool TryReadDuelBytes(byte[] body, ref int offset, int limit, out byte[] value)
    {
        value = Array.Empty<byte>();
        if (body.Length - offset < 4) return false;
        int length = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(offset));
        offset += 4;
        if (length < 0 || length > limit || length > body.Length - offset) return false;
        value = body.AsSpan(offset, length).ToArray();
        offset += length;
        return true;
    }

    private static bool TryReadDuelPassword(byte[] body, ref int offset, out byte[]? password)
    {
        password = null;
        if (offset >= body.Length) return false;
        byte flag = body[offset++];
        if (flag == 0)
        {
            // Client sends a fixed 8-byte password slot even when unset.
            if (body.Length - offset > 8 || body.AsSpan(offset).IndexOfAnyExcept((byte)0) >= 0) return false;
            offset = body.Length;
            return true;
        }
        return flag == 1 && TryReadDuelBytes(body, ref offset, 8, out password);
    }

    private async Task CreateDuelRoomAsync(GameSession player, byte[] body)
    {
        _log.Write($"DIAG duel-room-create-request char={player.Selected?.Id} body={Convert.ToHexString(body)}");
        int offset = 1;
        byte[] name = Array.Empty<byte>();
        if (body.Length < 5 || body[0] == 0 && !TryReadDuelBytes(body, ref offset, 29, out name) || body.Length - offset < 4)
        {
            await SendDuelAsync(player, 50, Packets.Fail(19), cls: 1);
            return;
        }
        short map = BinaryPrimitives.ReadInt16LittleEndian(body.AsSpan(offset));
        offset += 2;
        // Practice requests use a GBK room name and a compact trailer instead
        // of a normal password payload. Accept both observed trailers.
        bool practiceTrailer = body.AsSpan(offset).SequenceEqual(new byte[] { 0x00, 0x01, 0x00 })
            || body.AsSpan(offset).SequenceEqual(new byte[] { 0x00, 0x03, 0x00 });
        bool practice = body[0] == 0 && Encoding.GetEncoding(936).GetString(name) == "决斗场练习中"
            && practiceTrailer;
        if (practice)
            _log.Write($"DIAG duel-practice-create-recognized char={player.Selected?.Id} trailer={Convert.ToHexString(body.AsSpan(offset))} map={map}");
        byte[]? password;
        if (practice)
        {
            password = null;
            offset = body.Length; // The compact practice request has no password payload.
        }
        else if (!TryReadDuelPassword(body, ref offset, out password))
        {
            await SendDuelAsync(player, 50, Packets.Fail(19), cls: 1);
            return;
        }
        if (body.Length - offset > 2
            || _duelRooms.Count >= DuelRoomLimit || map is < -1 or > LastDuelMap)
        {
            _log.Write($"DIAG duel-room-create-rejected practice={practice} offset={offset} remaining={body.Length - offset}");
            await SendDuelAsync(player, 50, Packets.Fail(19), cls: 1);
            return;
        }
        do { if (++_nextDuelRoom > short.MaxValue) _nextDuelRoom = 1; } while (_duelRooms.ContainsKey(_nextDuelRoom));
        var room = new DuelRoom(_nextDuelRoom, body[0], name, Math.Max((short)0, map), password,
            mode: practice ? DuelPracticeMode : DuelTeamMode, isPractice: practice);
        _duelRooms.Add(room.Id, room);
        AddDuelMember(room, room.Owner, player);
        await SendDuelUserInfoAsync(player, player);
        await SendDuelAsync(player, 41, DuelRoomList(new[] { room }));
        await SendDuelAreaAsync(player, inRoom: true);
        var viewers = _duelLobby.Where(viewer => viewer != player).ToArray();
        if (!practice)
        {
            await Task.WhenAll(viewers.Where(viewer => !_duelMembership.ContainsKey(viewer))
                .Select(viewer => SendDuelPreviewAsync(viewer, player)));
            await PublishDuelAsync(viewers, 41, DuelRoomList(new[] { room }));
        }
        _log.Write($"DIAG duel-room-create room={room.Id} char={player.Selected?.Id} map={room.Map} practice={room.IsPractice} mode={room.Mode}");
    }

    private void AddDuelMember(DuelRoom room, DuelSeat seat, GameSession player)
    {
        seat.Player = player;
        seat.UserId = (ushort)player.Selected!.Id;
        seat.State = room.TeamMode
            ? room.Occupied.Count(member => member.State == 1) > room.Occupied.Count(member => member.State == 2) ? (byte)2 : (byte)1
            : (byte)0;
        _duelMembership.Add(player, room);
        player.Phase = "DuelRoom";
    }

    private async Task JoinDuelRoomAsync(GameSession player, byte[] body)
    {
        _log.Write($"DIAG duel-room-join-request char={player.Selected?.Id} body={Convert.ToHexString(body)}");
        int offset = 2;
        if (body.Length < 3 || !TryReadDuelPassword(body, ref offset, out var password) || offset != body.Length
            || !_duelRooms.TryGetValue(BinaryPrimitives.ReadUInt16LittleEndian(body), out var room)
            || room.IsPractice || room.Round != DuelRound.Waiting || room.Seats.FirstOrDefault(seat => seat.State == DuelEmpty) is not DuelSeat seat)
        {
            await SendDuelAsync(player, 51, Packets.Fail(19), cls: 1);
            return;
        }
        if ((room.Password == null) != (password == null) || room.Password != null && !room.Password.AsSpan().SequenceEqual(password))
        {
            await SendDuelAsync(player, 51, Packets.Fail(20), cls: 1);
            return;
        }
        var existing = room.Members.ToArray();
        AddDuelMember(room, seat, player);
        // Refresh the joining player before the client enters the room, as on room creation.
        await SendDuelUserInfoAsync(player, player);
        foreach (var peer in existing) await SendDuelUserInfoAsync(player, peer);
        await Task.WhenAll(existing.Select(peer => SendDuelUserInfoAsync(peer, player)));
        await SendDuelPeersAsync(room);
        await SendDuelAsync(player, 51, DuelJoinAck(room), cls: 1);
        await Task.WhenAll(_duelLobby.Where(viewer => !_duelMembership.ContainsKey(viewer))
            .Select(viewer => SendDuelPreviewAsync(viewer, player)));
        await PublishDuelAsync(DuelObservers(room), 43, DuelSeats(room, new[] { seat }));
        await SendDuelAreaAsync(player, inRoom: true);
        _log.Write($"DIAG duel-room-join room={room.Id} char={player.Selected?.Id} seat={seat.Index}");
    }

    private Task SendDuelPreviewAsync(GameSession viewer, GameSession subject) =>
        SendDuelUserInfoAsync(viewer, subject);

    private async Task SendDuelUserInfoAsync(GameSession viewer, GameSession subject)
    {
        if (subject.Selected == null) return;
        await SendDuelAsync(viewer, 2, UserInfo637For(subject, 2, peer: viewer != subject));
        await SendDuelAsync(viewer, 2, TownUserInfo549For(subject));
    }

    private async Task SendDuelAreaAsync(GameSession player, bool inRoom)
    {
        uint area = inRoom ? 0xFEu : player.Area;
        await SendDuelAsync(player, 23, Packets.UserArea((uint)player.Selected!.Id, player.Town, area, player.X, player.Y, player.Dir));
        if (!inRoom) await SendDuelAsync(player, 24, Packets.AreaUsersSelf(player.Town, player.Area, (uint)player.Selected.Id, player.X, player.Y, player.Dir));
    }

    private async Task RefreshDuelPeersAsync(GameSession player)
    {
        await _duelGate.WaitAsync();
        try
        {
            if (_duelMembership.TryGetValue(player, out var room)) await SendDuelPeersAsync(room);
        }
        finally { _duelGate.Release(); }
    }

    private Task SendDuelPeersAsync(DuelRoom room) => Task.WhenAll(room.Connected.Select(async seat =>
    {
        var peers = room.Connected.Where(other => other != seat && other.Player!.UdpEndpoint?.PortWord > 0)
            .Select(other => (other.UserId, other.Player!.UdpEndpoint!, (uint)other.Player.Peer, (byte)100)).ToArray();
        await SendDuelAsync(seat.Player!, 11, PartyUdp.BuildPeers11(peers));
        // Free-duel uses the same P2P host-slot selector as ordinary parties.
        // Explicitly pin the room owner as the P2P host on every refresh/start.
        byte hostSlot = checked((byte)room.Owner.Index);
        if (hostSlot > 3) throw new InvalidDataException("DUEL_P2P_HOST_SLOT");
        await SendDuelAsync(seat.Player!, 26, PartyUdp.BuildHost26(hostSlot));
        _log.Write($"DIAG duel-p2p-map viewer={seat.UserId} viewerSeat={seat.Index} host={room.Owner.UserId} hostSeat={room.Owner.Index} peerCount={peers.Length} peers=[{string.Join(",", peers.Select(peer => $"id={peer.UserId}:network={peer.Item3}:addr0={peer.Item2.Address0}:addr1={peer.Item2.Address1}:port={peer.Item2.PortWord}:type={peer.Item2.NetworkType}"))}]");
    }));

    private async Task ChangeDuelSeatAsync(DuelRoom room, DuelSeat seat, byte index, byte state)
    {
        if (index == seat.Index && state == DuelClosed)
        {
            await RemoveDuelMemberAsync(room, seat.Player!);
            return;
        }
        if (room.Round == DuelRound.Waiting && index < DuelSeatCount)
        {
            var target = room.Seats[index];
            bool validSeatState = room.TeamMode
                ? state is 1 or 2 || state == 3 && seat != room.Owner
                : state == 0 || state == 4 && seat != room.Owner;
            if (target == seat && validSeatState)
            {
                seat.State = state;
                seat.Ready = false;
                _log.Write($"DIAG duel-seat-changed room={room.Id} mode={room.Mode} seat={seat.Index} state={state}");
                await PublishDuelAsync(DuelObservers(room), 43, DuelSeats(room, new[] { seat }));
                await PublishDuelAsync(room.Members, 44, new[] { seat.Index, (byte)0 });
                return;
            }
            if (seat == room.Owner && target != seat && state is DuelClosed or DuelEmpty)
            {
                if (target.Player != null && state == DuelClosed) await RemoveDuelMemberAsync(room, target.Player);
                else if (target.Player == null)
                {
                    target.State = state;
                    await PublishDuelAsync(DuelObservers(room), 43, DuelSeats(room, new[] { target }));
                }
                return;
            }
        }
        await SendDuelAsync(seat.Player!, 52, Packets.Fail(19), cls: 1);
    }

    private async Task SetDuelModeAsync(DuelRoom room, byte mode)
    {
        if (room.Mode == mode) return;
        room.Mode = mode;
        var previouslyReady = room.Connected.Where(seat => seat.Ready).ToArray();
        byte nextTeam = 1;
        foreach (var seat in room.Occupied)
        {
            seat.Ready = false;
            if (seat.Combatant)
            {
                seat.State = room.TeamMode ? nextTeam : (byte)0;
                nextTeam = (byte)(3 - nextTeam);
            }
            else if (seat.State is 3 or 4)
            {
                seat.State = room.TeamMode ? (byte)3 : (byte)4;
            }
        }
        await PublishDuelAsync(DuelObservers(room), 43, DuelSeats(room, room.Seats));
        await PublishDuelAsync(DuelObservers(room), 42, DuelRoomState(room));
        foreach (var seat in previouslyReady)
            await PublishDuelAsync(room.Members, 44, new[] { seat.Index, (byte)0 });
        _log.Write($"DIAG duel-mode-changed room={room.Id} mode={mode} ownerSeat={room.OwnerIndex}");
    }

    private async Task SetDuelMapAsync(DuelRoom room, GameSession player, short map)
    {
        if (map is < -1 or > LastDuelMap)
        {
            await SendDuelAsync(player, 59, Packets.Fail(19), cls: 1);
            return;
        }
        room.Map = Math.Max((short)0, map);
        await PublishDuelAsync(DuelObservers(room), 42, DuelRoomState(room));
        _log.Write($"DIAG duel-map-selected room={room.Id} map={room.Map}");
    }

    private async Task RemoveDuelMemberAsync(DuelRoom room, GameSession player)
    {
        var leaving = room.Connected.Single(seat => seat.Player == player);
        _duelMembership.Remove(player);
        _pendingDuelRelayFrames.TryRemove((uint)player.Peer, out _);

        if (room.Round == DuelRound.Waiting)
        {
            ClearDuelSeat(leaving);
            await ReturnDuelMemberToLobbyAsync(player, room, leaving.Index);
            // Clearing the only seat leaves no practice observers. The owner
            // still needs the empty seat notification to close the room UI.
            if (room.IsPractice)
            {
                if (_duelLobby.Contains(player))
                    await SendDuelAsync(player, 43, DuelSeats(room, new[] { leaving }));
            }
            else await PublishDuelAsync(_duelLobby, 43, DuelSeats(room, new[] { leaving }));
            await RefreshDuelRoomAfterDepartureAsync(room, roundEnded: false);
            await RefreshDuelLobbyPreviewsAsync(player);
            return;
        }

        // Keep the client seat and result row until the remaining clients close results.
        leaving.Departed = true;
        bool forfeited = room.Round == DuelRound.Fighting && leaving.Alive;
        leaving.Alive = false;
        _log.Write($"DIAG duel-round-departure room={room.Id} version={room.RoundVersion} seat={leaving.Index} round={room.Round} forfeit={forfeited}");
        await ReturnDuelMemberToLobbyAsync(player, room, leaving.Index);
        if (_duelLobby.Contains(player)) await SendDuelAsync(player, 43, DuelSeats(room, new[] { new DuelSeat { Index = leaving.Index } }));
        await RefreshDuelLobbyPreviewsAsync(player);

        if (!room.Connected.Any())
        {
            await ResetDuelRoundAsync(room);
            return;
        }
        if (room.Round == DuelRound.Fighting && forfeited)
        {
            leaving.Deaths++;
            await PublishDuelAsync(room.Members, 46, new[] { leaving.Index, byte.MaxValue });
            await CheckDuelEliminationAsync(room);
        }
        else if (room.Round is DuelRound.Ranking or DuelRound.Results && room.Connected.All(member => member.Acknowledged))
            await AdvanceDuelSettlementAsync(room);
    }

    private static void ClearDuelSeat(DuelSeat seat)
    {
        seat.Player = null;
        seat.UserId = 0;
        seat.State = DuelEmpty;
        seat.Ready = false;
        seat.Alive = false;
        seat.Acknowledged = false;
        seat.Departed = false;
        seat.Kills = 0;
        seat.Deaths = 0;
    }

    private async Task ReturnDuelMemberToLobbyAsync(GameSession player, DuelRoom room, byte seatIndex)
    {
        _log.Write($"DIAG duel-room-leave room={room.Id} char={player.Selected?.Id} seat={seatIndex} owner={seatIndex == room.OwnerIndex} remaining={room.Connected.Count()}");
        if (_duelLobby.Contains(player))
        {
            player.Phase = "DuelLobby";
            // The client's module switch closes the room window while its current
            // room still exists. The local seat removal then clears that room.
            await SendDuelAreaAsync(player, inRoom: false);
        }
    }

    private async Task RefreshDuelRoomAfterDepartureAsync(DuelRoom room, bool roundEnded)
    {
        var ownerSeat = room.Owner;
        bool ownerLeaving = ownerSeat.Player == null;
        if (room.Connected.FirstOrDefault() is DuelSeat firstRemaining)
        {
            if (ownerLeaving)
            {
                // Keep the client's existing seat binding whenever its index can host P2P.
                if (firstRemaining.Index > 3)
                {
                    // The old owner occupied a host-compatible seat. Clear the
                    // promoted player's old seat before publishing their new one.
                    ownerSeat.Player = firstRemaining.Player;
                    ownerSeat.UserId = firstRemaining.UserId;
                    ownerSeat.State = firstRemaining.State;
                    ClearDuelSeat(firstRemaining);
                    await PublishDuelAsync(DuelObservers(room), 43, DuelSeats(room, new[] { firstRemaining, ownerSeat }));
                    firstRemaining = ownerSeat;
                }
                room.OwnerIndex = firstRemaining.Index;
            }
            if (ownerLeaving || roundEnded)
                await PublishDuelAsync(DuelObservers(room), 42, DuelRoomState(room));
            await SendDuelPeersAsync(room);
            foreach (var member in room.Occupied)
            {
                bool wasReady = member.Ready;
                member.Ready = false;
                member.Alive = false;
                member.Acknowledged = false;
                if (wasReady) await PublishDuelAsync(room.Members, 44, new[] { member.Index, (byte)0 });
            }
        }
        else
        {
            _duelRooms.Remove(room.Id);
            await PublishDuelAsync(DuelObservers(room), 42, DuelRoomState(room, destroyed: true));
        }
    }

    private async Task RefreshDuelLobbyPreviewsAsync(GameSession player)
    {
        if (_duelLobby.Contains(player))
        {
            // Players already in a room do not receive preview profiles for other rooms.
            foreach (var listedRoom in _duelRooms.Values.Where(room => !room.IsPractice))
                foreach (var member in listedRoom.Members)
                    await SendDuelPreviewAsync(player, member);
        }

    }

    private async Task SetDuelReadyAsync(DuelRoom room, DuelSeat seat, bool ready)
    {
        _log.Write($"DIAG duel-ready-request room={room.Id} mode={room.Mode} seat={seat.Index} ownerSeat={room.OwnerIndex} state={seat.State} ready={ready}");
        if (room.IsPractice || room.Mode == DuelPracticeMode)
        {
            // Dedicated practice rooms do not enter the normal match-start flow.
            // The reference A21 server consumes this ready command without
            // broadcasting ready state or START_PVP.
            _log.Write($"DIAG duel-practice-ready-consumed room={room.Id} char={seat.Player?.Selected?.Id} ready={ready}");
            return;
        }
        if (!seat.Combatant) return;
        if (seat != room.Owner)
        {
            seat.Ready = ready;
            await PublishDuelAsync(room.Members, 44, new[] { seat.Index, ready ? (byte)1 : (byte)0 });
            return;
        }
        if (!ready) return;
        var combatants = room.Occupied.Where(member => member.Combatant).ToArray();
        if (combatants.Length < 2 || combatants.Any(member => member != seat && !member.Ready)
            || room.TeamMode && combatants.Count(member => member.State == 1) != combatants.Count(member => member.State == 2)
            || combatants.Any(member => member.Player!.UdpEndpoint?.PortWord is not > 0))
        {
            _log.Write($"DIAG duel-start-rejected room={room.Id} mode={room.Mode} ownerSeat={room.OwnerIndex} seats=[{string.Join(",", combatants.Select(member => $"{member.Index}:state={member.State}:ready={member.Ready}:endpoint={member.Player!.UdpEndpoint?.PortWord > 0}"))}]");
            await SendDuelAsync(seat.Player!, 53, Packets.Fail(19), cls: 1);
            return;
        }
        room.Round = DuelRound.Fighting;
        room.RoundVersion++;
        room.Winner = null;
        seat.Ready = true;
        foreach (var member in room.Occupied)
        {
            member.Alive = member.Combatant;
            member.Kills = 0;
            member.Deaths = 0;
        }
        await SendDuelPeersAsync(room);
        await PublishDuelAsync(room.Members, 44, new[] { seat.Index, (byte)1 });
        byte chosenMap = room.Map == 0 ? (byte)Random.Shared.Next(1, LastDuelMap + 1) : (byte)room.Map;
        await PublishDuelAsync(room.Members, 45, new[] { chosenMap, room.Mode });
        await PublishDuelAsync(DuelObservers(room), 42, DuelRoomState(room));
        _log.Write($"DIAG duel-match-start room={room.Id} mode={room.Mode} combatants={combatants.Length} map={chosenMap} selection={room.Map}");
        _ = CheckDuelRoundAsync(room, room.RoundVersion, room.Round, TimeSpan.FromMinutes(5));
    }

    private static bool TryResolveDuelKiller(DuelRoom room, DuelSeat victim, byte[] body, out DuelSeat? killer)
    {
        var opponents = room.Occupied.Where(seat => seat.Combatant && seat != victim &&
            (!room.TeamMode || seat.State != victim.State));
        if (body.Length < 12)
        {
            // Keep the existing single-opponent inference for legacy reports.
            var livingOpponents = opponents.Where(seat => seat.Alive).ToArray();
            killer = livingOpponents.Length == 1 ? livingOpponents[0] : null;
            return true;
        }

        ushort killerId = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(2));
        killer = null;
        if (killerId == ushort.MaxValue) return true;

        // A delayed attack can still kill after its owner has died.
        killer = opponents.FirstOrDefault(seat => seat.UserId == killerId);
        return killer != null;
    }

    private async Task RecordDuelDeathAsync(DuelRoom room, DuelSeat dead, DuelSeat? killer)
    {
        dead.Alive = false;
        dead.Deaths++;
        if (killer != null) killer.Kills++;
        await PublishDuelAsync(room.Members, 46, new[] { dead.Index, killer?.Index ?? byte.MaxValue });
        await CheckDuelEliminationAsync(room);
    }

    private async Task CheckDuelEliminationAsync(DuelRoom room)
    {
        var alive = room.Connected.Where(seat => seat.Alive).ToArray();
        if (alive.Length <= 1 || room.TeamMode && alive.All(seat => seat.State == alive[0].State))
            await BeginDuelRankingAsync(room, alive.FirstOrDefault());
    }

    private async Task BeginDuelRankingAsync(DuelRoom room, DuelSeat? winner)
    {
        room.Winner = winner;
        room.Round = DuelRound.Ranking;
        foreach (var member in room.Occupied) member.Acknowledged = false;
        await PublishDuelAsync(room.Members, 49, Array.Empty<byte>());
        _ = CheckDuelRoundAsync(room, room.RoundVersion, room.Round, TimeSpan.FromSeconds(5));
    }

    private async Task AdvanceDuelSettlementAsync(DuelRoom room)
    {
        if (room.Round == DuelRound.Ranking)
        {
            room.Round = DuelRound.Results;
            foreach (var member in room.Occupied) member.Acknowledged = false;
            var result = DuelResult(room);
            _log.Write($"DIAG duel-result-packet room={room.Id} winner={room.Winner?.UserId.ToString() ?? "draw"} winnerSeat={room.Winner?.Index.ToString() ?? "none"} killsDeaths={string.Join(",", room.Occupied.Select(seat => $"{seat.UserId}:{seat.Kills}/{seat.Deaths}"))} body={Convert.ToHexString(result)}");
            await PublishDuelAsync(room.Members, 47, result);
            _ = CheckDuelRoundAsync(room, room.RoundVersion, room.Round, TimeSpan.FromSeconds(10));
            _log.Write($"DIAG duel-match-result room={room.Id} winner={room.Winner?.UserId}");
        }
        else await ResetDuelRoundAsync(room);
    }

    private async Task CheckDuelRoundAsync(DuelRoom room, int version, DuelRound phase, TimeSpan delay)
    {
        await Task.Delay(delay);
        await _duelGate.WaitAsync();
        try
        {
            if (!_duelRooms.TryGetValue(room.Id, out var current) || current != room || room.RoundVersion != version || room.Round != phase) return;
            if (phase == DuelRound.Fighting)
        {
            _log.Write($"DIAG duel-timeout room={room.Id} alive={string.Join(",", room.Occupied.Where(seat => seat.Alive).Select(seat => seat.UserId))} killsDeaths={string.Join(",", room.Occupied.Select(seat => $"{seat.UserId}:{seat.Kills}/{seat.Deaths}"))}");
            await BeginDuelRankingAsync(room, null);
        }
            else await AdvanceDuelSettlementAsync(room);
        }
        catch (Exception ex) { _log.Write($"DIAG duel-settlement-error room={room.Id}: {ex.Message}"); }
        finally { _duelGate.Release(); }
    }

    private async Task ResetDuelRoundAsync(DuelRoom room)
    {
        room.Round = DuelRound.Waiting;
        room.Winner = null;
        var departed = room.Occupied.Where(seat => seat.Departed).ToArray();
        if (departed.Length > 0)
        {
            foreach (var seat in departed) ClearDuelSeat(seat);
            await PublishDuelAsync(DuelObservers(room), 43, DuelSeats(room, departed));
            await RefreshDuelRoomAfterDepartureAsync(room, roundEnded: true);
            return;
        }
        foreach (var member in room.Occupied)
        {
            member.Ready = false;
            member.Alive = false;
            member.Acknowledged = false;
        }
        await PublishDuelAsync(DuelObservers(room), 42, DuelRoomState(room));
    }

    private static byte[] DuelJoinAck(DuelRoom room)
    {
        // The client reads a ready flag and stamina for each of the eight seats.
        // It scales the starting HP by that stamina, including for the joining player.
        var body = new byte[1 + 2 * DuelSeatCount];
        body[0] = 1;
        foreach (var seat in room.Seats)
        {
            int offset = 1 + 2 * seat.Index;
            body[offset] = seat.Ready ? (byte)1 : (byte)0;
            body[offset + 1] = PartyUdp.DefaultStamina;
        }
        return body;
    }

    private static byte[] DuelRoomList(IEnumerable<DuelRoom> rooms)
    {
        var list = rooms.ToArray();
        var data = new List<byte>();
        Wire.PutU16(data, (ushort)list.Length);
        foreach (var room in list)
        {
            Wire.PutU16(data, room.Id);
            data.Add(room.NameType);
            if (room.NameType == 0)
            {
                Wire.PutU32(data, (uint)room.Name.Length);
                data.AddRange(room.Name);
            }
            AddDuelRoomState(data, room, destroyed: false);
            foreach (var seat in room.Seats) AddDuelSeat(data, seat);
            data.Add(room.Password != null ? (byte)1 : (byte)0);
            Wire.PutU32(data, 0);
        }
        return data.ToArray();
    }

    private static void AddDuelRoomState(List<byte> data, DuelRoom room, bool destroyed)
    {
        data.Add(destroyed ? (byte)0 : room.Round == DuelRound.Waiting ? (byte)1 : (byte)2);
        data.Add(room.Owner.Index);
        Wire.PutU16(data, destroyed ? (ushort)0 : unchecked((ushort)room.Map));
        data.Add(destroyed ? (byte)2 : room.Mode);
    }

    private static byte[] DuelRoomState(DuelRoom room, bool destroyed = false)
    {
        var data = new List<byte>(11);
        Wire.PutU16(data, room.Id);
        AddDuelRoomState(data, room, destroyed);
        Wire.PutU32(data, 0);
        return data.ToArray();
    }

    private static void AddDuelSeat(List<byte> data, DuelSeat seat)
    {
        data.Add(seat.State);
        Wire.PutU16(data, seat.Player == null ? ushort.MaxValue : seat.UserId);
    }

    private static byte[] DuelSeats(DuelRoom room, IReadOnlyCollection<DuelSeat> changed)
    {
        var data = new List<byte>();
        Wire.PutU16(data, room.Id);
        data.Add(room.Mode);
        data.Add((byte)changed.Count);
        foreach (var seat in changed)
        {
            data.Add(seat.Index);
            AddDuelSeat(data, seat);
        }
        return data.ToArray();
    }

    private static byte[] DuelResult(DuelRoom room)
    {
        var winner = room.Winner;
        var fighterSeats = room.Occupied.Where(seat => seat.Combatant)
            .OrderByDescending(seat => seat == winner)
            .ThenByDescending(seat => room.TeamMode && seat.State == winner?.State)
            .ThenByDescending(seat => seat.Kills)
            .ThenBy(seat => seat.Deaths)
            .ToArray();
        // The client resolves this byte through the room's seat table.
        var data = new List<byte> { winner?.Index ?? byte.MaxValue };
        data.AddRange(new byte[9]);
        data.Add((byte)fighterSeats.Length);
        foreach (var seat in fighterSeats)
        {
            Wire.PutU16(data, seat.UserId);
            // The client consumes 23 bytes per fighter: ID, four bytes, one byte, then four dwords.
            data.AddRange(new byte[17]);
            Wire.PutU32(data, (uint)seat.Kills);
        }
        Wire.PutU16(data, 0);
        Wire.PutU16(data, ushort.MaxValue);
        Wire.PutU32(data, 0);
        data.Add(winner == null ? (byte)1 : (byte)0);
        data.Add(0);
        Wire.PutU32(data, 0);
        data.Add(0); // No optional ranking records follow.
        return data.ToArray();
    }
}
