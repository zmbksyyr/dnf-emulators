using System.Runtime.CompilerServices;

namespace Citris60.Server;

/// <summary>
/// PVP 决斗场战斗状态机、车轮战轮换（Mode 3）与 ELO 段位经验/胜点持久化结算
/// （1:1 对应 C++ session/pvp_battle.cpp、session/pvp_relay.cpp 与 session/pvp_settlement.cpp）。
/// </summary>
public sealed partial class PvpRegistry
{
    private void Send(TownPresence town, Room room, WireFrame packet)
    {
        for (int i = 0; i < room.Members.Length; i++)
        {
            if (room.Members[i] is not null)
                town.Send(room.Members[i], packet.Clone());
        }
    }

    public byte Ready(GameServices services, TownPresence.Connection? player, bool ready)
    {
        lock (_mutex)
        {
            Room? room = Find(player);
            if (room is null || room.Info.State != 1)
                return 19;

            int seatIdx = Array.IndexOf(room.Members, player);
            if (seatIdx < 0)
                return 19;

            byte seat = (byte)seatIdx;
            if (room.Info.Seats[seat].Team > 2)
                return 18;

            if (seat != room.Info.Host || !ready)
            {
                room.Info.Seats[seat].Ready = ready;
                Send(services.Town, room, WorldAndPvpPackets.BuildPvpReady(seat, ready));
                return 0;
            }

            uint players = 0;
            Span<uint> teams = stackalloc uint[3];
            for (int i = 0; i < room.Members.Length; i++)
            {
                if (room.Members[i] is not null && room.Info.Seats[i].Team <= 2)
                {
                    if (i != seat && !room.Info.Seats[i].Ready)
                        return 22;

                    if (!services.Town.Snapshot(room.Members[i], out TownPresenceState peer, false) || !peer.Network.Valid())
                        return 19;

                    players++;
                    teams[room.Info.Seats[i].Team]++;
                }
            }

            if (players < 2 || (room.Info.Mode != 1 && (teams[1] == 0 || teams[2] == 0)))
                return 14;
            if (room.Info.Mode is not (1 or 2 or 3))
                return 19;
            if (room.Info.Mode == 3 && (teams[1] > 4 || teams[2] > 4))
                return 14;
            if ((room.Info.Mode == 2 || room.Info.Mode == 3) &&
                services.Channels.ChannelType(room.Channel) != 7 &&
                teams[1] != teams[2])
            {
                return 14;
            }

            ushort map = room.Info.Map;
            if (map == 0)
            {
                var candidates = new List<ushort>();
                for (ushort i = 1; i < 256; i++)
                {
                    if (ValidMap(services, i, room.Info.Mode))
                        candidates.Add(i);
                }
                if (candidates.Count == 0)
                    return 19;

                map = candidates[DungeonRandom.NextInt32Inclusive(_random, 0, candidates.Count - 1)];
            }

            if (services.Pvf is null)
                return 19;

            byte channelType = services.Channels.ChannelType(room.Channel);
            bool tournament = (channelType >= 7 && channelType <= 10) || channelType == 13;
            string timeTag = room.Info.Mode == 3
                ? (tournament ? "[pvp relay battle time for tournament]" : "[pvp relay battle time]")
                : (tournament ? "[pvp normal battle time for tournament]" : "[pvp normal battle time]");

            List<double> times = DropRules.DropNumbers(
                DropRules.ReadDropSections(services.Pvf.ReadText("etc/pvp_ref.etc")),
                timeTag);
            if (times.Count != 1 || times[0] <= 0 || times[0] > int.MaxValue)
                return 19;

            room.Info.State = 2;
            room.Info.Seats[seat].Ready = true;
            room.Started = ServerSession.TickMs();
            room.Deadline = room.Started + (ulong)times[0];
            room.RelayActive[0] = byte.MaxValue;
            room.RelayActive[1] = byte.MaxValue;
            room.RelayTurnAt = room.Info.Mode == 3 ? room.Started + 7000UL : 0UL;

            Array.Clear(room.Alive);
            Array.Clear(room.Reported);
            Array.Clear(room.Ended);
            Array.Clear(room.Kills);
            Array.Clear(room.Deaths);
            Array.Clear(room.Scores);
            room.ResultsRequested = false;
            room.ResultsSent = false;
            room.Winner = byte.MaxValue;

            for (int i = 0; i < room.Members.Length; i++)
                room.Alive[i] = room.Members[i] is not null && room.Info.Seats[i].Team <= 2;

            Network(services.Town, room);
            Send(services.Town, room, WorldAndPvpPackets.BuildPvpReady(seat, true));
            Send(services.Town, room, new WireFrame
            {
                ProtocolId = 45,
                Body = [(byte)map, WorldAndPvpPackets.PvpWireMode(room.Info.Mode)],
            });

            var members = new List<TownPresence.Connection>(8);
            for (int i = 0; i < room.Members.Length; i++)
            {
                if (room.Members[i] is not null)
                    members.Add(room.Members[i]!);
            }
            services.Town.Broadcast(room.Channel, WorldAndPvpPackets.BuildPvpRoomState(room.Info), members);
            return 0;
        }
    }

    private void RequestResults(TownPresence town, Room room)
    {
        if (room.ResultsRequested)
            return;

        room.ResultsRequested = true;
        room.Deadline = ServerSession.TickMs() + 5000UL;
        Send(town, room, new WireFrame { ProtocolId = 49 });
    }

    private void CheckWinner(TownPresence town, Room room)
    {
        if (room.Info.State != 2 || room.ResultsRequested)
            return;

        var living = new SortedSet<byte>();
        for (byte i = 0; i < 8; i++)
        {
            if (room.Members[i] is not null && room.Alive[i] && room.Info.Seats[i].Team <= 2)
                living.Add(room.Info.Mode == 1 ? i : room.Info.Seats[i].Team);
        }

        if (living.Count > 1)
            return;

        room.Winner = byte.MaxValue;
        if (living.Count > 0)
        {
            byte winningGroup = living.Min;
            for (byte i = 0; i < 8; i++)
            {
                if (room.Members[i] is not null &&
                    room.Info.Seats[i].Team <= 2 &&
                    (room.Info.Mode == 1 ? i : room.Info.Seats[i].Team) == winningGroup)
                {
                    room.Winner = i;
                    break;
                }
            }
        }
        RequestResults(town, room);
    }

    public byte Die(GameServices services, TownPresence.Connection? player, ushort killer)
    {
        lock (_mutex)
        {
            Room? room = Find(player);
            if (room is null || room.Info.State != 2 || room.ResultsRequested)
                return 19;

            int seatIdx = Array.IndexOf(room.Members, player);
            if (seatIdx < 0)
                return 19;

            byte seat = (byte)seatIdx;
            if (!room.Alive[seat])
                return 18;
            if (room.Info.Mode == 3 && room.RelayActive[0] != seat && room.RelayActive[1] != seat)
                return 19;

            byte killerSeat = byte.MaxValue;
            if (killer != ushort.MaxValue)
            {
                for (byte i = 0; i < 8; i++)
                {
                    if (room.Members[i] is not null && room.Members[i]!.ActorId == killer)
                        killerSeat = i;
                }

                if (killerSeat == byte.MaxValue ||
                    killerSeat == seat ||
                    !room.Alive[killerSeat] ||
                    (room.Info.Mode != 1 && room.Info.Seats[killerSeat].Team == room.Info.Seats[seat].Team))
                {
                    return 19;
                }
            }

            if (room.Info.Mode == 3 &&
                killerSeat != byte.MaxValue &&
                room.RelayActive[0] != killerSeat &&
                room.RelayActive[1] != killerSeat)
            {
                return 19;
            }

            room.Alive[seat] = false;
            room.Deaths[seat]++;
            if (room.Info.Mode == 3)
                room.RelayTurnAt = ServerSession.TickMs() + 3000UL;
            if (killerSeat != byte.MaxValue)
                room.Kills[killerSeat]++;

            Send(services.Town, room, new WireFrame
            {
                ProtocolId = 46,
                Body = [seat, killerSeat],
            });
            CheckWinner(services.Town, room);
            return 0;
        }
    }

    [OverloadResolutionPriority(1)]
    public byte Report(GameServices services, TownPresence.Connection? player, byte[] body) =>
        body is null ? (byte)19 : Report(services, player, body.AsSpan());

    public byte Report(GameServices services, TownPresence.Connection? player, ReadOnlySpan<byte> body)
    {
        lock (_mutex)
        {
            Room? room = Find(player);
            if (room is null || !room.ResultsRequested || !WorldAndPvpPackets.PvpBodySize(body, 66))
                return 19;
            if (room.ResultsSent)
                return 0;

            int seat = Array.IndexOf(room.Members, player);
            if (seat < 0 || seat >= room.Members.Length || room.Info.Seats[seat].Team > 2)
                return 18;

            if (!services.Town.Snapshot(player, out TownPresenceState current, false) ||
                current.CharacterId != room.TownStates[seat].CharacterId ||
                current.AccountId != room.TownStates[seat].AccountId)
            {
                return 19;
            }

            ulong score = 0;
            for (int i = 0; i < 8; i++)
                score += BinaryHelpers.RdU32(body.Slice(22 + i * 4, 4));

            ulong now = ServerSession.TickMs();
            ulong elapsed = now >= room.Started ? now - room.Started : 0UL;
            if (score > int.MaxValue || BinaryHelpers.RdU32(body.Slice(58, 4)) > elapsed + 10_000UL)
                return 19;

            if (room.Reported[seat])
                return 0;

            room.Scores[seat] = (uint)score;
            room.Reported[seat] = true;

            for (int i = 0; i < 8; i++)
            {
                if (room.Members[i] is not null && room.Info.Seats[i].Team <= 2 && !room.Reported[i])
                    return 0;
            }

            return Settle(services, room) ? (byte)0 : (byte)19;
        }
    }

    private void ResetBattle(TownPresence town, Room room)
    {
        if (room.Winner < 8 && room.Members[room.Winner] is not null)
            room.Info.Host = room.Winner;

        room.Info.State = 1;
        room.Started = 0;
        room.Deadline = 0;
        room.RelayTurnAt = 0;
        room.RelayActive[0] = byte.MaxValue;
        room.RelayActive[1] = byte.MaxValue;
        room.ResultsRequested = false;
        room.ResultsSent = false;

        for (byte i = 0; i < 8; i++)
        {
            room.Info.Seats[i].Ready = false;
            if (room.Members[i] is not null)
                Send(town, room, WorldAndPvpPackets.BuildPvpReady(i, false));
        }

        Publish(town, room, false);

        var members = new List<TownPresence.Connection>(8);
        for (int i = 0; i < room.Members.Length; i++)
        {
            if (room.Members[i] is not null)
                members.Add(room.Members[i]!);
        }
        town.Broadcast(room.Channel, WorldAndPvpPackets.BuildPvpRoomState(room.Info), members);
    }

    public byte EndResult(GameServices services, TownPresence.Connection? player)
    {
        lock (_mutex)
        {
            Room? room = Find(player);
            if (room is null || !room.ResultsSent)
                return 19;

            int seat = Array.IndexOf(room.Members, player);
            if (seat < 0)
                return 19;

            room.Ended[seat] = true;
            for (int i = 0; i < 8; i++)
            {
                if (room.Members[i] is not null && !room.Ended[i])
                    return 0;
            }

            ResetBattle(services.Town, room);
            return 0;
        }
    }

    public void Tick(GameServices services, TownPresence.Connection? player)
    {
        lock (_mutex)
        {
            Room? room = Find(player);
            if (room is null || room.Info.State != 2)
                return;

            ulong now = ServerSession.TickMs();
            if (room.Info.Mode == 3 && !room.ResultsRequested && room.RelayTurnAt != 0 && now >= room.RelayTurnAt)
                AdvanceRelay(services.Town, room);

            if (ServerSession.TickMs() < room.Deadline)
                return;

            if (room.ResultsSent)
            {
                ResetBattle(services.Town, room);
            }
            else if (room.ResultsRequested)
            {
                if (!Settle(services, room))
                    room.Deadline = ServerSession.TickMs() + 5000UL;
            }
        }
    }

    // ---------------- session/pvp_relay.cpp ----------------

    private void AdvanceRelay(TownPresence town, Room room)
    {
        room.RelayTurnAt = 0;
        CheckWinner(town, room);
        if (room.ResultsRequested)
            return;

        var body = new ByteBuffer(5);
        body.U8(2);
        for (byte team = 1; team <= 2; team++)
        {
            ref byte active = ref room.RelayActive[team - 1];
            byte next = byte.MaxValue;
            if (active == byte.MaxValue || room.Members[active] is null || !room.Alive[active])
            {
                for (byte i = 0; i < 8; i++)
                {
                    if (room.Members[i] is not null && room.Alive[i] && room.Info.Seats[i].Team == team)
                    {
                        next = i;
                        break;
                    }
                }
                active = next;
            }
            body.U8(next);
            body.U8(0);
        }

        Send(town, room, new WireFrame
        {
            ProtocolId = 124,
            Body = body.Raw(),
        });
    }

    // ---------------- session/pvp_settlement.cpp ----------------

    private static int ConvertedGrade(byte grade) =>
        grade > 20 ? 20 : grade > 9 ? grade - 9 : 0;

    private static float Expectation(byte left, byte right, int contextGrade = -1)
    {
        int a = ConvertedGrade(left);
        int b = ConvertedGrade(right);
        if (((a == 1 && b == 0) || (a == 0 && b == 1)) && (contextGrade < 0 || contextGrade > 9))
            return (float)(((int)left - right) * 0.024 + 0.5);
        if (a == b)
            return 0.5f;
        if (a == 0)
            return 0.0f;
        if (b == 0)
            return 1.0f;
        return (float)((a - b) * 0.024 + 0.5);
    }

    private bool Settle(GameServices services, Room room)
    {
        if (room.ResultsSent)
            return true;
        if (!room.ResultsRequested || services.Pvf is null)
            return false;

        PvpProgressRules rules = PvpProgressRules.ReadPvpProgress(services.Pvf);
        if (rules.Thresholds.Count < 2)
            return false;

        var characters = new CharacterRecord[8];
        for (int idx = 0; idx < 8; idx++)
            characters[idx] = new CharacterRecord();

        var ranking = new List<byte>(8);
        var teams = new List<byte>[8];
        for (int idx = 0; idx < 8; idx++)
            teams[idx] = [];

        for (byte i = 0; i < 8; i++)
        {
            if (room.Members[i] is not null)
            {
                TownPresenceState owner = room.TownStates[i];
                if (!services.Characters.Get(owner.AccountId, owner.Slot, characters[i]) ||
                    characters[i].CharacterId != owner.CharacterId)
                {
                    return false;
                }

                if (room.Info.Seats[i].Team <= 2)
                {
                    ranking.Add(i);
                    teams[room.Info.Mode == 1 ? i : room.Info.Seats[i].Team].Add(i);
                }
            }
        }

        // OrderByDescending 保证稳定排序，完全对齐 C++ std::stable_sort
        ranking = ranking.OrderByDescending(seat => room.Scores[seat]).ToList();

        byte winnerTeam = room.Winner < 8
            ? (room.Info.Mode == 1 ? room.Winner : room.Info.Seats[room.Winner].Team)
            : byte.MaxValue;

        byte category = services.Channels.ChannelType(room.Channel);
        bool freeChannel = category <= 16 && ((1u << category) & 0x166A0u) != 0;
        bool awardsPoints = category <= 15 && ((1u << category) & 0x8110u) != 0;

        Span<int> deltas = stackalloc int[8];
        var updates = new List<PvpSettlement>(8);

        float Accumulate(byte winner, byte loser)
        {
            float a = 0f;
            float b = 0f;
            for (byte slot = 0; slot < 8; slot++)
            {
                bool inWinner = teams[winner].Contains(slot);
                bool inLoser = teams[loser].Contains(slot);
                int contextGrade = inWinner ? characters[slot].PvpGrade : -1;
                if (inWinner)
                {
                    foreach (byte opponent in teams[loser])
                        a += Expectation(characters[slot].PvpGrade, characters[opponent].PvpGrade, contextGrade);
                }
                if (inLoser)
                {
                    foreach (byte opponent in teams[winner])
                        b += Expectation(characters[slot].PvpGrade, characters[opponent].PvpGrade, contextGrade);
                }
            }

            if (teams[winner].Count > teams[loser].Count)
            {
                for (int missing = teams[loser].Count; missing < teams[winner].Count; missing++)
                {
                    foreach (byte playerSlot in teams[winner])
                        a += Expectation(characters[playerSlot].PvpGrade, 0);
                }
            }

            if (a + b <= 0f)
                return 0f;

            return (float)(teams[winner].Count + teams[loser].Count) * b / (a + b);
        }

        foreach (byte i in ranking)
        {
            if (room.Info.Seats[i].Team > 2)
                continue;

            byte team = room.Info.Mode == 1 ? i : room.Info.Seats[i].Team;
            bool won = winnerTeam == team;
            CharacterRecord current = characters[i];
            float score = 0f;

            if (!freeChannel && winnerTeam < 8)
            {
                if (won)
                {
                    for (byte other = 0; other < 8; other++)
                    {
                        if (other != team && teams[other].Count > 0)
                            score += Accumulate(team, other);
                    }
                    score /= teams[team].Count;
                }
                else
                {
                    score = -Accumulate(winnerTeam, team) / teams[team].Count;
                }
            }

            // A66 PvP_Room::update_pvp_point 仅在段位 > 10 时启用对方有段位校验
            if (room.Info.Mode != 1 && won && current.PvpGrade > 10)
            {
                byte otherTeam = team == 1 ? (byte)2 : (byte)1;
                bool opponentHasDan = false;
                foreach (byte opponent in teams[otherTeam])
                {
                    if (characters[opponent].PvpGrade > 9)
                    {
                        opponentHasDan = true;
                        break;
                    }
                }
                if (!opponentHasDan)
                    score = 0f;
            }

            int delta = (int)(score * 1000.0f);
            if (delta < 0)
                delta = current.PvpGrade <= 9 ? 0 : (int)(delta * 0.9f);

            long experience = Math.Clamp((long)current.PvpExperience + delta, 0L, int.MaxValue);
            if (current.PvpGrade >= 10 && current.PvpGrade <= 15 && experience < rules.Lower(current.PvpGrade))
                experience = (long)rules.Lower(current.PvpGrade) + 1L;
            delta = (int)(experience - current.PvpExperience);

            // id=42「禁止街头争霸活动」自定义模拟：决斗场胜利时的决斗经验 +参数%。
            if (won && delta > 0 && services.ActiveEventEffects(out EventEffects pvpExpEvents) && pvpExpEvents.PvpExpPercent > 0)
            {
                long bonused = experience + (long)delta * pvpExpEvents.PvpExpPercent / 100;
                long clamped = Math.Clamp(bonused, 0L, int.MaxValue);
                if (current.PvpGrade >= 10 && current.PvpGrade <= 15 && clamped < rules.Lower(current.PvpGrade))
                    clamped = (long)rules.Lower(current.PvpGrade) + 1L;
                experience = clamped;
                delta = (int)(experience - current.PvpExperience);
            }

            uint points = 0;
            if (awardsPoints && winnerTeam < 8)
            {
                int rank = ranking.IndexOf(i);
                if (room.Info.Mode == 1)
                {
                    points = won
                        ? (uint)(ranking.Count + 2)
                        : (rank != 0 ? (uint)((ranking.Count + 1) >> rank) : 1u);
                }
                else
                {
                    uint ownRank = 0;
                    for (int j = 0; j < rank; j++)
                    {
                        if (room.Info.Seats[ranking[j]].Team == team)
                            ownRank++;
                    }
                    points = won ? (uint)(ranking.Count / 2 + (ownRank != 0 ? 1 : 3)) : 1u;
                }
            }

            // id=8 / 32 自定义模拟：决斗场胜利额外固定胜点；id=30「势力战」自定义模拟：胜利胜点 +参数%。
            if (won && points != 0 && services.ActiveEventEffects(out EventEffects pvpPointEvents))
            {
                uint boosted = points;
                if (pvpPointEvents.PvpWinPointsFlat > 0)
                    boosted += pvpPointEvents.PvpWinPointsFlat;
                if (pvpPointEvents.PvpWinPointsPercent > 0)
                    boosted = (uint)((ulong)boosted * (ulong)(100 + pvpPointEvents.PvpWinPointsPercent) / 100UL);
                points = boosted;
            }

            DnfLog.Info(
                "server",
                $"Citris pvp settlement character={current.CharacterId} mode={room.Info.Mode} channelType={category} " +
                $"grade={current.PvpGrade} won={(won ? 1u : 0u)} expDelta={delta} points={points}");

            updates.Add(new PvpSettlement
            {
                AccountId = room.TownStates[i].AccountId,
                CharacterId = current.CharacterId,
                ExpectedExperience = current.PvpExperience,
                ExpectedGrade = current.PvpGrade,
                Grade = rules.Grade((uint)experience),
                ExperienceDelta = delta,
                VictoryPoints = points,
                Outcome = winnerTeam == byte.MaxValue ? (byte)0 : won ? (byte)1 : (byte)2,
            });
            deltas[i] = delta;
        }

        if (updates.Count > 0 && !services.Characters.CommitPvpResults(updates))
            return false;

        room.ResultsSent = true;
        room.Deadline = ServerSession.TickMs() + 30_000UL;

        foreach (PvpSettlement update in updates)
        {
            for (int c = 0; c < characters.Length; c++)
            {
                CharacterRecord current = characters[c];
                if (current.CharacterId == update.CharacterId)
                {
                    current.PvpExperience = (uint)((long)current.PvpExperience + update.ExperienceDelta);
                    current.PvpGrade = update.Grade;
                    current.WinPoints += update.VictoryPoints;
                    if (update.Outcome == 1) current.PvpWins++;
                    else if (update.Outcome == 2) current.PvpLosses++;
                    else if (update.Outcome == 0) current.PvpDraws++;
                }
            }
        }

        TownPresence town = services.Town;
        for (byte i = 0; i < 8; i++)
        {
            TownPresence.Connection? member = room.Members[i];
            if (member is null)
                continue;

            CharacterRecord current = characters[i];
            town.Send(member, WorldAndPvpPackets.BuildPvpRecord(current, rules));

            var body = new ByteBuffer(256);
            body.U8(room.Winner);
            body.U32(current.WinPoints);
            body.U8(current.PvpGrade);
            body.I32(deltas[i]);
            body.U8((byte)ranking.Count);

            foreach (byte j in ranking)
            {
                CharacterRecord peer = characters[j];
                body.U16(room.Members[j]!.ActorId);
                body.U32(room.Scores[j]);
                body.U8(peer.PvpGrade);
                body.U32(peer.PvpExperience);
                body.U32(rules.Lower(peer.PvpGrade));
                body.U32(rules.Upper(peer.PvpGrade));
                body.U32(room.Kills[j]);
                body.U32(room.Deaths[j]);
            }

            body.U16(ranking.Count == 0 ? (ushort)0 : room.Members[ranking[0]]!.ActorId);
            body.U16(ushort.MaxValue);
            body.U32(0);
            body.U8(room.Winner == byte.MaxValue ? (byte)1 : (byte)0);

            town.Send(member, new WireFrame
            {
                ProtocolId = 47,
                Body = body.Raw(),
            });

            byte[] identity = WorldAndPvpPackets.BuildCurrentCharacterInfo(
                current,
                member.ActorId,
                services.Characters.ListItems(current.CharacterId),
                services.ChannelServerGroup);

            room.TownStates[i].Identity = identity;
            town.Refresh(member, identity);
            Send(town, room, new WireFrame
            {
                ProtocolId = 2,
                Body = [.. identity],
            });
        }

        return true;
    }
}
