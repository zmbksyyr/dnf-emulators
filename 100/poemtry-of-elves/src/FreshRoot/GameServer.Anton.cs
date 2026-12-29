using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FreshRoot;

// Anton raid handlers (C2S 650-662, S2C noti 569-588) + the raid hooks into
// the generic dungeon flow (op15/op16 entry, op37 load, op46 clear,
// op42/72/132 return to town). Behavior mirrors S100's AntonProtocolHandler
// and AntonSessionHandler (serve100-decompile, protocol-behavior reference
// only), re-implemented in FreshRoot style. Single-player first: the raid
// object lives on the session (like OculusRun/EvildomRun); the shared
// cross-party raid is a later step. All times are Unix seconds.
public sealed partial class GameServer
{
    private static long AntonNow() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    // GBK/U32 string reader for raid packets (the game's raid-packet reader;
    // NOT Wire.ReadStr, which is U16 + UTF-8).
    private static string ReadAntonStr(byte[] b, ref int off)
    {
        uint len = Wire.ReadU32(b, ref off);
        if (len > b.Length - off) throw new InvalidDataException("Anton string overrun");
        string s = Encoding.GetEncoding(54936).GetString(b, off, (int)len);
        off += (int)len;
        return s;
    }

    private bool IsAntonChannel(GameSession s)
        => _table?.Endpoints.Any(e => e.Port == s.GamePort && e.Def.Type == 23 && (e.Def.Group == 112 || e.Def.Group == 10 && e.Def.Id == 1)) == true;

    private bool IsModernRaidChannel(GameSession s)
        => IsSpecialChannel(s, 115) || IsSpecialChannel(s, 114) || IsSpecialChannel(s, 113) || IsSpecialChannel(s, 109);

    private bool IsAnyRaidChannel(GameSession s)
        => IsAntonChannel(s) || IsModernRaidChannel(s);

    private string DefaultRaidTitle(GameSession s) =>
        IsSpecialChannel(s, 115) ? "超时空漩涡攻坚队" :
        IsSpecialChannel(s, 114) ? "普雷·伊希斯攻坚队" :
        IsSpecialChannel(s, 113) ? "希洛克攻坚队" :
        IsSpecialChannel(s, 109) ? "混沌之奥兹玛攻坚队" : "安徒恩攻坚队";

    private (AntonRaid, CharRow, byte)[] ChannelRaidsFor(GameSession s)
        => _online.Values
            .Where(o => o.GamePort == s.GamePort && o.Anton != null && o.Selected != null && o.Anton.CharacterId==o.Selected.Id)
            .Select(o => (o.Anton!, o.Selected!, checked((byte)RaidSessions(o).Length)))
            .ToArray();


    private AntonPackets.Seat[] RaidRoster(GameSession s)
    {
        var sessions = RaidSessions(s);
        // Party IDs are global. The client uses raid-local numbers and the
        // party's join order, including the first seat after a leader leaves.
        var squads = sessions.GroupBy(p => p.PartyId)
            .OrderByDescending(g => g.Any(p => p.Selected.Id == s.Anton.CharacterId))
            .ThenBy(g => g.Key);
        var seats = new List<AntonPackets.Seat>(sessions.Length);
        var numbers = s.Anton.SquadNumbers;
        lock (numbers)
        {
            var frozen = RaidIdentity(ModernRun(s)).Link;
            foreach (var id in numbers.Keys.Where(id => !sessions.Any(p => p.PartyId == id) &&
                        frozen?.Seats.ContainsValue(id) != true).ToArray())
                numbers.Remove(id);
            foreach (var group in squads)
            {
                if (group.Key != 0 && !numbers.ContainsKey(group.Key))
                    numbers[group.Key] = Enumerable.Range(1,8).Select(i => (byte)i).First(n => !numbers.ContainsValue(n));
                var order = _parties.Members(group.Key).Select(m => m.Item2).ToList();
                byte position = 0;
                foreach (var p in group.OrderBy(p => order.IndexOf((uint)p.Selected.Id)))
                    seats.Add(new(p.Selected, numbers.GetValueOrDefault(group.Key), position++));
            }
        }
        return seats.ToArray();
    }

    private async Task MoveRaidSeatAsync(Stream stream, GameSession s, byte[] body)
    {
        if (body.Length != 12) throw new InvalidDataException("raid seat length");
        uint action = BitConverter.ToUInt32(body,0), actor = BitConverter.ToUInt32(body,4), dest = BitConverter.ToUInt32(body,8);
        _log.Write($"DIAG raid-seat661 action={action} actor={actor} dest={dest}");
        await _partyGate.WaitAsync();
        try
        {
            var raid = s.Anton;
            if (raid == null || raid.State != AntonState.Recruiting || raid.CharacterId != s.Selected.Id ||
                s.Phase != "Town" || !IsModernRaidChannel(s)) throw new InvalidOperationException("raid seat permission");
            bool prey = raid.RaidType == 3;
            if (action != (prey ? 2u : 0u) || (prey ? dest != 0 && (dest/10 is <1 or >3 || dest%10 is <1 or >4) : dest > 8))
                throw new InvalidDataException("raid seat destination");
            byte number = (byte)(prey ? dest/10 : dest);
            var peers = RaidSessions(s);
            var target = peers.SingleOrDefault(p => (ushort)p.Selected.Id == actor);
            if (target == null) throw new InvalidOperationException("raid seat identity");
            var roster = RaidRoster(s);
            uint old = target.PartyId;
            if (roster.Single(m => m.Row.Id == target.Selected.Id).Squad != number)
            {
                var numbers = raid.SquadNumbers;
                uint next;
                lock (numbers) next = numbers.FirstOrDefault(kv => kv.Value == number).Key;
                if (next != 0 && _parties.Members(next).Count >= 4) throw new InvalidOperationException("raid squad full");
                if (old != 0) _parties.Leave(old,target.Account);
                target.PartyId = number == 0 ? 0 : _parties.Join(next,target.Account,(uint)target.Selected.Id).PartyId;
                lock (numbers)
                {
                    if (old != 0 && _parties.Members(old).Count == 0) numbers.Remove(old);
                    if (number != 0) numbers[target.PartyId] = number;
                }
                if (old != 0) await SendToSessionAsync(target,0,9,NativePartyRemoval(target,old),"raid-seat-remove9");
                foreach (var p in peers.Where(p => p.PartyId != 0 && (p.PartyId == old || p.PartyId == target.PartyId)))
                {
                    await SendToSessionAsync(p,0,9,NativePartyInfo(p),"raid-seat-update9");
                    await SendPartyHostAsync(p,_parties.Members(p.PartyId));
                }
            }
            await SendAsync(stream,s,1,661,Packets.Ack(),"raid-seat661");
            foreach (var p in peers) await AntonProjectAsync(p.Stream,p,create:true);
        }
        finally { _partyGate.Release(); }
    }
    private async Task SendRaidInfoAsync(Stream stream,GameSession s,byte[] body)
    {
        s.ViewedRaid=null;
        byte kind=body.Length>0?body[0]:(byte)3;
        uint id=body.Length==5?BitConverter.ToUInt32(body,1):0;
        var payload=new List<byte>{kind};
        Wire.PutU32(payload,id);
        // The directory is channel-local. A detail request can precede raid start.
        var leader=body.Length==5 && kind<=2 && id!=0 && CurrentPlayer(s) && IsAnyRaidChannel(s)
            ? _online.Values.FirstOrDefault(p=>p.GamePort==s.GamePort && p.Anton?.Id==id &&
                p.Selected?.Id==p.Anton.CharacterId && CurrentPlayer(p)) : null;
        var raid=leader?.Anton;
        var row=leader?.Selected;
        var members=raid!=null?DisplayRoster(leader):Array.Empty<AntonPackets.Seat>();
        if(raid==null || raid.Id!=id || row==null || members.Length is 0 or >255 ||
           !members.Any(m => m.Row.Id == raid.CharacterId)){
            await SendAsync(stream,s,1,1353,[..Packets.Fail(21),..payload],$"raid-info-missing1353 raid={id} kind={kind}");
            return;
        }
        if(s.Anton==null && IsModernRaidChannel(s))s.ViewedRaid=raid;
        AntonPackets.AppendInfo(payload,raid,row,kind,members);
        await SendAsync(stream,s,1,1353,Packets.Ack(payload.ToArray()),
            $"raid-info1353 raid={id} kind={kind} leader={row.Id} members={members.Length}");
    }

    private async Task SyncRecruitingRaidPartyAsync(GameSession leader) {
        if(leader.Anton==null||leader.Anton.State!=AntonState.Recruiting||!IsModernRaidChannel(leader))return;
        var members=leader.PartyId==0?new[]{leader}:SpecialMembers(leader);
        foreach(var peer in members)peer.Anton=leader.Anton;
        foreach(var peer in members){
            await AntonProjectAsync(peer.Stream,peer,create:true);
            await SendRaidSelectionAsync(peer);
        }
    }

    private static void AntonRequire(GameSession s)
    {
        if (s.Selected == null || s.Anton == null)
            throw new InvalidOperationException("No Anton raid");
    }

    // Lazy tick: FreshRoot has no 1s background clock, so the raid clock is
    // evaluated on every Anton interaction. Sends the full project when the
    // raid changed, plus noti 575 when a phase-0 reset kicks the player out
    // of a dungeon mid-run.
    private async Task AntonTickAsync(Stream stream, GameSession s)
    {
        AntonRaid raid = s.Anton;
        if (raid == null) return;
        AntonVisit visitBefore = raid.Visit;
        if (!raid.Tick(AntonNow())) return;
        if (visitBefore != null && raid.Visit == null)
            await EndAntonMarkAsync(stream,s,visitBefore);
        _log.Write($"DIAG anton-tick char={s.Selected?.Id} state={raid.State} phase={raid.Phase} visit={(visitBefore == null ? 0 : visitBefore.Dungeon)}");
        await AntonProjectAsync(stream, s);
        if (visitBefore != null && raid.Visit == null && raid.State == AntonState.Fighting && s.Phase == "Dungeon")
        {
            var msg = new List<byte> { 0 };
            AntonPackets.PutStr(msg, "攻坚状态已变化，请返回等待区域。");
            await SendAsync(stream, s, 0, 575, msg.ToArray(), "anton-reset575");
        }
    }

    // ProjectAnton send order (S100): 578 Modify -> 574 State -> 570 Symbols
    // -> 572 Dungeons -> 585 Cost -> (Preparing/Fighting/Intermission)
    // 583 Timer(0,0,Deadline) + 584 Remain + per-timer 583 (kind != 4)
    // -> (Reward) 588 Result + 587 Reward x3.
    private async Task AntonProjectAsync(Stream stream, GameSession s, bool create = false)
    {
        AntonRaid raid = s.Anton;
        if (raid == null || s.Selected == null) return;
        long now = AntonNow();
        await SendAsync(stream, s, 0, 578, AntonPackets.Modify(raid, _online.TryGetValue(raid.CharacterId,out var raidLeader)?raidLeader.Selected:s.Selected, create ? 0 : 2, DisplayRoster(s)), "anton-modify578");
        if(create && IsModernRaidChannel(s))
            await BindRaidRosterAsync(s,DisplayRoster(s));
        await SendAsync(stream, s, 0, 574, AntonPackets.State(raid), "anton-state574");
        if(IsModernRaidChannel(s)){
            await SendAsync(stream,s,0,585,ModernRaidEntryCosts(s),"raid-entry-costs585");
            await SendRaidClockAsync(s,DateTimeOffset.UtcNow);
            return; // Modern raids own their timers and dungeon state; no Anton placeholders.
        }

        await SendAsync(stream, s, 0, 570, AntonPackets.Symbols(raid), "anton-symbols570");
        await SendAsync(stream, s, 0, 572, AntonPackets.Dungeons(raid), "anton-dungeons572");
        await SendAsync(stream, s, 0, 585, AntonPackets.EntryCost(s.Selected.Id, raid.TicketConsumed, CharStore.GetAntonTicketCount(s.Selected)), "anton-cost585");
        if (raid.State is AntonState.Preparing or AntonState.Fighting or AntonState.Intermission)
        {
            await SendAsync(stream, s, 0, 583, AntonPackets.Timer(new AntonTimer(0, 0, raid.Deadline, ""), now), "anton-timer583");
            await SendAsync(stream, s, 0, 584, AntonPackets.Remaining(0, (int)Math.Max(0, raid.Deadline - now)), "anton-remain584");
            foreach (AntonTimer t in raid.Timers.Where(t => t.Kind != 4))
                await SendAsync(stream, s, 0, 583, AntonPackets.Timer(t, now), "anton-timer583");
        }
        if (raid.State == AntonState.Reward)
            await AntonProjectRewardsAsync(stream, s);
    }

    // Reward block only: 588 Result, then 587 for types 0 and 1 (granted
    // loot, or empty before the card is picked), then 587 for type 3 with
    // card 1 once the squad item was auto-granted.
    private async Task AntonProjectRewardsAsync(Stream stream, GameSession s)
    {
        AntonRaid raid = s.Anton;
        if (raid == null || s.Selected == null || raid.State != AntonState.Reward || !raid.MovieAcknowledged) return;
        await SendAsync(stream, s, 0, 588, AntonPackets.Result(raid), "anton-result588");
        foreach (int type in new[] { 0, 1 })
            await SendAsync(stream, s, 0, 587, AntonPackets.Reward(raid, type, s.Selected), "anton-reward587");
        if (raid.Rewards.ContainsKey(3))
            await SendAsync(stream, s, 0, 587, AntonPackets.Reward(raid, 3, s.Selected), "anton-reward587");
    }

    private async Task AntonFailAsync(Stream stream, GameSession s, ushort op, int code, string why)
    {
        _log.Write($"DIAG anton-reject char={s.Selected?.Id} op={op} code={code} {why}");
        await SendAsync(stream, s, 1, op, Packets.Fail((byte)code), $"anton-reject{op}");
    }

    private async Task HandleAntonOpAsync(Stream stream, GameSession s, ushort op, byte[] body)
    {
        if (s.Selected == null || s.Account == null) return;
        if (!IsAnyRaidChannel(s))
        {
            await AntonFailAsync(stream, s, op, 20, "not-raid-channel");
            return;
        }
        if(!IsModernRaidChannel(s))await AntonTickAsync(stream, s);
        long now = AntonNow();
        try
        {
            if((op==651 || op==652) && IsModernRaidChannel(s)){
                await HandleSiroccoDrawAsync(s,op,body,DateTimeOffset.UtcNow);
                return;
            }
            switch (op)
            {
                case 650: // RAID_ENTRY_COST_INFO: 1B stage<=1
                    if (body.Length < 1 || body[0] > 1) throw new InvalidDataException("Anton entry cost stage");
                    // The search UI requests materials before joining the selected raid.
                    if(s.Anton==null && s.ViewedRaid is {} viewed && CurrentPlayer(s) && IsModernRaidChannel(s) &&
                       _online.TryGetValue(viewed.CharacterId,out var owner) && owner.Anton==viewed &&
                       CurrentPlayer(owner) && owner.GamePort==s.GamePort && viewed.State==AntonState.Recruiting){
                        await SendAsync(stream,s,1,650,Packets.Ack(),"raid-preview650");
                        await SendAsync(stream,s,0,585,ModernRaidEntryCosts(owner),"raid-preview-costs585");
                        break;
                    }
                    AntonRequire(s);
                    await SendAsync(stream, s, 1, 650, Packets.Ack(), "anton-ack650");
                    if (IsModernRaidChannel(s))
                        await SendAsync(stream,s,0,585,ModernRaidEntryCosts(s),"raid-entry-costs585");
                    else
                        await AntonProjectAsync(stream, s, create: true);
                    break;
                case 651: // RAID_MOVIE_SKIP: 1B stage<=1
                    if (body.Length < 1 || body[0] > 1) throw new InvalidDataException("Anton movie stage");
                    AntonRequire(s);
                    s.Anton.MovieDone();
                    await SendAsync(stream, s, 1, 651, Packets.Ack(), "anton-ack651");
                    await AntonProjectRewardsAsync(stream, s);
                    break;
                case 652: // SELECT_RAID_REWARD_CARD: 2B type<=1, card<=3
                    if (body.Length < 2 || body[0] > 1 || body[1] > 3) throw new InvalidDataException("Anton card");
                    await AntonSelectCardAsync(stream, s, body[0], body[1], now);
                    await SendAsync(stream, s, 1, 652, Packets.Ack(), "anton-ack652");
                    await AntonProjectRewardsAsync(stream, s);
                    if (s.Anton != null && s.Anton.RewardsComplete)
                        await SendAsync(stream, s, 0, 31, new byte[] { 1 }, "anton-enable-clear31");
                    break;
                case 653: // RAID_DO_BEHAVIOR: U32+U16 (echoed as noti 569)
                    if (body.Length < 6) throw new InvalidDataException("Anton behavior");
                    if (s.Phase != "Dungeon" || s.AntonVisitToken == Guid.Empty || s.Anton == null || s.Anton.Visit == null || s.Anton.Visit.Token != s.AntonVisitToken)
                        throw new InvalidOperationException("Raid behavior outside owned dungeon");
                    await SendAsync(stream, s, 1, 653, Packets.Ack(), "anton-ack653");
                    await SendAsync(stream, s, 0, 569, body, "anton-behavior569");
                    break;
                case 654: // RAID_SET_SYMBOL: U32=110, U32 operand<=10000, U8 operation<=2
                    if (body.Length < 9) throw new InvalidDataException("Anton symbol");
                    if (BitConverter.ToUInt32(body, 0) != 110) throw new InvalidDataException("Anton symbol key");
                    if (s.Phase != "Dungeon" || s.AntonVisitToken == Guid.Empty || s.Anton == null || s.Anton.Visit == null || s.Anton.Visit.Token != s.AntonVisitToken)
                        throw new InvalidOperationException("Stale raid script event");
                    s.Anton.ChangeBarrier((int)BitConverter.ToUInt32(body, 4), body[8], now);
                    await SendAsync(stream, s, 1, 654, Packets.Ack(), "anton-ack654");
                    await SendAsync(stream, s, 0, 570, AntonPackets.Symbols(s.Anton), "anton-symbols570");
                    break;
                case 655: // RAID_MESSAGE: U8+text(<=255)+U8 (noti 575 = body minus last byte)
                    if (body.Length < 2) throw new InvalidDataException("Anton message");
                    if (s.Phase != "Dungeon" || s.AntonVisitToken == Guid.Empty)
                        throw new InvalidOperationException("Raid message outside dungeon");
                    await SendAsync(stream, s, 1, 655, Packets.Ack(), "anton-ack655");
                    await SendAsync(stream, s, 0, 575, body.Take(body.Length - 1).ToArray(), "anton-message575");
                    break;
                case 656: // CREATE_RAID: U8(raidType)+U32 len+title+4B
                    if (s.Phase != "Town") throw new InvalidOperationException("Create raid outside town");
                    {
                        int off = 0;
                        if (body.Length < 5) throw new InvalidDataException("Anton create");
                        byte raidType = body[off++];
                        if(s.Anton!=null&&(s.Anton.CharacterId!=s.Selected.Id||s.Anton.State!=AntonState.Recruiting))throw new InvalidOperationException("Already in an active raid");
                        string title = ReadAntonStr(body, ref off);
                        if (string.IsNullOrWhiteSpace(title)) title = DefaultRaidTitle(s);
                        var channel = ChannelOp1For(s);
                        var raid = s.Anton ?? new AntonRaid
                        {
                            Id = AntonPackets.DirectoryId(channel[7], channel[9], s.Selected.Id),
                            RaidType = raidType,
                            CharacterId = s.Selected.Id,
                            Title = title,
                            ReturnTown = (int)s.Town,
                            ReturnArea = (int)s.Area,
                            ReturnX = s.X,
                            ReturnY = s.Y,
                        };
                        if(IsModernRaidChannel(s) && body.Length-off==4){
                            raid.InviteMode=body[off];
                            raid.HardMode=body[off+1];
                            raid.ModeOption=body[off+2];
                            raid.RoleMask=body[off+3];
                            _log.Write($"DIAG raid-options type={raidType} flags={Convert.ToHexString(body,off,4)}");
                            if(raid.InviteMode>1||raid.HardMode>1||raid.ModeOption!=0||(raid.InviteMode==1&&raid.HardMode==1))
                                throw new InvalidDataException("Invalid raid mode options");
                            bool guideChannel=LoginChannelType(s) is 68 or 78;
                            bool sirocco=IsSpecialChannel(s,113);
                            bool ozma=IsSpecialChannel(s,109);
                            if(guideChannel&&raid.InviteMode!=1)throw new InvalidDataException("Guide channel requires guide mode");
                            if(ozma&&!guideChannel&&raid.InviteMode!=0)throw new InvalidDataException("Ozma guide requires guide channel");
                            if(!sirocco&&raid.HardMode!=0)throw new InvalidDataException("Hard mode is not supported for this raid");
                            s.SpecialPartyMode=(ushort)(raid.InviteMode==1?2:0);
                            _log.Write($"DIAG raid-mode char={s.Selected?.Id} channelType={LoginChannelType(s)} invite={raid.InviteMode} hard={raid.HardMode} subtype={raid.ModeOption} partyMode={s.SpecialPartyMode}");
                        }
                        s.Anton = raid;
                        s.RaidWaiting=false;
                        s.AntonVisitToken = Guid.Empty;
                        _log.Write($"DIAG raid-create char={s.Selected.Id} port={s.GamePort} raidType={raidType} raid={raid.Id} title={title}");
                        var ack = new List<byte>();
                        Wire.PutU32(ack, raid.Id);
                        // ACK656 opens the raid UI immediately. Populate its directory and roster first.
                        var dir = AntonPackets.Directory(ChannelRaidsFor(s));
                        foreach (var peer in _online.Values.Where(o => o.GamePort == s.GamePort && o.Stream != null))
                            await SendToSessionAsync(peer, 0, 577, dir, "raid-list577");
                        if(IsModernRaidChannel(s) && s.PartyId==0){
                            await _partyGate.WaitAsync();
                            try{
                                if(s.PartyId==0 && s.Anton==raid && CurrentPlayer(s))
                                    s.PartyId=_parties.Join(0,s.Account,(uint)s.Selected.Id).PartyId;
                            }finally{_partyGate.Release();}
                            if(s.PartyId!=0)
                                await SendAsync(stream,s,0,9,NativePartyInfo(s),"raid-leader-squad9");
                        }
                        if(IsAntonChannel(s))
                            await SendAsync(stream,s,0,578,AntonPackets.Modify(raid,s.Selected,0,DisplayRoster(s)),"anton-create578");
                        else
                            await SyncRecruitingRaidPartyAsync(s);
                        await SendAsync(stream, s, 1, 656, Packets.Ack(ack.ToArray()), "anton-ack656");
                        // The leader is no longer in the waiting pool after creation.
                        if (IsModernRaidChannel(s))
                        {
                            var waiting = RaidWaitingPacket(s);
                            foreach (var peer in _online.Values.Where(p => p.GamePort == s.GamePort && p.Stream != null && p.Phase == "Town"))
                                await SendToSessionAsync(peer,0,579,waiting,"raid-created-waiting579");
                        }
                    }
                    break;
                case 657: // LEAVE_RAID: U16 charId
                    if (body.Length < 2 || BitConverter.ToUInt16(body, 0) != s.Selected.Id)
                        throw new InvalidOperationException("Cannot leave another raid member");
                    if (s.Phase != "Town") throw new InvalidOperationException("Leave raid from waiting town");
                    {
                        await LeaveRecruitingRaidAsync(s);
                        await SendAsync(stream, s, 1, 657, Packets.Ack(), "anton-ack657");
                    }
                    break;
                case 658: // START_RAID: empty
                    if (s.Phase != "Town") throw new InvalidOperationException("Start raid from waiting town");
                    if (IsModernRaidChannel(s))
                    {
                        AntonRequire(s);
                        if(s.Sirocco is {InBreak:true} pursuit && IsSpecialChannel(s,113)){
                            var now2=DateTimeOffset.UtcNow;
                            if(s.Anton.CharacterId!=s.Selected.Id || body.Length!=0 || !pursuit.Resume(now2)){
                                await AntonFailAsync(stream,s,658,20,"only leader can resume");
                                return;
                            }
                            await SendAsync(stream,s,1,658,Packets.Ack(),"sirocco-resume658");
                            await RefreshRaidClocksAsync(s,now2);
                            return;
                        }
                        if(ModernRun(s)!=null || s.Anton.State!=AntonState.Recruiting){
                            await AntonFailAsync(stream,s,658,20,"raid already started");
                            return;
                        }
                        bool started = IsSpecialChannel(s,113) ? await StartSiroccoRaidAsync(stream,s,body,658)
                            : IsSpecialChannel(s,109) ? await StartOzmaRaidAsync(stream,s,body,658)
                            : IsSpecialChannel(s,114) ? await StartPreyRaidAsync(stream,s,body,658)
                            : await StartCosmoFiendWarAsync(stream,s,body,658);
                        if(!started)await AntonFailAsync(stream,s,658,20,"missing raid entry ticket");
                        else if(s.Sirocco!=null||s.Ozma!=null||s.Prey!=null||s.CosmoFiend!=null){
                            s.Anton.State=AntonState.Fighting;
                            var roster=DisplayRoster(s);
                            var costs=ModernRaidEntryCosts(s);
                            foreach(var peer in RaidSessions(s)){
                                await SendToSessionAsync(peer,0,578,AntonPackets.Modify(s.Anton,s.Selected,0,roster),"raid-start-roster578");
                                await BindRaidRosterAsync(peer,roster);
                                await SendToSessionAsync(peer,0,585,costs,"raid-start-costs585");
                                await SendRaidClockAsync(peer,DateTimeOffset.UtcNow);
                            }
                        }

                        return;
                    }
                    else
                    {
                        await AntonPrepareAsync(stream, s, now);
                    }
                    await SendAsync(stream, s, 1, 658, Packets.Ack(), "anton-ack658");
                    await AntonProjectAsync(stream, s);
                    await SendAsync(stream, s, 0, 581, Array.Empty<byte>(), "anton-prepare581");
                    break;
                case 659: // waiting toggle and client raid type
                    byte channelType = IsSpecialChannel(s,115) ? (byte)2 : IsSpecialChannel(s,114) ? (byte)3 :
                        IsSpecialChannel(s,113) ? (byte)6 : IsSpecialChannel(s,109) ? (byte)7 : (byte)0;
                    if (body.Length != 2 || body[0] > 1 || (body[1] != 0 && body[1] != channelType))
                        throw new InvalidDataException("Raid waiting channel");
                    await SendAsync(stream, s, 1, 659, Packets.Ack(), "anton-ack659");
                    await SendAsync(stream, s, 0, 577, AntonPackets.Directory(ChannelRaidsFor(s)), "anton-list577");
                    // C659 carries the current button state. Zero requests entry.
                    s.RaidWaiting=body[0]==0 && s.Anton==null && s.Phase=="Town";
                    _log.Write($"DIAG raid-standby char={s.Selected.Id} button={body[0]} type={body[1]} phase={s.Phase} waiting={s.RaidWaiting}");
                    foreach(var peer in _online.Values.Where(p=>p.GamePort==s.GamePort&&p.Stream!=null))
                        await SendToSessionAsync(peer,0,579,RaidWaitingPacket(s),"raid-waiting579");
                    break;
                case 660: // REJOIN_RAID: U32 raidId
                    if (s.Anton == null && IsModernRaidChannel(s) && body.Length == 4)
                        await RestoreRaidSeatAsync(s, BitConverter.ToUInt32(body, 0), lobby: true);
                    if (body.Length < 4 || s.Anton == null || BitConverter.ToUInt32(body, 0) != s.Anton.Id)
                        throw new InvalidOperationException("Raid rejoin identity mismatch");
                    s.Anton.DisconnectedAt = 0;
                    _log.Write($"DIAG anton-rejoin char={s.Selected.Id} raid={s.Anton.Id}");
                    await SendAsync(stream, s, 1, 660, Packets.Ack(), "anton-ack660");
                    await AntonProjectAsync(stream, s, create: true);
                    if(IsModernRaidChannel(s))await SendRaidSelectionAsync(s);
                    break;
                case 661:
                    await MoveRaidSeatAsync(stream,s,body);
                    break;
                case 662: // MODIFY_RAID_INFO: U8(0)+title+1B
                    AntonRequire(s);
                    if (s.Anton.State != AntonState.Recruiting) throw new InvalidOperationException("Rename after raid start");
                    {
                        int off = 0;
                        if (body.Length < 5) throw new InvalidDataException("Anton rename");
                        off++;
                        string title = ReadAntonStr(body, ref off);
                        if (string.IsNullOrWhiteSpace(title)) throw new InvalidDataException("Anton rename empty");
                        s.Anton.Title = title;
                        s.Anton.Version++;
                        _log.Write($"DIAG anton-rename char={s.Selected.Id} raid={s.Anton.Id} title={title}");
                        await SendAsync(stream, s, 1, 662, Packets.Ack(), "anton-ack662");
                        await AntonProjectAsync(stream, s);
                    }
                    break;
            }
        }
        catch (InvalidDataException ex)
        {
            await AntonFailAsync(stream, s, op, 20, ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            await AntonFailAsync(stream, s, op, 20, ex.Message);
        }
        _log.Write($"DIAG anton-command char={s.Selected.Id} op={op} state={s.Anton?.State} phase={s.Anton?.Phase}");
    }

    // START_RAID: weekly clear check + ticket consume (S100 Prepare), then
    // the 3s preparing window. The ticket is consumed once per raid, not
    // per dungeon; a phase-0 reward does not consume a weekly clear.
    private async Task AntonPrepareAsync(Stream stream, GameSession s, long now)
    {
        AntonRaid raid = s.Anton;
        if (raid == null) throw new InvalidOperationException("No Anton raid");
        if (raid.State == AntonState.Reward)
            raid.FinishRewards(now);
        if (!raid.TicketConsumed)
        {
            if (!_store.UnlimitedEntries && CharStore.GetAntonWeekClears(s.Selected, DateTimeOffset.UtcNow) >= AntonRaidCatalog.WeeklyClearLimit)
                throw new InvalidOperationException("Anton weekly clear limit reached");
            int tickets = CharStore.GetAntonTicketCount(s.Selected);
            if (tickets < AntonRaidCatalog.TicketCount)
                throw new InvalidOperationException($"Missing Anton entry material {AntonRaidCatalog.TicketItemId} x{AntonRaidCatalog.TicketCount}");
            var spent = _store.SpendItem(s.Selected, AntonRaidCatalog.TicketItemId, AntonRaidCatalog.TicketCount);
            if (spent == null) throw new InvalidOperationException("Anton ticket consume lost the race");
            s.Selected = spent;
            int ri = s.Roster.FindIndex(c => c.Id == spent.Id);
            if (ri >= 0) s.Roster[ri] = spent;
            raid.TicketConsumed = true;
            _log.Write($"DIAG anton-ticket char={s.Selected.Id} spent={AntonRaidCatalog.TicketItemId}x{AntonRaidCatalog.TicketCount} left={CharStore.GetAntonTicketCount(s.Selected)}");
        }
        raid.Prepare(now);
        // Inventory changed (ticket consumed): resend it like S100 does.
        uint gold = (uint)Math.Max(0, CharStore.GetGold(s.Selected));
        var inv = CharStore.GetInventory(s.Selected);
        await SendAsync(stream, s, 0, 13, Packets.ItemMain13Town(gold, inv, (ushort)CharStore.GetExpansionExtraSlots(s.Selected), CharStore.GetUnsealed(s.Selected), CharStore.GetDurability(s.Selected), CharStore.GetItemEnchant(s.Selected), CharStore.GetBagSortLocks(s.Selected)), "anton-ticket13");
    }

    // op652: grant the picked card's loot, auto-grant the squad item once
    // both cards are picked, and record the weekly clear on a full phase-1
    // completion. Idempotent: an already-granted type is a no-op.
    private async Task AntonSelectCardAsync(Stream stream, GameSession s, int type, int card, long now)
    {
        AntonRaid raid = s.Anton;
        if (raid == null) throw new InvalidOperationException("No Anton raid");
        if (raid.Rewards.ContainsKey(type)) return;
        if (raid.State != AntonState.Reward || !raid.MovieAcknowledged)
            throw new InvalidOperationException("Anton card selection before result acknowledgement");
        await AntonGrantRewardAsync(stream, s, type, card);
        if (raid.Rewards.ContainsKey(0) && raid.Rewards.ContainsKey(1) && !raid.Rewards.ContainsKey(3))
            await AntonGrantRewardAsync(stream, s, 3, 1);
        if (raid.Phase == 1 && raid.Rewards.ContainsKey(0) && raid.Rewards.ContainsKey(1) && !raid.WeekClearRecorded)
        {
            raid.WeekClearRecorded = true;
            var recorded = _store.RecordAntonClear(s.Selected, DateTimeOffset.UtcNow, out bool granted);
            if (recorded != null)
            {
                s.Selected = recorded;
                int ri = s.Roster.FindIndex(c => c.Id == recorded.Id);
                if (ri >= 0) s.Roster[ri] = recorded;
            }
            _log.Write($"DIAG anton-week-clear char={s.Selected.Id} granted={granted} clears={CharStore.GetAntonWeekClears(s.Selected, DateTimeOffset.UtcNow)}");
        }
        if (raid.RewardsComplete)
            raid.FinishRewards(now);
        _log.Write($"DIAG anton-reward char={s.Selected.Id} phase={raid.Phase} type={type} card={card} committed={raid.Rewards.Count} assets={string.Join(',', raid.Rewards.Select(kv => $"{kv.Key}:{kv.Value.ItemId}x{kv.Value.Count}"))}");
    }

    private async Task AntonGrantRewardAsync(Stream stream, GameSession s, int type, int card)
    {
        AntonRaid raid = s.Anton;
        AntonLoot loot = raid.RewardPlan.TryGetValue(type, out var planned) ? planned : new AntonLoot(0, 0, 0);
        if (loot.Count > 0)
        {
            if (loot.ItemId == 0)
            {
                long gold = (long)CharStore.GetGold(s.Selected) + loot.Count;
                if (gold > uint.MaxValue) throw new InvalidOperationException("Gold wallet full");
                var row = _store.SetGold(s.Account, s.Selected.Id, (int)gold);
                if (row != null)
                {
                    s.Selected = row;
                    int ri = s.Roster.FindIndex(c => c.Id == row.Id);
                    if (ri >= 0) s.Roster[ri] = row;
                }
                await SendAsync(stream, s, 0, 14, Packets.GoldWallet14((uint)gold), "anton-gold14");
            }
            else
            {
                var grant = _store.AddInventoryItem(s.Account, s.Selected.Id, loot.ItemId, loot.Count);
                if (grant.Row == null) throw new InvalidOperationException("Anton reward grant failed");
                s.Selected = grant.Row;
                int ri = s.Roster.FindIndex(c => c.Id == grant.Row.Id);
                if (ri >= 0) s.Roster[ri] = grant.Row;
                await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(grant.Slot, loot.ItemId, grant.NewCount), "anton-reward14");
            }
        }
        raid.RewardGranted(type, card, loot);
    }

    // op15 raid path: the client enters the dungeon selector from the raid
    // waiting town. Answers with the open-dungeon permission list (noti 5)
    // + the 47-zero selector (noti 27) + the raid project.
    private async Task<bool> HandleAntonSelectEnterAsync(Stream stream, GameSession s)
    {
        AntonRaid raid = s.Anton;
        if (raid == null || raid.State != AntonState.Fighting || s.Selected == null) return false;
        await SendAsync(stream, s, 1, 15, new byte[] { 1, 0 }, "anton-ack15");
        var open = raid.DungeonStates.Where(kv => kv.Value == 0).Select(kv => kv.Key).OrderBy(d => d).ToArray();
        var perm = new List<byte>();
        Wire.PutU16(perm, (ushort)open.Length);
        foreach (int d in open)
        {
            Wire.PutU32(perm, (uint)d);
            perm.Add(1);
        }
        await SendAsync(stream, s, 0, 5, perm.ToArray(), "anton-permission5");
        await SendAsync(stream, s, 0, 27, new byte[47], "anton-selector27");
        await AntonProjectAsync(stream, s);
        _log.Write($"DIAG anton-select-enter char={s.Selected.Id} open={string.Join(',', open)}");
        return true;
    }

    // op16 raid path: validates difficulty 0 + body[16..20]==0 (S100), then
    // creates the RaidVisit and lets the generic op16 flow enter the dungeon.
    // Returns false when this is not a raid entry (generic flow continues),
    // true when handled (either entered or rejected).
    private async Task<bool> HandleAntonEnterAsync(Stream stream, GameSession s, byte[] body)
    {
        int dungeon = (int)BitConverter.ToUInt32(body, 0);
        if (!AntonRaidCatalog.IsAntonRaidDungeon(dungeon)) return false;
        AntonRaid raid = s.Anton;
        if (raid == null || raid.State != AntonState.Fighting)
        {
            _log.Write($"DIAG anton-enter-reject char={s.Selected?.Id} dungeon={dungeon} no-raid");
            await SendAsync(stream, s, 1, 16, new byte[] { 0, 4, 0, 0 }, "anton-enter-rejected16");
            return true;
        }
        if (body.Length < 5 || body[4] != 0 || (body.Length >= 20 && BitConverter.ToUInt32(body, 16) != 0))
        {
            _log.Write($"DIAG anton-enter-reject char={s.Selected?.Id} dungeon={dungeon} difficulty={body[4]}");
            await SendAsync(stream, s, 1, 16, new byte[] { 0, 4, 0, 0 }, "anton-enter-rejected16");
            return true;
        }
        try
        {
            s.AntonVisitToken = raid.Enter(dungeon).Token;
        }
        catch (InvalidOperationException ex)
        {
            _log.Write($"DIAG anton-enter-reject char={s.Selected?.Id} dungeon={dungeon} {ex.Message}");
            await SendAsync(stream, s, 1, 16, new byte[] { 0, 4, 0, 0 }, "anton-enter-rejected16");
            return true;
        }
        _log.Write($"DIAG anton-enter char={s.Selected?.Id} dungeon={dungeon} token={s.AntonVisitToken}");
        return false;
    }

    // op37 hook: after the dungeon loads, the raid client is told it entered.
    private async Task AntonLoadedAsync(Stream stream, GameSession s)
    {
        AntonRaid raid = s.Anton;
        if (raid?.Visit is not { } visit || s.Selected == null || visit.Token != s.AntonVisitToken) return;
        // Each room has its own C37, but the dungeon visit has a single marker.
        if (s.AntonMarkedVisit != visit.Token)
        {
            await SendAsync(stream, s, 0, 571, AntonPackets.Participation(visit.Dungeon, true, s.Selected.Id), "anton-participation571");
            s.AntonMarkedVisit = visit.Token;
        }
        await SendAsync(stream, s, 0, 570, AntonPackets.Symbols(raid), "anton-symbols570");
        _log.Write($"DIAG anton-loaded char={s.Selected.Id} dungeon={raid.Visit.Dungeon}");
    }

    private async Task EndAntonMarkAsync(Stream stream, GameSession s, AntonVisit visit)
    {
        if (s.AntonVisitToken == visit.Token) s.AntonVisitToken = Guid.Empty;
        if (s.AntonMarkedVisit != visit.Token || s.Selected == null) return;
        s.AntonMarkedVisit = Guid.Empty;
        await SendAsync(stream, s, 0, 571, AntonPackets.Participation(visit.Dungeon, false, s.Selected.Id), "anton-leave571");
    }

    // op46 hook: the raid clear. Runs before the generic settlement; the
    // generic settlement (exp/cards) still follows for the dungeon itself.
    // Returns false when this is not a raid clear (generic flow continues).
    private async Task<bool> HandleAntonClearAsync(Stream stream, GameSession s)
    {
        AntonRaid raid = s.Anton;
        if (raid?.Visit is not { } visit || s.AntonVisitToken == Guid.Empty || visit.Token != s.AntonVisitToken) return false;
        long now = AntonNow();
        bool changed;
        try
        {
            changed = raid.Clear(s.AntonVisitToken, now, Random.Shared);
        }
        catch (InvalidOperationException ex)
        {
            _log.Write($"DIAG anton-clear-reject char={s.Selected?.Id} dungeon={visit.Dungeon} {ex.Message}");
            return false;
        }
        await EndAntonMarkAsync(stream,s,visit);
        _log.Write($"DIAG anton-clear char={s.Selected?.Id} dungeon={visit.Dungeon} phase={raid.Phase} state={raid.State} clears={raid.PhaseClears}");
        await AntonProjectAsync(stream, s);
        return changed;
    }

    // op42/72/132 hook: leaving a raid dungeon aborts the visit only (the
    // raid keeps running); the player returns to the waiting town.
    private async Task AntonAbortVisitAsync(Stream stream, GameSession s)
    {
        AntonRaid raid = s.Anton;
        if (raid == null || raid.Visit == null) return;
        var visit = raid.Visit;
        int dungeon = visit.Dungeon;
        raid.Abort();
        await EndAntonMarkAsync(stream,s,visit);
        s.Town = AntonRaidCatalog.WaitingTown;
        s.Area = AntonRaidCatalog.WaitingArea;
        s.X = AntonRaidCatalog.WaitingX;
        s.Y = AntonRaidCatalog.WaitingY;
        _log.Write($"DIAG anton-abort char={s.Selected?.Id} dungeon={dungeon} -> town 19/2");
        await AntonProjectAsync(stream, s);
    }
}
