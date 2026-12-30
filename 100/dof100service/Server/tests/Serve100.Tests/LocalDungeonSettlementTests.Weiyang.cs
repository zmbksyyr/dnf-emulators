using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    // 过场层里的怪由玩家打死时，掉落子表看到的房间和首号必须就是当前场景，否则击杀被拒、副本卡住。
    internal static Task StoryLayerDropScenes()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        int scenes=0;var bad=new List<string>();
        foreach(var definition in new LocalDungeonCatalog(resources,quests).PreparedDefinitions())
        foreach(var room in definition.Rooms.Where(r=>r.CinematicLayer is {Monsters.IsEmpty:false}
            &&!LocalWisdomStory.StormLayer(definition,r)&&!LocalChaosStory.IsRoom(definition,r)))
        {
            var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,162,[definition.Id],definition,123)
                {RunId=Guid.NewGuid(),ActorFirst=900,Room=room,InCinematicLayer=true,Visited=[(room.X,room.Y)],
                InitializedRooms=[(room.X,room.Y)],InitializedLayers=[(room.X,room.Y)]};
            var scene=LocalDungeonDropCatalog.DropScene(run);scenes++;
            if(scene.Room!=run.Scene||LocalDungeonNavigation.ActorBase(scene)!=LocalDungeonNavigation.SceneActorBase(run))
                bad.Add($"{definition.Id}/{definition.MazeIndex}:{room.MapId}->{room.CinematicLayer!.MapId}");
        }
        Console.WriteLine($"  story layer scenes {scenes}");
        Check.True(scenes>0&&bad.Count==0,string.Join(" ",bad));
        return Task.CompletedTask;
    }

    internal static async Task WeiyangStory()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var towns=new LocalTownRoutes(resources);var catalog=new LocalDungeonCatalog(resources,quests);
        // 真服务端击杀要先算掉落，这里接上同一份掉落表。
        var drops=new LocalDungeonDropCatalog(resources,new LocalPvfItemTemplates(resources));
        drops.Prepare(catalog.PreparedDefinitions().Where(d=>d.Id==LocalWeiyangStory.Dungeon));
        await WeiyangBoss(quests,towns,catalog,drops,native:false);
        await WeiyangBoss(quests,towns,catalog,drops,native:true);
    }

    private static async Task WeiyangBoss(LocalQuestCatalog quests,LocalTownRoutes towns,LocalDungeonCatalog catalog,LocalDungeonDropCatalog drops,bool native)
    {
        var quest=quests.Get(8720)!;
        const uint dungeon=400000186;
        Check.True(towns.DungeonGate(125,1)==246);
        var f=await Seed("weiyang",quests:new LocalGameplayRulesTests.QuestCatalog(quest,quests.Get(8719)!));
        var selected=f.Account.Selected! with {Town=125,Area=1,X=505,Y=224,Revision=f.Account.Selected!.Revision+1};
        using(var write=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=selected,Characters=[selected]},false,default))
        {write.Commit();f.Account=write.Proposed;}
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        Check.True(f.Account.Selected is {Town:125,Area:1});
        selected=f.Account.Selected! with {Level=100,Gameplay=f.Account.Selected!.Gameplay with
            {Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(8717,1).Add(8718,1).Add(8719,1)}}};
        Check.True(!catalog.AvailableForCharacter(246,selected).Contains(dungeon));
        selected=LocalQuestsRules.Accept(selected,f.Assets,quest,quests);
        var state=selected.Gameplay.Quests;
        LocalCharacter WithState(LocalQuestState next)=>selected with {Gameplay=selected.Gameplay with {Quests=next}};
        Check.True(!catalog.AvailableForCharacter(246,WithState(state with {Cleared=state.Cleared.Remove(8719)})).Contains(dungeon));
        Check.True(!catalog.AvailableForCharacter(246,WithState(state with {Active=state.Active.SetItem(8720,
            state.Active[8720] with {ObjectiveHash=new('D',64)})})).Contains(dungeon));
        Check.True(!catalog.AvailableForCharacter(246,selected with {Level=99}).Contains(dungeon));
        Check.True(!catalog.AvailableForCharacter(245,selected).Contains(dungeon));
        Check.True(catalog.AvailableForCharacter(246,selected).Contains(dungeon),
            string.Join(" | ",catalog.UnavailableMainlineMazes.Where(issue=>issue.Dungeon==dungeon)));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,selected,f.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        f.Run=LocalDungeonState.Empty;
        var navigation=new LocalDungeonExecutor(f.Store,towns,catalog,new FoundationExecutor(),f.Store,f.Quests,true);
        async Task<LocalDungeonOutcome> Navigate(SessionCommand command)
            =>(LocalDungeonOutcome)f.Apply(await navigation.ExecuteAsync(command,f.Context,default)).Outcome!;
        // The observed C16 trace retained the first 20 bytes. Supply the standard final zero flag.
        var request=RequestParser.Enter(Convert.FromHexString("BA84D7170100000000FFFF00000000001022000000"));
        Check.True(LocalDungeonPackets.SupportedOptions(request)&&request.Difficulty==1&&request.QuestHint==8720);
        var enter=new LocalDungeonEnterCommand(request.Dungeon,LocalDungeonPackets.SupportedOptions(request),request.QuestHint)
            {Difficulty=request.Difficulty,ChallengeStage=request.Field5};
        Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(enter)).Result);
        var selector=await Navigate(new LocalDungeonSelectCommand(LocalDungeonPackets.ReadSelector(Convert.FromHexString("BA84D717"))));
        Check.True(selector.Result==LocalDungeonStatus.SelectorOpened,selector.Reason??selector.Status);
        // SelectEnterDifficulty 将命中本任务的 0 解释为固定剧情难度。
        // 仍拒绝显式越界的 2，并分别走默认值及原生 C16 的 1，两者都必须冻结为 1。
        Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(enter with {Difficulty=2})).Result);
        var started=await Navigate(native?enter:enter with {Difficulty=0});
        Check.True(started.Result==LocalDungeonStatus.EntryStarted,started.Reason??started.Status);
        var definition=f.Run.Definition!;
        Check.True(definition.Id==dungeon&&definition.Difficulty==1&&definition.QuestConnections.SetEquals([8720]));
        Check.Equal(400000710U,definition.Start.MapId);
        foreach(uint map in new uint[]{400000710,400000713,400000712,400000711,400000714,400000715,400000716,400000717,400000709})
        {
            var room=definition.Rooms.Single(r=>r.MapId==map);
            if(room.MapId!=definition.Start.MapId)
            {
                var moved=await Navigate(new LocalDungeonMoveCommand(room.X,room.Y));
                Check.True(moved.Result==LocalDungeonStatus.RoomStarted,moved.Reason??moved.Status);
            }
            Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
            ushort first=LocalDungeonNavigation.ActorBase(f.Run);
            for(int i=0;i<room.Monsters.Length;i++)await Kill(f,checked((ushort)(first+i)));
        }
        Check.True(!f.Run.DungeonCleared&&!f.Run.ClearedRooms.Contains((6,1)));
        Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[8720].Remaining[0]);
        Check.True(LocalWeiyangStory.Layer(definition,f.Run.Room!));
        var layer=new LocalDungeonMoveCommand(6,1){Layer=true,Sequence=21};
        Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(layer)).Result);
        Check.Equal(400000708U,f.Run.Scene!.MapId);
        ushort terminal=LocalDungeonNavigation.SceneActorBase(f.Run);
        var removal=Death(terminal,ushort.MaxValue);
        removal=removal with {CompleteBody=removal.CompleteBody.SetItem(68,7)};
        // 233256:957–958; remap only the run's actor and player keys.
        var hit=Convert.FromHexString("BA01000001000000000000000000000000007D1E470000000000B03C000001110101000016470000000000010004045101000000015E3E016400000000581C0100000000E6056D01000000000000000000000000F574BC4D");
        BinaryPrimitives.WriteUInt32LittleEndian(hit,terminal);
        BinaryPrimitives.WriteUInt16LittleEndian(hit.AsSpan(4),selected.Id);
        BinaryPrimitives.WriteUInt16LittleEndian(hit.AsSpan(33),selected.Id);
        var report=LocalDungeonPackets.ReadDeathReport(hit);
        var kill=new LocalDungeonDeathCommand(report.ActorKey,report.ReportedOwnerKey,report.CompleteBody);
        var confirmation=Convert.FromHexString("0100BA010000000011000000006400000000581C0100000000E6056D010000000000000000000000");
        BinaryPrimitives.WriteUInt16LittleEndian(confirmation,selected.Id);
        BinaryPrimitives.WriteUInt16LittleEndian(confirmation.AsSpan(2),terminal);
        var confirm=native?new LocalDungeonBossConfirmationCommand(terminal,selected.Id,confirmation.ToImmutableArray())
            :Confirmation(terminal,selected.Id);
        var death=native?kill:removal;
        async Task<LocalDungeonCombatOutcome> Report(LocalDungeonDeathCommand command)
            =>(LocalDungeonCombatOutcome)f.Apply(await Combat(f,command,drops:drops)).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Rejected,(await Report(death)).Result);
        Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
        // 归属与普通首领同一口径：别人的击杀不算。
        Check.Equal(LocalDungeonCombatStatus.Rejected,(await Report(Death(terminal,checked((ushort)(selected.Id+1))))).Result);
        Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(new LocalDungeonMoveCommand(5,1))).Result);
        Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(layer with {Sequence=22})).Result);
        Sql(f.Path,"CREATE TRIGGER weiyang_abort BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'rollback'); END");
        Check.Equal(LocalDungeonCombatStatus.Rejected,(await Report(death)).Result);
        Sql(f.Path,"DROP TRIGGER weiyang_abort");
        Check.True(!f.Run.DungeonCleared&&!f.Run.DeadActors.Contains(terminal));
        Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[8720].Remaining[0]);
        var completed=await Report(death);
        Check.True(completed.Result==LocalDungeonCombatStatus.Accepted,completed.Reason??completed.Status);
        Check.True(f.Run.DungeonCleared);
        Check.Equal(native?LocalDungeonCombatRules.Version:LocalDungeonCinematicDestroy.Version,completed.ProvenanceVersion);
        if(!native)Check.True(completed.ExperienceAward==0&&completed.Drops.IsEmpty);
        Check.Equal(0U,f.Account.Selected!.Gameplay.Quests.Active[8720].Remaining[0]);
        Check.True(!catalog.AvailableForCharacter(246,f.Account.Selected!).Contains(dungeon));
        long revision=f.Assets.Revision;
        Check.Equal(LocalDungeonCombatStatus.Replay,(await Report(death)).Result);
        Check.Equal(LocalDungeonCombatStatus.Rejected,(await Report(native?removal:kill)).Result);
        Check.Equal(LocalDungeonCombatStatus.Rejected,(await Report(death with {CompleteBody=death.CompleteBody.SetItem(18,42)})).Result);
        Check.Equal(revision,f.Assets.Revision);
        var cold=await new SqliteStateStore(f.Path).ReadAssetsAsync(f.Account,default);
        LocalQuestsRules.RequireCompletedDungeonObjective(f.Account.Selected!,cold,quest,f.Quests,f.Run,f.Account);
        Check.True(LocalDungeonSettlementRules.ScriptedSettlementActor(f.Run)==terminal);
        Check.Equal(!native,LocalDungeonCombatRules.ReadCommittedDeath(f.Account,cold,f.Run,f.Run.Scene!,terminal).ScriptedRemoval);
        var settled=await Execute(f,confirm);
        Check.True(settled.Result==LocalDungeonSettlementStatus.Entered,settled.Reason??settled.Status);
        Check.Equal(LocalDungeonSettlementStatus.EntryReplay,(await Execute(f,confirm)).Result);
        Check.Equal(Convert.ToBase64String(confirm.CompleteBody.AsSpan()),LocalDungeonSettlementRules.ReadEntry(f.Account,f.Assets,f.Run).Body);
        var result=LocalDungeonSettlementPackets.ReadPlayResult(Convert.FromHexString("000000010100000000006363040000000000000000000000ECB40000537F00007BD10000AD840000090000000000000000DE3EF6A5"),true);
        var play=native?new LocalDungeonPlayResultCommand(result.RankPoint,result.CompleteBody):Play();
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,play)).Result);
        Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await Execute(f,play)).Result);
    }

    // 不依赖 PVF 的 8720 末房：已进剧情层、首领未死。走真实 TCP 路由核对结算顺序。
    // early=false：客户端不发 C117 也要结算，晚到的 C117 只算重放。
    // early=true：C117 先到、死亡后到，仍只结算一次。
    // beforeLoad=true：跳过动画后首领一生成就死，C39 早于本房 C37。加载前不应答，加载后只记一次。
    // assisted=true：宠物或同伴参与击杀，归属仍是本人，原生死亡包带两条统计行。
    // ordinary=true：同样的顺序放到普通剧情图，证明不是 8720 专用处理。
    private static async Task WeiyangSettlementTcp(bool early,bool movie=false,bool earlyScore=false,bool beforeLoad=false,
        bool assisted=false,bool ordinary=false)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var bootstrap=new SyntheticBootstrapExecutor();await using var owner=new GameSession(8,bootstrap);
        var quest=LocalQuestCatalog.Parse(8720,"[grade]\n`[side]`\n[job]\n`[all]`\n[level]\n100 10000\n[type]\n`[clear map]`\n[sub type]\n-1\n[int data]\n400000708\n[/int data]\n[dungeon info]\n400000186 -1\n[/dungeon info]\n")
            with {Hash=LocalWeiyangStory.QuestHash};
        if(ordinary)quest=LocalQuestCatalog.Parse(3000,"[grade]\n`[epic]`\n[job]\n`[all]`\n[level]\n1 10000\n[type]\n`[clear map]`\n[sub type]\n-1\n[int data]\n901\n[/int data]\n[dungeon info]\n3 -1\n[/dungeon info]\n")
            with {Hash=new('C',64)};
        var quests=new LocalGameplayRulesTests.QuestCatalog(quest);
        var scene=new LocalDungeonRoom(6,1,400000708,[new(407000676,95,3)],0){CinematicDestroys=[new(0,400000065,null,new('B',64))]};
        var room=new LocalDungeonRoom(6,1,400000709,[],4){CinematicLayer=scene};
        var definition=new LocalDungeonDefinition(LocalWeiyangStory.Dungeon,95,0,6,1,room){Difficulty=1,Rooms=[room],
            QuestConnections=ImmutableHashSet.Create(LocalWeiyangStory.Quest),ResourceHash=new('A',64),BasisLevel=95,ExperienceMultiplier=1};
        Check.True(LocalWeiyangStory.Layer(definition,room));
        if(ordinary)
        {
            room=new LocalDungeonRoom(6,1,901,[new(12,95,3)]);
            definition=definition with {Id=3,Start=room,Rooms=[room],QuestConnections=ImmutableHashSet.Create(quest.Id)};
        }
        var f=await Seed("weiyang-tcp-"+early,room,quests:quests,owner:owner.Id,token:deadline.Token);
        var leveled=f.Account.Selected! with {Level=100};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,leveled,f.Assets,deadline.Token))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var at=ImmutableHashSet.Create(((byte)6,(byte)1));
        f.Run=f.Run with {Definition=definition,Gate=246,RewardLevel=100,Visited=at,InitializedRooms=at,InitializedLayers=at,InCinematicLayer=true};
        if(ordinary)f.Run=f.Run with {Room=room,InitializedLayers=ImmutableHashSet<(byte,byte)>.Empty,InCinematicLayer=false};
        if(beforeLoad)f.Run=f.Run with {Phase=LocalDungeonPhase.Loading,InitializedLayers=ImmutableHashSet<(byte,byte)>.Empty,
            InitializedRooms=ordinary?ImmutableHashSet<(byte,byte)>.Empty:at};
        ushort player=f.Account.Selected!.Id,boss=LocalDungeonNavigation.SceneActorBase(f.Run);
        // 233256:957–958 的实战击杀和 C117，只改首领与角色编号；测试线路是旧的 39 字节格式，去掉末尾补零。
        var hit=Convert.FromHexString("BA01000001000000000000000000000000007D1E470000000000B03C000001110101000016470000000000010004045101000000015E3E016400000000581C0100000000E6056D01000000000000000000000000F574BC4D");
        BinaryPrimitives.WriteUInt32LittleEndian(hit,boss);
        BinaryPrimitives.WriteUInt16LittleEndian(hit.AsSpan(4),player);
        BinaryPrimitives.WriteUInt16LittleEndian(hit.AsSpan(33),player);
        if(assisted)
        {
            // 第二行是同伴统计，与存档里两行的真实击杀同形。
            byte[] row=[0x11,0xF1,0x90,0x01,0x10,0x27,0,0,0,0,0,0,1,0];
            hit=[..hit[..45],..row,..hit[45..]];hit[30]=2;
        }
        if(movie)
        {
            hit=Death(boss,ushort.MaxValue).CompleteBody.ToArray();
            hit[68]=7;
        }
        var native=Convert.FromHexString("0100BA010000000011000000006400000000581C0100000000E6056D0100000000000000000000");
        BinaryPrimitives.WriteUInt16LittleEndian(native,player);
        BinaryPrimitives.WriteUInt16LittleEndian(native.AsSpan(2),boss);
        byte[] confirmed=[1,1,(byte)boss,(byte)(boss>>8)];

        TcpServer? server=null;using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        var routes=LocalRevivalModule.Routes(LocalDungeonSettlementModule.Routes(LocalDungeonCombatModule.Routes(entry.Routes(),quests),quests),quests);
        server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),new MemorySink(),NullLogger.Instance,()=>owner);
        bootstrap.Fixture=f;
        bootstrap.Inner=new LocalDungeonSettlementExecutor(f.Store,f.Store,new LocalRevivalExecutor(f.Store,
            new LocalDungeonCombatExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),
                new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(definition),
                    new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters()),f.Store,quests,true),true)));
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var registration=deadline.Token.Register(client.Dispose);
        // 收完本次请求的全部应答：心跳应答之前的都算。
        async Task<List<(ushort Opcode,byte[] Body)>> Request(ushort opcode,byte[] body,ushort sequence)
        {
            await LocalEntryTests.Send(client,opcode,body,sequence);
            await LocalEntryTests.Send(client,120,[],(ushort)(sequence+1));
            var replies=new List<(ushort,byte[])>();
            while(true)
            {
                var packet=await LocalEntryTests.Read(client);
                if(packet.Class==1&&packet.Opcode==120)return replies;
                replies.Add((packet.Opcode,packet.Body.ToArray()));
            }
        }
        static byte[] One(List<(ushort Opcode,byte[] Body)> replies,ushort opcode)=>replies.Single(r=>r.Opcode==opcode).Body;
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);
            if(early)
            {
                var waiting=await Request(117,native,10);
                Check.Bytes([1,0,(byte)boss,(byte)(boss>>8)],One(waiting,115));Check.True(waiting.All(r=>r.Opcode!=31));
            }
            if(earlyScore)
            {
                foreach(var (op,body) in new (ushort,byte[])[]{(46,Play().CompleteBody.ToArray()),(69,[]),(70,[])})
                    Check.True((await Request(op,body,(ushort)(op==46?12:op==69?14:16))).All(p=>p.Opcode is not (31 or 34 or 35)));
                Check.True(!owner.Snapshot.Get<LocalDungeonState>()!.DungeonCleared);
                Check.True(!owner.Snapshot.Get<LocalAssetsSnapshot>()!.Receipts.ContainsKey(LocalDungeonSettlementRules.EntryKey(f.Run)));
            }
            if(beforeLoad)
                foreach(ushort sequence in new ushort[]{18,22})
                {
                    // 客户端会重发，仍只保留一份。
                    Check.Equal(0,(await Request(39,hit,sequence)).Count);
                    Check.True(!owner.Snapshot.Get<LocalDungeonState>()!.DeadActors.Contains(boss));
                }
            var killed=beforeLoad?await Request(37,new byte[8],20):await Request(39,hit,20);
            Check.Equal(boss,BinaryPrimitives.ReadUInt16LittleEndian(One(killed,38)));
            Check.Bytes(confirmed,One(killed,115));
            if(earlyScore)
            {
                Check.True(killed.All(p=>p.Opcode!=31));
                Check.Equal(16,One(killed,34).Length);Check.True(One(killed,35).Length>0);
                Check.True((await Request(46,Play(7).CompleteBody.ToArray(),25)).All(p=>p.Opcode is not (31 or 34 or 35)));
            }
            else Check.Bytes([0],One(killed,31));
            var run=owner.Snapshot.Get<LocalDungeonState>()!;var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            Check.True(run.DungeonCleared);Check.Equal(0U,account.Selected!.Gameplay.Quests.Active[quest.Id].Remaining[0]);
            var saved=await f.Store.ReadAssetsAsync(account,deadline.Token);
            string stored=LocalDungeonSettlementRules.ReadEntry(account,saved,run).Body;
            Check.Equal(Convert.ToBase64String(early?native:LocalWeiyangStory.Confirmation(player,boss).AsSpan()),stored);
            // 晚到或重复的 C117 只重发确认；结算后重发的 C39 按通用规则拒绝。都不重开结算、不写档。
            foreach(var (opcode,body,sequence) in new (ushort,byte[],ushort)[]{(117,native,30),(39,hit,40),(117,native,50)})
            {
                var again=await Request(opcode,body,sequence);
                if(opcode==117)Check.Bytes(confirmed,One(again,115));
                Check.True(again.All(r=>r.Opcode!=31));
            }
            var after=await f.Store.ReadAssetsAsync(account,deadline.Token);
            Check.Equal(saved.Revision,after.Revision);
            Check.Equal(stored,LocalDungeonSettlementRules.ReadEntry(account,after,run).Body);
            if(early)
            {
                // 两份不同的客户端正文仍是冲突。
                var forged=(byte[])native.Clone();forged[13]^=1;
                var conflict=await owner.SubmitAsync(new LocalDungeonBossConfirmationCommand(boss,player,forged.ToImmutableArray()),deadline.Token);
                Check.Equal(LocalDungeonSettlementStatus.Rejected,((LocalDungeonSettlementOutcome)conflict.Outcome!).Result);
            }
            var play=Play();
            var result=await owner.SubmitAsync(play,deadline.Token);
            Check.Equal(earlyScore?LocalDungeonSettlementStatus.ResultReplay:LocalDungeonSettlementStatus.Completed,((LocalDungeonSettlementOutcome)result.Outcome!).Result);
        }
        finally{client.Dispose();await server.DisposeAsync();}
    }
}
