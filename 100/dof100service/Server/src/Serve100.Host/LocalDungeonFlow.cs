using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

internal static class LocalDungeonFlow
{
    // Bind C37 to the projection actually sent in N29. A teammate leaving
    // while loading must not register an extra actor that nobody received.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameSession,LocalCompanionRoom> Pending=new();
    internal static LocalCompanionRoom? PendingCompanions(GameSession session)=>
        Pending.TryGetValue(session,out var room)?room:null;

    private static byte[] StartRoom(RouteContext context,LocalDungeonState state,LocalDungeonWireRun packet)
    {
        Pending.Remove(context.Session);
        if(!LocalCompanionTeam.Available||!Serve100.Protocol.Native.NativeGameCodec.Enabled)
            return LocalDungeonPackets.Start(packet);
        var plan=LocalCompanionTeam.Plan(state,LocalPartyWorld.EntryCompanionPlayers(context.Session),packet.CreateRoom);
        if(plan==null||packet.Map!=plan.Map)return LocalDungeonPackets.Start(packet);
        var result=CompanionStart(packet,plan);
        Pending.AddOrUpdate(context.Session,plan);
        return result;
    }
    internal static byte[] CompanionStart(LocalDungeonWireRun packet,LocalCompanionRoom plan)
        =>plan.Joined.IsEmpty?LocalDungeonPackets.Start(packet):LocalDungeonPackets.Start(packet with {Map=plan.Alias,
            Companions=[..packet.Companions,..plan.Joined.Select(a=>new LocalDungeonWireCompanion(
                a.Template,a.Level,5,a.ScriptIndex){FriendlyActor=a.Actor})]});
    internal static LocalDungeonWireMonster[] WireMonsters(LocalDungeonDefinition dungeon,LocalDungeonRoom room)
    {
        int escort=LocalWisdomStory.StormEscortIndex(dungeon,room);
        return room.Monsters.Where(m=>!m.EndGuideGuest).Select((m,i)=>new LocalDungeonWireMonster(m.Code,m.Level,m.Type)
            {AiScriptIndex=m.AiScriptIndex,NativeSpawnIndex=m.NativeSpawnIndex,SharedPlacement=m.JoustAnchor,HellPhase=m.HellPhase,
                SpecialPassiveIndex=m.ElevatorController?(byte)0:null,
                FriendlyFollower=i==escort||m.StoryFriend,RidableTeam=m.RidableTeam}).ToArray();
    }
    private static byte WisdomDropType(LocalDungeonDefinition definition)=>definition.WisdomReward?.Pool switch
    {3=>6,2=>3,0 or 1=>0,_=>throw new ProtocolException("Wisdom presentation has no frozen reward")};
    public static async ValueTask<RouteResult> SendAsync(WirePacket packet,LocalDungeonOutcome outcome,RouteContext context,CancellationToken token,
        Func<ValueTask>? beforeMap=null)
    {
        var selected=outcome.Account.Selected ?? throw new ProtocolException("Dungeon result has no character");
        if(context.ChannelId==LocalChannelCatalog.NormalFiendwarId||outcome.Run.Definition?.Id==LocalNormalFiend.Dungeon)
        {
            var run=outcome.Run;
            var room=run.Room;
            string blockers="";
            if(packet.Opcode==45&&outcome.Result==LocalDungeonStatus.Rejected&&room!=null)
            {
                ushort first=LocalDungeonNavigation.ActorBase(run);
                blockers=string.Join(',',room.Monsters.Select((m,i)=>(m,actor:checked((ushort)(first+i))))
                    .Where(x=>x.m.BlocksRoom&&!run.DeadActors.Contains(x.actor)).Select(x=>$"{x.actor}/{x.m.Code}"));
            }
            await context.RecordResultAsync("NormalFiendRoute",
                $"C{packet.Opcode}; channel={context.ChannelId}; town={selected.Town}/{selected.Area}; gate={run.Gate}; run={run.RunId}; dungeon={run.Definition?.Id}; map={room?.MapId}; phase={run.Phase}; result={outcome.Result}; reason={outcome.Reason}; blocking={blockers}");
        }
        if(outcome.Run.Gate==LocalRubyCurse.Gate&&outcome.Assets is {} rubyAssets
            &&outcome.Result is LocalDungeonStatus.SelectorOpened or LocalDungeonStatus.EntryStarted)
            foreach(var projection in LocalRubyProjection.Packets(rubyAssets,outcome.Run))
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,projection.Opcode,packet.Sequence,projection.Body),token);
        await context.RecordResultAsync("LocalDungeon"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
        {outcome.Reason,outcome.Rejection,outcome.RequiredEntryLevel,outcome.Run.Phase,outcome.Run.Gate,Character=selected.Id,Dungeon=outcome.Run.Definition?.Id,
            Map=outcome.Run.Scene?.MapId,outcome.Run.InCinematicLayer,outcome.Run.TransitionMode,
            Monsters=(outcome.Run.Room??outcome.Run.Definition?.Start)?.Monsters.Length,UI="NOT_OBSERVED"}));
        if(outcome.Result==LocalDungeonStatus.Rejected)
        {
            if(packet.Opcode==16)
            {
                await Reply(16,outcome.Rejection switch
                {
                    LocalDungeonRejection.FatigueUnavailable=>LocalDungeonPackets.EntryFatigueRejected(),
                    LocalDungeonRejection.LevelTooLow=>LocalDungeonPackets.EntryLevelRejected(),
                    _=>LocalDungeonPackets.EntryRejected()
                });
                if(outcome.Rejection==LocalDungeonRejection.ChallengeFameUnavailable)
                    await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(
                        outcome.Run.Gate==LocalSirocoChallenge.Gate
                            ?$"名望不足，希洛克征战模式需要名望{LocalSirocoChallenge.Fame}。"
                            :$"名望不足，挑战模式需要名望{LocalFarmingDungeonRules.ChallengeFameRequirement}。"));
                if(outcome.Rejection==LocalDungeonRejection.WisdomTicketUnavailable)await MissingWisdomTickets();
                if(outcome.Rejection==LocalDungeonRejection.WatcherGaugeUnavailable)
                    await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(
                        $"凝视之光不足，进入终末的引导需要{outcome.RequiredWatcherGauge}点，当前有{selected.Gameplay.Progression.WatcherGauge}点。"));
                if(outcome.Rejection==LocalDungeonRejection.MaterialUnavailable)
                    await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine("入场材料不足，请检查背包中的材料数量和锁定状态。"));
                if(outcome.Rejection==LocalDungeonRejection.DailyEntriesExhausted)
                    await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine("今天的入场次数已用完。"));
                if(outcome.Rejection==LocalDungeonRejection.WeeklyEntriesExhausted)
                    await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine("本周的入场次数已用完。"));
            }
            else if(packet.Opcode==15)await Reply(15,LocalEntryPackets.Failure(4));
            else if(packet.Opcode==LocalDungeonPackets.OperationHopeSelectOpcode)await Reply(packet.Opcode,LocalDungeonPackets.OperationHopeSelection(false));
            else if(packet.Opcode==45)await Reply(45,[0,4,0]);
            else if(packet.Opcode==37)await Reply(37,LocalEntryPackets.Failure(4));
            else if(packet.Opcode!=191)throw new ProtocolException("Loading completion rejected: "+outcome.Reason);
            return new("LocalDungeonRejected",outcome.Reason);
        }
        switch(outcome.Result)
        {
            case LocalDungeonStatus.OperationHopeSelected:
                var remaining=LocalHopeAdmission.Remaining(outcome.Assets!,DateTimeOffset.UtcNow);
                await Notice(537,LocalEvildomWarPackets.Remaining(LocalOperationHope.Dungeon,remaining.Daily,remaining.Weekly));
                await Reply(LocalDungeonPackets.OperationHopeSelectOpcode,LocalDungeonPackets.OperationHopeSelection(true));break;
            case LocalDungeonStatus.SceneControl:
                await Notice(170,LocalDungeonPackets.SceneControl(selected.Id,outcome.SceneControlState,outcome.SceneControlKind));break;
            case LocalDungeonStatus.SelectorAcknowledged:
                await Reply(15,LocalEntryPackets.Ack());
                // 原生客户端自己选教程副本时，1/15 确认后要发 0/36、0/5、0/27。
                if(Serve100.Protocol.Native.NativeGameCodec.Enabled&&outcome.Run.Gate==LocalTutorialRules.Gate
                    &&outcome.Run.Phase==LocalDungeonPhase.Selecting)
                {
                    await Notice(36,LocalEntryPackets.Fatigue(LocalEntryModule.View(selected)));
                    await Notice(5,LocalDungeonPackets.Permissions(outcome.Run.Permissions));
                    await Notice(27,LocalDungeonPackets.SelectorPreparation47());
                }
                if(outcome.RequiredEntryTickets>0)await MissingWisdomTickets();break;
            case LocalDungeonStatus.SelectorOpened:
                await Reply(15,LocalEntryPackets.Ack());
                if(outcome.Run.Gate==37&&context.Guilds is {} guilds)await Notice(731,guilds.DungeonProgress(selected.Id));
                if(outcome.Run.Gate==49&&outcome.Assets is {} harlem&&selected.Level>=95)
                    await LocalHarlemModule.PublishAsync(context,packet.Sequence,harlem,token);
                // The native solo manager keeps self in slot0 with leader0
                // (03F98595..03F985B1). Entry does not require a synthetic N9 party.
                if(outcome.Run.Gate==LocalAbaddonRules.Gate)await AbaddonAsync(context,packet.Sequence,token);
                ushort towerFloor=outcome.Run.Gate==LocalValleyTowerRules.Gate
                    ?await LocalValleyTowerModule.ProjectViewAsync(context,packet.Sequence,token,true):(ushort)0;
                if(!LocalRaid.IsGate(outcome.Run.Gate))await Notice(36,LocalEntryPackets.Fatigue(LocalEntryModule.View(selected)));
                // Keep the PVF challenge row native-selectable. The client
                // must receive the ordinary permission bit so its native
                // anti-evil/fame check can run when the row is clicked.
                // C16 remains the authoritative server rejection path below;
                // a zero permission bit only changes selector visibility and
                // does not represent the 9885 warning.
                await Notice(5,LocalDungeonPackets.Permissions(outcome.Run.Permissions));
                await Notice(27,LocalDungeonPackets.SelectorPreparation47(towerFloor));
                if(outcome.RequiredEntryTickets>0)await MissingWisdomTickets();break;
            case LocalDungeonStatus.EntryStarted:
                // 团本传送门和半团本节点可直接发 C16。没有本次 C15 的 N27 时，
                // 先让本机进入加载场景；跟随队员另走 SendFollowEntryAsync。
                if(outcome.PrepareSelector)await Notice(27,LocalDungeonPackets.SelectorPreparation47());
                await SendEntryAsync(outcome,context,packet.Sequence,true,token,beforeMap);
                break;
            case LocalDungeonStatus.EntryResumed:
                // NPC continuation sends C15/C16 directly from the town scene;
                // unlike the normal selector, it has not activated scene2.
                // Reset the loader before the resumed N28/N29, once only after
                // a real resume. EntryReplay must remain ACK16-only.
                if(outcome.Oculus is not null)
                    await Notice(27,LocalDungeonPackets.SelectorPreparation47());
                await SendEntryAsync(outcome,context,packet.Sequence,true,token);break;
            case LocalDungeonStatus.RoomStarted:
                await SendRoomAsync(outcome,context,packet.Sequence,token);break;
            case LocalDungeonStatus.RoomReplay:await Reply(45,LocalEntryPackets.Ack());break;
            case LocalDungeonStatus.Loaded:
                bool guideMove=outcome.Run.Gate==LocalOzmaGuide.Gate
                    &&outcome.Run.Room?.MapId!=outcome.Run.Definition!.Start.MapId;
                if(!guideMove)await Reply(37,LocalEntryPackets.Ack());
                await Notice(37,LocalActorProjection.Experience(context,selected));
                await Notice(30,new byte[5]);
                await Notice(120,LocalEntryPackets.TownScene());
                if(outcome.Run.Gate!=LocalSirocoRun.Gate)await Notice(36,LocalEntryPackets.Fatigue(LocalEntryModule.View(selected)));
                await Notice(3,LocalDungeonPackets.State(selected.Id));
                if(LocalWisdomRules.IsWatcher(outcome.Run.Definition?.Id))
                    await Notice(2087,LocalFissureWatcherPackets.MemberBalance(selected.Id,selected.Gameplay.Progression.WatcherGauge));
                if(outcome.Run.Definition is {Id:LocalWisdomRules.EndGuide,WisdomReward.EndGuideGuest:{} guest} guide
                    &&outcome.Run.Room is {} bossRoom&&guide.IsBossRoom(bossRoom))
                {
                    ushort visitor=checked((ushort)(LocalDungeonNavigation.ActorBase(outcome.Run)+bossRoom.Monsters.Length-1));
                    if(!outcome.Run.DeadActors.Contains(visitor))
                        await Notice(2088,LocalFissureWatcherPackets.Guest(guest.Code,visitor));
                }
                if(outcome.Run.Definition?.SpiritHeaven is not null)
                {
                    if(outcome.Run.SpiritTimedOut)await Notice(1477,LocalSpiritHeavenPackets.Timeout());
                    else await Notice(1474,LocalSpiritHeavenPackets.Timer(outcome.Run.SpiritRemainingSeconds));
                }
                if(Serve100.Protocol.Native.NativeGameCodec.Enabled&&outcome.Run.Gate==LocalTutorialRules.Gate)
                    await Notice(1330,LocalRaidPackets.GuideStatus(selected.Id));
                if(LocalRaid.IsGate(outcome.Run.Gate))
                {
                    if(!guideMove)await Notice(1584,new byte[16]);
                    await LocalRaidModule.BoardAsync(context,packet.Sequence,token,status:true);
                }
                break;
            case LocalDungeonStatus.EntryReplay:await Reply(16,LocalDungeonPackets.EntryAccepted(selected.Id));break;
            case LocalDungeonStatus.LoadReplay:await Reply(37,LocalEntryPackets.Ack());break;
            case LocalDungeonStatus.Sync:
                await Reply(packet.Opcode,packet.Opcode==143?LocalEntryPackets.BootstrapAccepted():LocalEntryPackets.SyncAccepted());break;
            case LocalDungeonStatus.SpiritHeavenTick:
                await Notice(1474,LocalSpiritHeavenPackets.Timer(outcome.Run.SpiritRemainingSeconds));break;
            case LocalDungeonStatus.SpiritHeavenTimeout:
                await Notice(1477,LocalSpiritHeavenPackets.Timeout());break;
        }
        if(outcome.Result is LocalDungeonStatus.Loaded or LocalDungeonStatus.LoadReplay)
            foreach(var apc in LocalGmApcRules.Followers(outcome.Run))
                await Notice(0x7F42,LocalGmPackets.Apc(apc.Actor,apc.Code,apc.Level,(byte)apc.Faction,outcome.Run.Room!.X,outcome.Run.Room.Y));
        return new("LocalDungeon"+outcome.Result);
        ValueTask Reply(ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,op,packet.Sequence,body),token);
        ValueTask Notice(ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,packet.Sequence,body),token);
        ValueTask MissingWisdomTickets()=>Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(
            $"时间引导石不足，进入{LocalWisdomRules.Name(outcome.RequiredEntryDungeon)}需要{outcome.RequiredEntryTickets}个，请补足材料或使用有效通行证。"));
    }

    internal static async ValueTask SendRoomAsync(LocalDungeonOutcome outcome,RouteContext context,ushort sequence,CancellationToken token)
    {
        var next=outcome.Run.Scene!;var dungeon=outcome.Run.Definition!;
        var actor=LocalEntryModule.View(outcome.Account.Selected!);
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,45,sequence,LocalEntryPackets.Ack()),token);
        if(outcome.Oculus is {Layout:not null} roomParty)
            await Notice(1770,LocalOculusModule.Rooms(roomParty,outcome.Run));
        if(dungeon.Id==LocalWisdomRules.Dungeon&&outcome.Run.CreateCurrentRoom)
            await Notice(1774,LocalDungeonPackets.WisdomPreparedDrop(WisdomDropType(dungeon)));
        await Notice(29,StartRoom(context,outcome.Run,new(dungeon.Id,dungeon.MazeIndex,dungeon.BossX,dungeon.BossY,next.X,next.Y,next.MapId,outcome.Run.Seed,
            WireMonsters(dungeon,next),LocalDungeonNavigation.SceneActorBase(outcome.Run),outcome.Run.CreateCurrentRoom)
            {Companions=next.Companions.Select(c=>new LocalDungeonWireCompanion(c.Code,c.Level,c.Type,c.ScriptIndex)).ToArray(),TransitionMode=outcome.Run.TransitionMode}));
        if(outcome.Run.Gate!=LocalSirocoRun.Gate)await Notice(36,LocalEntryPackets.Fatigue(actor));
        if(LocalRaid.IsGate(outcome.Run.Gate))await LocalRaidModule.BoardAsync(context,sequence,token);
        ValueTask Notice(ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,sequence,body),token);
    }

    internal static async ValueTask ProjectSpiritClockAsync(LocalDungeonOutcome outcome,RouteContext context,CancellationToken token)
    {
        if(outcome.Result==LocalDungeonStatus.SpiritHeavenTick)
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1474,0,
                LocalSpiritHeavenPackets.Timer(outcome.Run.SpiritRemainingSeconds)),token);
        else if(outcome.Result==LocalDungeonStatus.SpiritHeavenTimeout)
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1477,0,
                LocalSpiritHeavenPackets.Timeout()),token);
        else throw new ProtocolException("Spirit Heaven clock projection requires a tick or timeout outcome");
    }

    internal static async ValueTask SendAutomaticEntryAsync(LocalDungeonOutcome outcome,RouteContext context,CancellationToken token)
    {
        if(outcome is not {Result:LocalDungeonStatus.EntryStarted,Apply:true,Oculus.Phase:LocalOculusPhase.Running}
            ||outcome.Run.Phase!=LocalDungeonPhase.Loading||outcome.Run.RunId!=outcome.Oculus.PartyId)
            throw new ProtocolException("Automatic entry requires the jointly committed Oculus first admission");
        await context.RecordResultAsync("LocalOculusAutomaticEntry",System.Text.Json.JsonSerializer.Serialize(new
            {outcome.Run.RunId,outcome.Oculus.Mode,Dungeon=outcome.Run.Definition!.Id,UI="NOT_OBSERVED"}));
        // Native N27 enters loader scene2 before consuming its empty context.
        // A countdown has no client C16 entry helper to activate that scene;
        // N29 alone can set target34 while the town scene remains active.
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,27,0,
            LocalDungeonPackets.SelectorPreparation47()),token);
        await SendEntryAsync(outcome,context,0,false,token);
    }

    /// <summary>组队副本队员跟随进图：队员未发 C16，不回 ACK16；与 Oculus 自动进图相同先发 N27 激活加载场景。</summary>
    internal static async ValueTask SendFollowEntryAsync(LocalDungeonOutcome outcome,RouteContext context,CancellationToken token,
        Func<ValueTask>? beforeMap=null,bool selectorOpen=false)
    {
        if(outcome is not {Result:LocalDungeonStatus.EntryStarted or LocalDungeonStatus.EntryResumed,Apply:true}
            ||outcome.Run.Phase!=LocalDungeonPhase.Loading||outcome.Run.Definition is null)
            throw new ProtocolException("Party follower entry requires its committed loading run");
        await context.RecordResultAsync("LocalPartyDungeonFollowEntry",System.Text.Json.JsonSerializer.Serialize(new
            {outcome.Run.RunId,Dungeon=outcome.Run.Definition.Id,outcome.Run.Seed,outcome.Run.ActorFirst,outcome.Run.PartyMemberCount,UI="NOT_OBSERVED"}));
        if(!selectorOpen)await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,27,0,LocalDungeonPackets.SelectorPreparation47()),token);
        await SendEntryAsync(outcome,context,0,false,token,beforeMap);
    }

    internal static async ValueTask SendTutorialEntryAsync(LocalDungeonOutcome outcome,RouteContext context,ushort sequence,CancellationToken token)
    {
        if(outcome is not {Result:LocalDungeonStatus.EntryStarted,Apply:true,Account.Selected.Gameplay.Tutorial:{Completed:false} progress}
            ||outcome.Run.Gate!=LocalTutorialRules.Gate||outcome.Run.Phase!=LocalDungeonPhase.Loading
            ||!outcome.Run.Current(outcome.Account)||outcome.Run.Definition?.Id!=progress.Dungeon)
            throw new ProtocolException("Automatic tutorial requires its committed pending opening admission");
        await context.RecordResultAsync("LocalTutorialAutomaticEntry",$"dungeon={progress.Dungeon}; UI=NOT_OBSERVED");
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,27,sequence,LocalDungeonPackets.SelectorPreparation47()),token);
        await SendEntryAsync(outcome,context,sequence,false,token);
    }

    internal static async ValueTask SendEntryAsync(LocalDungeonOutcome outcome,RouteContext context,ushort sequence,
        bool acknowledgeEntry,CancellationToken token,Func<ValueTask>? beforeMap=null)
    {
        var selected=outcome.Account.Selected??throw new ProtocolException("Dungeon entry has no committed character");
        var actor=LocalEntryModule.CombatView(selected);var definition=outcome.Run.Definition!;
        var room=outcome.Run.Room??definition.Start;
        var run=new LocalDungeonWireRun(definition.Id,definition.MazeIndex,definition.BossX,definition.BossY,
            room.X,room.Y,room.MapId,outcome.Run.Seed,WireMonsters(definition,room),LocalDungeonNavigation.ActorBase(outcome.Run))
            {Companions=room.Companions.Select(c=>new LocalDungeonWireCompanion(c.Code,c.Level,c.Type,c.ScriptIndex)).ToArray(),
                Difficulty=definition.Difficulty,ChallengeStage=definition.ChallengeStage,
                Wisdom=definition.Id==LocalWisdomRules.Dungeon,HellType=definition.WisdomReward?.Pool switch {3=>6,2=>3,_=>(byte)0}};
        // Native solo and Oculus identities survive loading. Only legacy scene
        // display compatibility needs the remove/rebind pair.
        if(outcome.Oculus is null&&!context.NativePartyNotices&&!LocalRaid.IsGate(outcome.Run.Gate))
            await Notice(9,LocalActorProjection.ActorDisplayRemove(context,actor,false));
        if(acknowledgeEntry)await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,16,sequence,
            LocalDungeonPackets.EntryAccepted(actor.Id)),token);
        if(definition.WatcherGaugeCost>0)
            await Notice(2086,LocalFissureWatcherPackets.Balance(selected.Gameplay.Progression.WatcherGauge));
        if(outcome.RaidDeathRecovered)await Notice(32,LocalRevivalPackets.State(actor.Id,true));
        if((LocalWisdomRules.Supported(definition.Id)||definition.EntryMaterialCount>0||outcome.Run.GriefEntry?.Ticket>0)&&outcome.Assets is {} assets)
            await Notice(13,LocalAssetsModule.BagPacket(assets));
        if(definition.Abaddon)await AbaddonAsync(context,sequence,token);
        await Notice(5,LocalDungeonPackets.Permissions([definition.Id]));
        await Notice(2,LocalActorProjection.Mode0(context,actor));
        await Notice(2,LocalActorProjection.Mode1(context,actor));
        if(definition.Tournament is not null)
        {
            await Notice(372,LocalTournamentModule.Information(outcome.Run));
            await Notice(373,LocalTournamentPackets.Map(definition.Tournament.ArenaMapId,outcome.Run.Seed));
        }
        else
        {
            // Full snapshots precede a real scene transition. They are never
            // sent as a sparse/full-zero refresh after a committed death.
            // Native Oculus scene entry rebuilds its start/final defaults.
            if(outcome.Oculus is {Layout:not null} layoutParty)
                await Notice(1770,LocalOculusModule.Rooms(layoutParty,outcome.Run));
            // N1813 selects the mock-battle loader before N28 changes the scene.
            if(outcome.Run.MockBattle is {} battle)
                await Notice(1813,MonsterMockBattleCN.BuildNoti1813(battle.Spawns));
            await Notice(28,LocalDungeonPackets.Info(run));
            if(definition.Id==LocalWisdomRules.Dungeon)
                await Notice(1774,LocalDungeonPackets.WisdomPreparedDrop(WisdomDropType(definition)));
            // 祭坛的客户端场景只认自己的地图头；发普通 0/29 会得到一个没有怪物的空房间。
            if(LocalValleyTowerRules.Altar(definition.Id))
                await Notice(LocalValleyTowerPackets.AltarRoom,LocalValleyTowerPackets.Room(room.X,room.MapId,outcome.Run.Seed));
            else
            {
                if(beforeMap is not null)await beforeMap();
                await Notice(29,StartRoom(context,outcome.Run,run));
            }
        }
        if(outcome.Run.Gate!=LocalSirocoRun.Gate)await Notice(36,LocalEntryPackets.Fatigue(actor));
        if(outcome.Result==LocalDungeonStatus.EntryStarted&&outcome.Assets is {} admitted)
        {
            if(definition.Id==530||LocalHarlemDaily.Mission(definition.Id))
                await LocalHarlemModule.PublishAsync(context,sequence,admitted,token);
            if(definition.Id==LocalCountedDungeon.Revelation)
            {
                await LocalDungeonSpecialRewardsModule.ProjectAsync(context,sequence,token,revelation:true);
                await Notice(707,[]);
            }
        }
        if(outcome.Result==LocalDungeonStatus.EntryStarted&&definition.Hope is not null&&outcome.Assets is {} hopeAssets)
        {
            var remaining=LocalHopeAdmission.Remaining(hopeAssets,DateTimeOffset.UtcNow);
            await Notice(537,LocalEvildomWarPackets.Remaining(LocalOperationHope.Dungeon,remaining.Daily,remaining.Weekly));
            await Notice(707,[]);
        }
        if(LocalRaid.IsGate(outcome.Run.Gate))
        {
            await Notice(120,LocalEntryPackets.TownScene());
            await LocalRaidModule.BoardAsync(context,sequence,token,entered:true,status:true);
            return;
        }
        bool native=Serve100.Protocol.Native.NativeGameCodec.Enabled;
        // Native Mode1 already included all worn rows before N28/N29. Rebinding
        // after the map starts replaces the actor that owns the weapon appearance.
        if(!native)await Notice(2,LocalActorProjection.Mode1(context,actor,full:true));
        if(outcome.Oculus is null&&!context.NativePartyNotices)await Notice(9,LocalActorProjection.ActorDisplayAdd(context,actor,false));
        await Notice(120,LocalEntryPackets.TownScene());
        // Only refresh actual ordinary equipment. Empty N14 rows would remove slots.
        if(native && (!selected.Worn.IsEmpty || outcome.Run.Gate==LocalTutorialRules.Gate))
            await Notice(14,LocalAssetsPackets.EquippedItems(selected.Worn.Select(LocalAssetsModule.ItemView).ToArray()));
        if(definition.SpiritHeaven is not null)
            await Notice(1476,LocalSpiritHeavenPackets.Cells(LocalSpiritHeavenRules.Cells(definition)
                .Select(cell=>new LocalSpiritHeavenWireCell(cell.Monster,cell.Kind,cell.Passive,0)).ToArray()));
        if(native && outcome.Run.Gate==LocalTutorialRules.Gate
            && (outcome.Assets??context.Session.Snapshot.Get<LocalAssetsSnapshot>()) is {} openingAssets)
        {
            // N13 list 0 replaces the ordinary bag. A zero-filled body declares
            // zero rows, dropping even the wallet rows sent on first entry.
            await Notice(13,LocalAssetsModule.BagPacket(openingAssets));
            await Notice(1330,LocalRaidPackets.GuideStatus(actor.Id));
        }
        if(outcome.Oculus is {} party)await Notice(1771,LocalOculusModule.RunningState(party));
        if(outcome.OculusEntryCounts is {} counts)await Notice(1769,LocalOculusModule.EntryCounters(counts));
        ValueTask Notice(ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),token);
    }
    internal static async ValueTask AbaddonAsync(RouteContext context,ushort sequence,CancellationToken token)
    {
        var result=await context.Session.SubmitAsync(new LocalAbaddonViewCommand(),token);
        var view=result.Outcome as LocalAbaddonViewOutcome??throw new ProtocolException("Abaddon account view is absent");
        var account=context.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var rows=view.Characters.Select(row=>new LocalAbaddonWireCharacter(account.Characters.Single(c=>c.Id==row.Character).StorageSlot,
            row.Name,row.Floors,row.Registered,row.Charged,row.Rewarded)).ToArray();
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1722,sequence,LocalAbaddonPackets.First(rows)),token);
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1772,sequence,LocalAbaddonPackets.Second(rows)),token);
    }
}
