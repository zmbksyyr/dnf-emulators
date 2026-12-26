using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>Native Oculus party commands. A party is not a committed dungeon
/// admission, and its start animation never grants entry or reward eligibility.</summary>
public static partial class LocalOculusModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,
        ILocalOculusCatalog catalog,LocalPartyWorld? world=null)
    {
        foreach(var route in inner)yield return route;
        foreach(ushort opcode in new ushort[]{12,1735,1736})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler(catalog,world));
    }
    private sealed class Handler(ILocalOculusCatalog catalog,LocalPartyWorld? world):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            SessionCommand command;
            LocalPartyCreateRequest? registration=null;
            if(packet.Opcode==12)
            {
                var create=LocalPartyCreatePackets.Read(packet.Body);
                if(context.Session.Snapshot.Get<LocalChannelState>() is {Kind:LocalChannelKind.Ozma or LocalChannelKind.Siroco})
                {
                    // Native guide start creates a local Party : 1. It has no ordinary world party or ACK12.
                    if(context.Session.Snapshot.Get<LocalRaidState>() is {Timer:not null}
                        &&create is {KindRaw:0,TitleStyle:0,Capacity:4,Dungeon:uint.MaxValue,Difficulty:5,
                            DetailRaw6:0,DetailRaw8:0,SemiRaidType:0,SemiRaidMode:0,OptionsRaw:7}
                        &&create.TitleBytes.AsSpan().SequenceEqual("Party : 1"u8))
                        return new("LocalRaidPartyObserved");
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,12,packet.Sequence,
                        LocalOculusPackets.CommandRejected()),token);
                    return new("LocalRaidPartyRejected");
                }
                if(context.Session.Snapshot.Get<LocalChannelState>()?.Kind==LocalChannelKind.Oculus)
                    create=Normalize(create);
                if(create.SemiRaidType!=6)
                {
                    if(!LocalPartyPackets.TryReadTitle(create.TitleBytes,out string title))
                    {
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,12,packet.Sequence,
                            LocalOculusPackets.CommandRejected()),token);
                        return new("LocalOrdinaryPartyRejected","Invalid native party title");
                    }
                    var settings=LocalPartySettings.FromCreate(create,title);
                    if(world!=null&&await world.CheckOrdinaryCreateAsync(context.Session,settings,token)==OrdinaryPartyCreateCheck.Reject)
                    {
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,12,packet.Sequence,
                            LocalOculusPackets.CommandRejected()),token);
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,488,packet.Sequence,
                            LocalServerNoticePackets.Announcement("当前无法修改普通队伍；只有队长可在原队伍设置一致时重复建队。")),token);
                        return new("LocalOrdinaryPartyRejected","World party settings/leader mismatch");
                    }
                    var ordinary=await context.Session.SubmitAsync(new LocalOrdinaryPartyCreateCommand(create.KindRaw,create.TitleStyle,
                        create.TitleBytes.ToImmutableArray(),create.Capacity,create.Difficulty,create.DetailRaw8,create.OptionsRaw,
                        context.NativePartyNotices&&create.SemiRaidType==0&&create.SemiRaidMode==0&&create.Dungeon==0&&create.DetailRaw6==0),token);
                    var party=ordinary.Outcome as LocalOrdinaryPartyOutcome??throw new ProtocolException("Unexpected ordinary party owner result");
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,12,packet.Sequence,
                        party.Accepted?LocalOculusPackets.CommandAccepted():LocalOculusPackets.CommandRejected()),token);
                    bool worldRoster=false;
                    if(party.Accepted&&world!=null)
                        worldRoster=await world.ApplyOrdinaryCreateAsync(context.Session,settings,party.Party!.Character,token);
                    if(party.Accepted&&!worldRoster)
                    {
                        var state=party.Party!;
                        var view=new LocalOculusPartySelfView(9999,state.Character,0,
                            context.NativeChannelInformation?LocalActorProjection.Channel(context):(byte)0,0,state.Character,
                            0,state.Difficulty,state.TitleStyle,0,0,new(0,0,0),
                            new(state.KindRaw,0,state.Capacity,0,state.DetailRaw8,0,0,0,0,0,0,0,0,0,0),
                            new(0,0,0,0,0,0,0),new(0,0,0,0,0,0,0,0,0));
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,9,packet.Sequence,
                            LocalPartyPackets.Self(view,title)),token);
                    }
                    else if(!party.Accepted)await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,488,packet.Sequence,
                        LocalServerNoticePackets.Announcement("当前无法创建普通队伍，请在普通城镇中结束挑战并退出已有队伍后重试。")),token);
                    return new("LocalOrdinaryParty"+(party.Accepted?"Created":"Rejected"),party.Reason);
                }
                bool supported=create.TitleStyle==0&&create.Dungeon==0&&create.Difficulty==5
                    &&create.DetailRaw6==0&&create.DetailRaw8==0&&create.SemiRaidType==6
                    &&create.Capacity==(create.SemiRaidMode is 2 or 6?1:4);
                ushort index=0;
                if(supported&&world is not null&&LocalChannelCatalog.IsOculus(context.ChannelId))
                {
                    supported=await LocalSemiRaidParty.CanCreateAsync(world,context,create,token);
                    if(supported&&create.SemiRaidMode==0)
                    {
                        registration=create;
                        index=context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id??0;
                    }
                }
                command=new LocalOculusCreateCommand(create.SemiRaidMode,create.KindRaw,
                    create.TitleBytes.ToImmutableArray(),create.OptionsRaw,supported){SharedIndex=index};
            }
            else if(packet.Opcode==1736){LocalOculusPackets.ReadStart(packet.Body);command=new LocalOculusStartCommand();}
            else{LocalOculusPackets.ReadFail(packet.Body);command=new LocalOculusFailCommand();}
            if(command is LocalOculusStartCommand&&world is not null&&LocalChannelCatalog.IsOculus(context.ChannelId)
                &&await StartTeamAsync(world,catalog,packet,context,token) is {} team)return team;
            var result=await context.Session.SubmitAsync(command,token);
            var outcome=result.Outcome as LocalOculusOutcome??throw new ProtocolException("Oculus owner returned an unexpected result");
            if(command is LocalOculusFailCommand&&world is not null&&outcome is
                {Result:LocalOculusStatus.Failed,Party:{Mode:0,Members.Length:4} canceled})
            {
                var (mates,_)=await world.MatesAsync(context.Session,token);
                foreach(var (_,mate) in mates)
                {
                    var cancel=new LocalOculusFailCommand{ExpectedStartingPartyId=canceled.PartyId};
                    if((await mate.Session.SubmitAsync(cancel,token)).Outcome is LocalOculusOutcome {Result:LocalOculusStatus.Failed} other)
                        await SendAsync(other,catalog,mate,0,null,token);
                }
            }
            if(registration is {} request&&outcome.Result is LocalOculusStatus.Created or LocalOculusStatus.CreateReplay
                &&await LocalSemiRaidParty.CreatedAsync(world,context,request,outcome.Party!.PartyIndex,token))
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,12,packet.Sequence,LocalOculusPackets.CommandAccepted()),token);
            else await SendAsync(outcome,catalog,context,packet.Sequence,packet.Opcode,token);
            return new("LocalOculus"+outcome.Result,outcome.Reason);
        }
    }

    // For a one-member Oculus party N153 refreshes the one
    // shared town condition, never the separate in-dungeon HP/MP values.
    internal static byte[]? LobbyVitals(RouteContext context)
    {
        var snapshot=context.Session.Snapshot;
        var channel=snapshot.Get<LocalChannelState>();
        if(!context.NativePartyNotices||snapshot.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:{} actor} account
            ||snapshot.Get<LocalOculusState>() is not {Phase:LocalOculusPhase.Recruiting,Members:[var member]} party
            ||!party.Current(account,channel)||member!=actor.Id||channel?.Position is not {Town:81,Area:1 or 2}
            ||snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||snapshot.Get<LocalTownRecovery>()?.Current(account)==true)return null;
        return LocalPartyWorldPackets.Vitals([new(actor.Id,LocalEntryModule.View(actor).Stats[84],0,0,0)]);
    }

    public static async ValueTask SendRetreatAsync(LocalOculusOutcome outcome,RouteContext context,ushort sequence,byte option,CancellationToken token)
    {
        bool accepted=outcome.Result is LocalOculusStatus.Retreated or LocalOculusStatus.RetreatReplay;
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,72,sequence,
            accepted?LocalDungeonSettlementPackets.Exit(1,2):LocalDungeonSettlementPackets.ExitRejected(option)),token);
        if(outcome.Result==LocalOculusStatus.Retreated)await Lobby(outcome,context,sequence,token);
        await context.RecordResultAsync("LocalOculus"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
        {outcome.Reason,outcome.Party?.PartyId,outcome.Party?.Scenes?.Generation,ClientUI="NOT_OBSERVED"}));
    }

    // The connection clock uses the same projection and existing serialized
    // send path as a native request, without manufacturing a client ACK.
    public static async ValueTask SendAsync(LocalOculusOutcome outcome,ILocalOculusCatalog catalog,RouteContext context,
        ushort sequence,ushort? requestOpcode,CancellationToken token)
    {
        if(outcome.Result==LocalOculusStatus.ClockIgnored)return;
        if(requestOpcode is {} request)
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,request,sequence,
                outcome.Result==LocalOculusStatus.Rejected?LocalOculusPackets.CommandRejected():LocalOculusPackets.CommandAccepted()),token);
        // The common failure envelope releases the pending native command but
        // error0 has no useful explanation. Use the existing native UI503 notice;
        // never expose an arbitrary ledger/resource exception as player text.
        if(outcome.Result==LocalOculusStatus.Rejected&&requestOpcode is 12 or 1736)
            await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(RejectionText(outcome,catalog)));
        if(outcome.Result is LocalOculusStatus.Created or LocalOculusStatus.CreateReplay)
        {
            var party=outcome.Party!;
            // This fixed branch has one actual self member. Identity0/0 is
            // the same pair used by the current local N2 actor projection.
            // Raw3 is the native slot-loop bound, not the actual member count.
            // Title style0 deliberately uses the proven fixed-title branch;
            // the original requested title remains in the owner state.
            var view=new LocalOculusPartySelfView(9999,party.PartyIndex,0,
                context.NativeChannelInformation?LocalActorProjection.Channel(context):(byte)0,0,party.CharacterId,0,5,0,6,party.Mode,
                new(0,0,0),new(0,0,party.Mode is 2 or 6?(byte)1:(byte)4,0,0,0,0,0,0,0,0,0,0,0,0),
                new(0,0,0,0,0,0,0),new(0,0,0,0,0,0,0,0,0));
            await Notice(9,context.NativePartyNotices?LocalOculusPackets.PartySelf(view):LocalOculusPackets.PartySelfLauncher(view));
            if(LobbyVitals(context) is {} vitals)await Notice(LocalPartyWorldPackets.VitalsNoticeOpcode,vitals);
        }
        else if(outcome.Result is LocalOculusStatus.StartArmed or LocalOculusStatus.Failed or LocalOculusStatus.TimedOut or LocalOculusStatus.RitualUpdated)
        {
            var mode=catalog.Get(outcome.Party!.Mode)??throw new ProtocolException("Oculus mode disappeared after owner publication");
            bool failed=outcome.Result is LocalOculusStatus.Failed or LocalOculusStatus.TimedOut;
            var coins=outcome.Party.Coins??LocalOculusCoinRules.Start(mode);
            await Notice(1771,LocalOculusPackets.State(outcome.Result==LocalOculusStatus.StartArmed?1U:failed?5U:2U,
                failed?2U:0U,outcome.Party.PrayerProgress,coins.Total,coins.Used,0));
            if(outcome.LobbyPoint is not null)
            {
                await Lobby(outcome,context,sequence,token);
            }
        }
        else if((outcome.Result is LocalOculusStatus.Retreated or LocalOculusStatus.RetreatReplay)&&outcome.LobbyPoint is not null)
        {
            await Lobby(outcome,context,sequence,token);
            if(outcome.DeathReviveNotice)await Notice(32,LocalRevivalPackets.State(outcome.Account.Selected!.Id,true));
            if(outcome.WeaknessCondition is byte condition)await Notice(33,LocalRevivalPackets.Weakness(condition));
        }
        await context.RecordResultAsync("LocalOculus"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
        {outcome.Reason,Character=outcome.Account.Selected?.Id,outcome.Party?.PartyId,outcome.Party?.Mode,
            Members=outcome.Party?.Members.Length,Phase=outcome.Party?.Phase.ToString(),outcome.Party?.PrayerProgress,
            outcome.Counts,ClientUI="NOT_OBSERVED"}));
        async ValueTask Notice(ushort opcode,byte[] body)=>await context.SendAsync(
            PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),token);
    }

    private static string RejectionText(LocalOculusOutcome outcome,ILocalOculusCatalog catalog)=>outcome.Reason switch
    {
        "Insufficient fatigue for Oculus entry"=>outcome.Party is {} party&&catalog.Get(party.Mode) is {} mode
            ?$"疲劳值不足，进入洞察之眼需要{LocalPlayPolicy.Current.FatigueCost(mode.Rules.NeedFatigue)}点疲劳。":"疲劳值不足，无法开始洞察之眼任务。",
        "Oculus shared daily or weekly entry limit is exhausted"=>"洞察之眼的每日或每周入场次数已用尽。",
        "The account already bound four Oculus guide characters this week"=>"本周洞察之眼引导模式已绑定四个角色，请使用已绑定角色挑战。",
        "No current Oculus party"=>"请先创建洞察之眼队伍。",
        "Oculus start requires its unchanged prepared waiting area"=>"请进入当前队伍的等候室后再开始任务。",
        "Oculus party does not have the resource-required real members"=>"队伍状态或人数不符合当前模式的入场要求。",
        "Oculus party requires a selected character"=>"请先选择角色再创建洞察之眼队伍。",
        "Oculus party requires the qualified current character in its ready channel lobby"=>"角色不满足洞察之眼的频道或入场条件。",
        "Unsupported Oculus creation options or unavailable prepared mode"=>"当前洞察之眼模式或建队选项不可用。",
        "Oculus parties can only be created at the prepared recruiting point"=>"请在洞察之眼招募区域创建队伍。",
        "A different Oculus party is already active"=>"已有其他洞察之眼队伍，请先退出当前队伍。",
        "Reconnect before creating another Oculus party"=>"请重新登录后再创建洞察之眼队伍。",
        _=>"洞察之眼当前无法执行该操作，请稍后重试。"
    };

    public static byte[] RunningState(LocalOculusState party)
    {
        var coins=party.Coins??throw new ProtocolException("Oculus running state lacks committed revival counters");
        return LocalOculusPackets.State(2,0,party.PrayerProgress,coins.Total,coins.Used,0);
    }

    public static byte[] EntryCounters(LocalOculusEntryCounts counts)
    {
        // The official policy shares the known mode0/2/6 entry ledger. Native
        // 025CF920/025CF8E0 read daily/weekly used by mode, not remaining.
        // 不限次数时按没用过显示，客户端才不会拦住入场。
        if(LocalPlayPolicy.Current.UnlimitedEntries)counts=counts with {DailyUsed=0,WeeklyUsed=0};
        var daily=new sbyte[7];var weekly=new sbyte[7];
        foreach(int mode in new[]{0,2,6})
        {
            daily[mode]=checked((sbyte)counts.DailyUsed);
            weekly[mode]=checked((sbyte)counts.WeeklyUsed);
        }
        // 025C9E4E zeroes RBP;025C9F43 zeroes manager+3DE..3E5.
        // Preserve that initial raw group and tail. Their gameplay meaning is
        // unresolved; neither is populated from the special-card claim ledger.
        return LocalOculusPackets.Counters(daily,weekly,new sbyte[7],0);
    }

    public static byte[]? NamedDeathRooms(LocalDungeonCombatOutcome outcome,LocalOculusState? currentParty=null)
    {
        var run=outcome.Run;
        // A replay has no state changes. Its already-published party comes from
        // the same serial session snapshot, rather than a new death mutation.
        var projectedParty=outcome.Oculus??currentParty;
        if(outcome.Result is not (LocalDungeonCombatStatus.Accepted or LocalDungeonCombatStatus.Replay)
            ||outcome.PassiveObjectCode is not null||run.Phase!=LocalDungeonPhase.Ready
            ||projectedParty is not {Mode:2 or 6,Phase:LocalOculusPhase.Running,Layout:not null} party
            ||run.Room is not {} room||!run.DeadActors.Contains(outcome.Actor))return null;
        int index=outcome.Actor-LocalDungeonNavigation.ActorBase(run);
        if(index<0||index>=room.Monsters.Length)return null;
        // The owner has already committed this exact actor death. Refresh the
        // complete layout only for a defeated named cell in the current room;
        // ordinary kills and old-room replays do not reschedule the map.
        bool named=LocalOculusLayoutRules.Status(party,run).Any(status=>status.Defeated
            &&status.Cell.Position.X==room.X&&status.Cell.Position.Y==room.Y
            &&status.Cell.Monster==room.Monsters[index].Code);
        return named?Rooms(party,run):null;
    }

    public static byte[] Rooms(LocalOculusState party,LocalDungeonState run)
    {
        var layout=party.Layout??throw new ProtocolException("Oculus snapshot lacks its committed layout");
        var views=Enumerable.Repeat(new LocalOculusRoomView(0,0,0),60).ToArray();
        foreach(var status in LocalOculusLayoutRules.Status(party,run))
        {
            var cell=status.Cell;
            byte raw=cell.Kind switch
            {
                LocalOculusCellKind.GrimSeeker=>1,LocalOculusCellKind.Imposter=>2,
                LocalOculusCellKind.Kaiju=>3,LocalOculusCellKind.Soryun=>4,LocalOculusCellKind.Stairs=>5,
                _=>throw new ProtocolException("Unsupported Oculus layout cell")
            };
            if(status.Defeated&&cell.Monster!=layout.RescueMonster)raw=0;
            views[cell.Position.Y*10+cell.Position.X]=new(raw,cell.Monster,status.Defeated?(byte)1:(byte)0);
        }
        return LocalOculusPackets.Rooms(views);
    }

    private static async ValueTask Lobby(LocalOculusOutcome outcome,RouteContext context,ushort sequence,CancellationToken token)
    {
        var point=outcome.LobbyPoint??throw new ProtocolException("Oculus return lacks its prepared lobby point");
        // The channel lobby never replaces the saved ordinary return town.
        var actor=LocalEntryModule.View(outcome.Account.Selected!) with
        {Town=checked((byte)point.Town),Area=checked((byte)point.Area),X=point.X,Y=point.Y,Direction=point.Direction,AreaState=0};
        foreach(var (opcode,body) in new (ushort,byte[])[]{(23,LocalEntryPackets.Area(actor)),(24,LocalEntryPackets.Town(actor))})
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),token);
    }
}
