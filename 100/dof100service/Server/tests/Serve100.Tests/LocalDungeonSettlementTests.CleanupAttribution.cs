using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    // Native C39 layouts used by the attribution cases below: a 74-byte report is
    // the zero-statistics removal shape, any other size carries 14-byte rows.
    private static LocalDungeonDeathCommand Report(int actor,ushort owner,byte reason,params (ushort Kind,ushort Actor,ulong Damage,ushort Hits,ushort Tail)[] rows)
    {
        var body=new byte[74+14*rows.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(body,(uint)actor);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);
        body[30]=(byte)rows.Length;
        for(int i=0;i<rows.Length;i++)
        {
            var row=body.AsSpan(31+14*i,14);
            BinaryPrimitives.WriteUInt16LittleEndian(row,rows[i].Kind);
            BinaryPrimitives.WriteUInt16LittleEndian(row[2..],rows[i].Actor);
            BinaryPrimitives.WriteUInt64LittleEndian(row[4..],rows[i].Damage);
            BinaryPrimitives.WriteUInt16LittleEndian(row[12..],rows[i].Hits);
        }
        body[68+14*rows.Length]=reason;
        return new((uint)actor,owner,body.ToImmutableArray());
    }
    private static async Task CounterAttackFleeCleanup()
    {
        // 85 追击歼灭战 map92426 房间(0,1)：5 个普通士兵 61175 + 4 个「逃跑的士兵」
        // 65682。逃跑士兵由 AI 脚本撤离，客户端按零行 owner=FFFF reason6 上报，
        // 服务端只把这几行记为脚本移除，房间才能清掉开门。
        var room=new LocalDungeonRoom(0,1,92426,[
            new(61175,58,0),new(61175,58,0),new(61175,58,0),new(61175,58,0),new(61175,58,0),
            new(65682,58,0),new(65682,58,0),new(65682,58,0),new(65682,58,0)]);
        Check.True(LocalDungeonCombatRules.IsCounterAttackFleeCleanup(room,5,85));
        Check.True(LocalDungeonCombatRules.IsCounterAttackFleeCleanup(room,8,85));
        // 同一个房间里的可击杀士兵、其它副本、其它地图都不许借用这条路径。
        Check.True(!LocalDungeonCombatRules.IsCounterAttackFleeCleanup(room,0,85));
        Check.True(!LocalDungeonCombatRules.IsCounterAttackFleeCleanup(room,5,86));
        Check.True(!LocalDungeonCombatRules.IsCounterAttackFleeCleanup(room with {MapId=92427},5,85));
        var f=await Seed("counter-attack-flee",room);
        f.Run=f.Run with {Definition=f.Run.Definition! with {Id=85,MazeIndex=1,BossX=0,BossY=0},
            Visited=ImmutableHashSet.Create(((byte)0,(byte)1)),InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)1))};
        var run=f.Run;var account=f.Account;var assets=f.Assets;
        ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});
        var flee=Report(first+5,ushort.MaxValue,6);
        Check.Equal((ushort)(first+5),
            LocalDungeonCombatRules.CommittedCleanupBoss(account,assets,run,room,cleanupActor:(ushort)(first+5),endingReport:flee));
        // 可击杀士兵不是脚本撤离对象：仍以“不在Boss房”拒绝。
        Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.CommittedCleanupBoss(account,assets,run,room,
            cleanupActor:first,endingReport:Report(first,ushort.MaxValue,6)));
        // reason0 的普通死亡报告不能借 reason6/7 的脚本移除通道。
        Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.CommittedCleanupBoss(account,assets,run,room,
            cleanupActor:(ushort)(first+5),endingReport:Report(first+5,ushort.MaxValue,0)));
        await Task.CompletedTask;
    }
    private static async Task DummyOnlyBossRoomCleanup()
    {
        // 141 布万加修炼场 maze3 map92139：唯一 Type3 是 dummy Boss 63821，客户端
        // 在演出结束时以 owner=FFFF、零行 reason7 上报场景移除。没有真实 Boss 可
        // 依赖时放行自依赖清理，房间可清、可通关、可进结算。
        var room=new LocalDungeonRoom(3,1,92139,[new(63821,58,3){Dummy=true}]);
        var f=await Seed("dummy-only-boss",room);
        f.Run=f.Run with {Definition=f.Run.Definition! with {Id=141,MazeIndex=3,BossX=3,BossY=1},
            Visited=ImmutableHashSet.Create(((byte)3,(byte)1)),InitializedRooms=ImmutableHashSet.Create(((byte)3,(byte)1))};
        ushort actor=LocalDungeonNavigation.ActorBase(f.Run with {Room=room});
        var effect=await Combat(f,Report(actor,ushort.MaxValue,7));
        var outcome=(LocalDungeonCombatOutcome)f.Apply(effect).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted,outcome.Result);
        Check.True(f.Run.DungeonCleared);
        Check.Equal(0U,outcome.ExperienceAward);
        Check.True(outcome.Drops.IsEmpty);
        var entered=await Execute(f,Confirmation(actor,f.Account.Selected!.Id));
        Check.Equal(LocalDungeonSettlementStatus.Entered,entered.Result);
    }
    private static async Task HazeCityEndingMovieBossCleanup()
    {
        // 92 雾都赫伊斯 maze5 Boss房(3,0) map91277：6 行里 派普·乔56033（idx3）是
        // 正常战斗 Boss；范·弗拉丁107000145（idx5）由结尾电影零行 reason7 销毁。
        var room=new LocalDungeonRoom(3,0,91277,[
            new(61245,76,0),new(61245,76,0),new(61245,76,0),new(56033,76,3),new(61245,76,0),new(107000145,76,3)]);
        var movie=Report(1040,ushort.MaxValue,7);
        Check.True(LocalDungeonCombatRules.IsHazeCityEndingMovieBoss(room,5,92));
        Check.True(LocalDungeonCombatRules.IsCinematicBossCleanup(movie,room,5,92));
        // 真正的战斗 Boss 不能拿电影销毁蒙混；其它地图/副本也不套用。
        Check.True(!LocalDungeonCombatRules.IsCinematicBossCleanup(Report(1038,ushort.MaxValue,7),room,3,92));
        Check.True(!LocalDungeonCombatRules.IsCinematicBossCleanup(Report(1040,ushort.MaxValue,7),room with {MapId=91243},5,92));
        Check.True(!LocalDungeonCombatRules.IsCinematicBossCleanup(Report(1040,ushort.MaxValue,7),room,5,85));
        // 带统计行或玩家归属的普通击杀不是电影销毁形状。
        Check.True(!LocalDungeonCombatRules.IsCinematicBossCleanup(
            Report(1040,ushort.MaxValue,7,(0x0111,1,10,2,0)),room,5,92));
        await Task.CompletedTask;
    }
    private static async Task SelfInflictedDeathCleanup()
    {
        // 3340 堕落者的盗贼：1082 石像被自己投掷的手雷炸死，客户端以 owner=FFFF
        // 上报且唯一参与者就是死者自身。只有已确认会自伤的模板允许走这条无归属
        // 免奖励清房路径，任意怪物伪造自伤仍然拒绝。
        var room=new LocalDungeonRoom(1,0,93001,[new(1082,30,0),new(1082,30,0)]);
        var definition=new LocalDungeonDefinition(3340,30,1,0,0,room){ResourceHash=new('A',64)};
        var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,2,[3340],definition,30)
            {RunId=Guid.NewGuid(),Room=room,InitializedRooms=ImmutableHashSet.Create(((byte)1,(byte)0))};
        ushort actor=LocalDungeonNavigation.ActorBase(run with {Room=room});
        var self=Report(actor,ushort.MaxValue,0,(0x0211,(ushort)actor,180,24,0));
        Check.True(LocalDungeonCombatRules.SelfParticipantDeath(self));
        Check.True(LocalDungeonCombatRules.IsUnattributedDeath(self,room.Monsters[0]));
        Check.True(LocalDungeonCombatRules.UnattributedParticipantsInRoom(run,room,self));
        Check.True(LocalDungeonCombatRules.AllowsSelfInflictedDeath(room.Monsters[0]));
        Check.True(!LocalDungeonCombatRules.AllowsSelfInflictedDeath(new LocalDungeonMonster(65682,30,0)));
        // 参与者不是自己的普通无归属死亡不能进入自伤通道。
        var other=Report(actor,ushort.MaxValue,0,(0x0211,(ushort)(actor+1),180,24,0));
        Check.True(!LocalDungeonCombatRules.SelfParticipantDeath(other));
        await Task.CompletedTask;
    }
    private static async Task AntonTowerUpperCleanup()
    {
        // 236 擎天之柱上部 room(1,0) map310046：Type3 Boss 107005001、Type0 虚空之弗曼本体
        // 107005002、Type3 dummy 62824（不阻塞）。Boss 脚本死亡后客户端用零行
        // owner=FFFF reason7 移除 Type0 本体。
        // 上游的 IsBossCleanupReport 是宽松版（只看 body[30]==0 + Type<3||Dummy，不看
        // reason），所以 Type0 本体本来就认作 cleanup，再由 CommittedCleanupBoss 强制
        // Boss 先行收据。这条用例就是钉住"上游已覆盖"，避免以后有人再补一份白名单。
        var room=new LocalDungeonRoom(1,0,310046,[new(107005001,100,3),new(107005002,100,0),new(62824,100,3,false){Dummy=true}]);
        var f=await Seed("anton-tower-upper",room);
        f.Run=f.Run with {Definition=f.Run.Definition! with {Id=236,MazeIndex=0,BossX=1,BossY=0},
            Visited=ImmutableHashSet.Create(((byte)1,(byte)0)),InitializedRooms=ImmutableHashSet.Create(((byte)1,(byte)0))};
        ushort first=LocalDungeonNavigation.ActorBase(f.Run with {Room=room});
        Check.True(LocalDungeonCombatRules.IsBossCleanupReport(Report(first+1,ushort.MaxValue,7),room.Monsters[1]));
        // Boss 还活着时清理先挂起（Deferred），等 Boss 死亡收据提交后再 drain。
        var early=await Combat(f,Report(first+1,ushort.MaxValue,7));
        Check.Equal(LocalDungeonCombatStatus.Deferred,((LocalDungeonCombatOutcome)early.Outcome!).Result);
        f.Apply(early);
        await Kill(f,first);
        foreach(ushort actor in f.Run.PendingBossCleanup.Keys.Order().ToArray())
        {
            var drained=await CombatAny(f,new LocalDungeonDrainCleanupCommand(f.Run.RunId,actor));
            Check.Equal(LocalDungeonCombatStatus.Accepted,drained.Result);
        }
        Check.True(f.Run.PendingBossCleanup.IsEmpty);
        Check.True(f.Run.DungeonCleared);
    }
    private static async Task ScriptedClearSettlement()
    {
        // 3260 黄金矿洞 map70107：房间 [monster team]=0，只有一个友方 NPC 66417，没有
        // 可击杀目标。加载即清房通关，客户端不发 C117 —— 服务端用 actor=0 合成确认。
        var emptyRoom=new LocalDungeonRoom(1,0,70107,[new(66417,70,0){BlocksRoom=false}]);
        var f=await Seed("scripted-clear-room",emptyRoom);
        f.Run=f.Run with {Definition=f.Run.Definition! with {Id=3260,MazeIndex=1,BossX=1,BossY=0},
            Visited=ImmutableHashSet.Create(((byte)1,(byte)0)),InitializedRooms=ImmutableHashSet.Create(((byte)1,(byte)0)),
            DungeonCleared=true,ClearElapsedMilliseconds=1234};
        Check.True(LocalDungeonSettlementRules.ScriptedClearSupported(f.Run));
        // 有阻塞 spawn 的房间不算剧本清场（必须先杀掉）。
        f.Run=f.Run with {Room=emptyRoom with {Monsters=[new(66417,70,0){BlocksRoom=true}]}};
        Check.True(!LocalDungeonSettlementRules.ScriptedClearSupported(f.Run));
        // 有死亡记录的房间走正常 Boss 确认路径。
        f.Run=f.Run with {Room=emptyRoom,DeadActors=ImmutableHashSet.Create((ushort)402)};
        Check.True(!LocalDungeonSettlementRules.ScriptedClearSupported(f.Run));
        f.Run=f.Run with {DeadActors=ImmutableHashSet<ushort>.Empty};
        // actor=0 的确认只在"本房没有任何阻塞 spawn"时被接受。
        var owner=f.Account.Selected!.Id;
        static byte[] Confirmation(ushort owner,ushort actor)
        {
            var body=new byte[39];
            BinaryPrimitives.WriteUInt16LittleEndian(body,owner);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),actor);
            return body;
        }
        var target=LocalDungeonSettlementRules.ConfirmationTarget(f.Account,f.Assets,f.Run,
            new LocalDungeonBossConfirmationCommand(0,owner,Confirmation(owner,0).ToImmutableArray()));
        Check.Equal((byte)3,target.Type);
        Check.Throws<InvalidDataException>(()=>LocalDungeonSettlementRules.ConfirmationTarget(f.Account,f.Assets,
            f.Run with {Room=emptyRoom with {Monsters=[new(66417,70,0){BlocksRoom=true}]}},
            new LocalDungeonBossConfirmationCommand(0,owner,Confirmation(owner,0).ToImmutableArray())));
        // 结算证明：actor=0 + 无阻塞 spawn + 无死亡 → 允许生成 entry，BossActor 为 0。
        var input=LocalDungeonSettlementRules.Proof(f.Account,f.Assets,f.Run,0,Confirmation(owner,0).ToImmutableArray());
        Check.Equal((ushort)0,input.BossActor);
        Check.Equal(3260U,input.Dungeon);
        // 有死亡的房间不能用 actor=0 蒙混结算。
        Check.Throws<InvalidDataException>(()=>LocalDungeonSettlementRules.Proof(f.Account,f.Assets,
            f.Run with {DeadActors=ImmutableHashSet.Create((ushort)402)},0,Confirmation(owner,0).ToImmutableArray()));
        // 格兰迪发电站 104 map76617：唯一阻塞怪是 Type0 61273 + 电影销毁 movie2521。
        // 它的电影销毁收据就是通关事实，确认目标用这只怪自己（不是 actor 0）。
        var movieRule=new LocalDungeonCinematicDestroyRule(0,2521,null,new string('A',64));
        var movieRoom=new LocalDungeonRoom(1,0,76617,[new(61273,70,0)]){CinematicDestroys=[movieRule]};
        var movie=await Seed("movie-type0-boss",movieRoom);
        movie.Run=movie.Run with {Definition=movie.Run.Definition! with {Id=104,MazeIndex=1,BossX=1,BossY=0},
            Visited=ImmutableHashSet.Create(((byte)1,(byte)0)),InitializedRooms=ImmutableHashSet.Create(((byte)1,(byte)0)),
            DungeonCleared=true,ClearElapsedMilliseconds=99};
        Check.True(LocalDungeonSettlementRules.ScriptedSettlementActor(movie.Run) is null);
        ushort movieActor=LocalDungeonNavigation.ActorBase(movie.Run with {Room=movieRoom});
        movie.Run=movie.Run with {DeadActors=ImmutableHashSet.Create(movieActor)};
        Check.Equal(movieActor,LocalDungeonSettlementRules.ScriptedSettlementActor(movie.Run));
        // 普通终点没有电影销毁规则时，阻塞怪全灭同样使用真实死亡演员。
        movie.Run=movie.Run with {Room=movieRoom with {CinematicDestroys=[]}};
        Check.Equal(movieActor,LocalDungeonSettlementRules.ScriptedSettlementActor(movie.Run));
    }
    private static async Task DungeonClearEvidenceRules()
    {
        // I-0057 通关用假 Boss：75100 是「地下城通关用_自爆BOSS(假Boss)」，Type 仍是
        // 普通怪、独自占 Boss 房，客户端不把它当 Boss 也不发 C117。它的普通击杀收据
        // 就是通关事实，没有这条判定会一直卡在 DungeonCleared=false。
        var fakeRoom=new LocalDungeonRoom(0,0,76387,[new(75100,70,0)]);
        var fake=await Seed("fake-boss-clear",fakeRoom);
        fake.Run=fake.Run with {Definition=fake.Run.Definition! with {Id=53,MazeIndex=2,BossX=0,BossY=0},
            Visited=ImmutableHashSet.Create(((byte)0,(byte)0)),InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        ushort fakeActor=LocalDungeonNavigation.ActorBase(fake.Run with {Room=fakeRoom});
        await Kill(fake,fakeActor);
        Check.True(fake.Run.DungeonCleared);
        // I-0051 剧情清图 Boss 房：全 Type0，结束电影销毁后按脚本清场通关。
        // 电影销毁本身要过 CinematicDestroy.Prepare 的任务/资源校验，这里只测判定层。
        var scriptedRoom=new LocalDungeonRoom(0,0,76317,[new(65235,70,0)])
            {CinematicDestroys=[new(0,2521,null,new string('A',64))]};
        var scriptedDefinition=new LocalDungeonDefinition(3343,70,1,0,0,scriptedRoom){ResourceHash=new('A',64)};
        ushort scriptedFirst=LocalDungeonNavigation.ActorBase(
            new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,2,[3343],scriptedDefinition){Room=scriptedRoom});
        var scriptedState=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,2,[3343],scriptedDefinition)
            {Room=scriptedRoom,DeadActors=ImmutableHashSet.Create(scriptedFirst)};
        Check.True(LocalDungeonCombatRules.DungeonClearEvidence(scriptedState,scriptedRoom,cinematic:true));
        // 演员也可能先被玩家打死，全灭即通关；还活着时不算。
        Check.True(LocalDungeonCombatRules.DungeonClearEvidence(scriptedState,scriptedRoom,cinematic:false));
        Check.True(!LocalDungeonCombatRules.DungeonClearEvidence(scriptedState with {DeadActors=[]},scriptedRoom,cinematic:false));
        // 普通中间房全灭仅清房，不能结算整局。
        var ordinaryRoom=new LocalDungeonRoom(0,0,70001,[new(61175,70,0)]);
        var ordinary=await Seed("ordinary-no-boss",ordinaryRoom);
        ordinary.Run=ordinary.Run with {Definition=ordinary.Run.Definition! with {Id=3000,MazeIndex=1,BossX=1,BossY=0,
            Rooms=[ordinaryRoom,new(1,0,70002,[new(111,70,3)])]},
            Visited=ImmutableHashSet.Create(((byte)0,(byte)0)),InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        await Kill(ordinary,LocalDungeonNavigation.ActorBase(ordinary.Run with {Room=ordinaryRoom}));
        Check.True(!ordinary.Run.DungeonCleared);
    }
    private static async Task PalaceOfLoadEndingBossCleanup()
    {
        // 按 23:54 的 C117/C39 顺序重放。由真实 PVF 选择迷宫和生成行，不能用任务号构造副本。
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalQuestCatalog(resources);catalog.Prepare();
        var quest=catalog.Get(3190)!;
        var dungeon=new LocalDungeonCatalog(resources,catalog).PreparedDefinitions()
            .Single(d=>d.QuestConnections.Contains(quest.Id)&&quest.DestinationDungeons.Contains((int)d.Id));
        var room=dungeon.Rooms.Single(r=>r.MapId==quest.Data.Single());
        Check.Equal(15u,dungeon.Id);Check.Equal(57979u,room.MapId);Check.True(dungeon.IsBossRoom(room));
        Check.True(room.Monsters[10] is {Dummy:true,Code:63821});
        var f=await Seed("palace-of-load",room,quests:new LocalGameplayRulesTests.QuestCatalog(catalog.Get(3189)!,quest),dungeonId:dungeon.Id);
        var c=f.Account.Selected!;
        var character=c with {Level=23,Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with
            {Active=c.Gameplay.Quests.Active.Remove(3189),Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(3189,1)}}};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,character,f.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        f.Run=f.Run with {Definition=dungeon,Gate=185,RewardLevel=23,
            Visited=dungeon.Rooms.Select(r=>(r.X,r.Y)).ToImmutableHashSet(),
            InitializedRooms=dungeon.Rooms.Select(r=>(r.X,r.Y)).ToImmutableHashSet()};
        ushort first=LocalDungeonNavigation.ActorBase(f.Run);
        ushort Actor(int i)=>checked((ushort)(first+i));
        var ending=Report(Actor(11),ushort.MaxValue,7);
        var queued=f.Run with {PendingBossCleanup=new[]{10,11,12}.ToImmutableDictionary(Actor,
            i=>new LocalDungeonPendingCleanup(room.X,room.Y,room.MapId,Report(Actor(i),ushort.MaxValue,7).CompleteBody))};
        Check.True(LocalDungeonCombatRules.PendingCleanupOrder(queued).SequenceEqual(new[]{Actor(11),Actor(10),Actor(12)}));
        Check.True(LocalDungeonCombatRules.IsCinematicBossCleanup(ending,room,11,dungeon.Id));
        Check.True(!LocalDungeonCombatRules.IsCinematicBossCleanup(ending,room,11,quest.Id));
        Check.True(!LocalDungeonCombatRules.IsCinematicBossCleanup(ending,room with {MapId=57980},11,dungeon.Id));
        Check.True(!LocalDungeonCombatRules.IsCinematicBossCleanup(Report(Actor(11),c.Id,7),room,11,dungeon.Id));
        Check.True(!LocalDungeonCombatRules.IsCinematicBossCleanup(Report(Actor(11),ushort.MaxValue,6),room,11,dungeon.Id));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.CommittedCleanupBoss(f.Account,f.Assets,f.Run,room,
            cleanupActor:Actor(11),endingReport:ending));
        async Task Hit(LocalDungeonDeathCommand report,LocalDungeonCombatStatus expected=LocalDungeonCombatStatus.Accepted)
        {
            var outcome=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,report)).Outcome!;
            Check.True(outcome.Result==expected,$"Actor {report.ActorKey} {outcome.Result} {outcome.Reason}");
        }
        Task Companion(int index,ushort helper)=>Hit(Report(Actor(index),ushort.MaxValue,0,(0xF111,helper,299,1,0)));
        await Kill(f,Actor(0));
        Check.Equal(LocalDungeonSettlementStatus.PendingConfirmation,(await Execute(f,Confirmation(Actor(4),c.Id))).Result);
        await Kill(f,Actor(4));await Kill(f,Actor(2));
        await Companion(3,407);await Companion(5,407);
        Check.Equal(LocalDungeonSettlementStatus.PendingConfirmation,(await Execute(f,Confirmation(Actor(9),c.Id))).Result);
        await Companion(9,408);await Companion(7,408);await Companion(1,408);
        await Hit(Report(Actor(12),ushort.MaxValue,7),LocalDungeonCombatStatus.Deferred);
        await Hit(ending);
        var executor=new LocalDungeonCombatExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),new FoundationExecutor(),true);
        var drain=await executor.ExecuteAsync(new LocalDungeonDrainCleanupCommand(f.Run.RunId,Actor(12)),f.Context,default);
        Check.Equal(LocalDungeonCombatStatus.Accepted,((LocalDungeonCombatOutcome)f.Apply(drain).Outcome!).Result);
        await Hit(Report(Actor(10),ushort.MaxValue,7));
        Check.True(f.Run.PendingBossCleanup.IsEmpty&&!f.Run.DungeonCleared);
        await Companion(8,407);await Companion(6,407);
        Check.True(f.Run.DungeonCleared);
        foreach(int index in new[]{10,11,12})
        {
            var death=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,room,Actor(index));
            Check.Equal(0u,death.ExperienceAward);Check.True(death.Drops.IsEmpty);
        }
        Check.Equal(0u,f.Account.Selected!.Gameplay.Quests.Active[quest.Id].Remaining.Single());
        LocalQuestsRules.RequireCompletedDungeonObjective(f.Account.Selected,f.Assets,quest,f.Quests,f.Run,f.Account);
        var entered=await Execute(f,new LocalDungeonTryConfirmPendingCommand());
        Check.True(entered.Result==LocalDungeonSettlementStatus.Entered,entered.Reason??entered.Result.ToString());
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play())).Result);
        var claims=new LocalQuestsExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,new FoundationExecutor());
        async Task Quest(SessionCommand cmd,LocalGameplayStatus expected)
        {
            var result=(LocalGameplayOutcome)f.Apply(await claims.ExecuteAsync(cmd,f.Context,default)).Outcome!;
            Check.True(result.Result==expected,$"{cmd} {result.Result} {result.Reason}");
        }
        await Quest(new LocalQuestTriggerCommand(quest.Id,0,0),LocalGameplayStatus.Progressed);
        await Quest(new LocalQuestCompleteCommand(quest.Id),LocalGameplayStatus.Completed);
        Check.True(f.Account.Selected!.Gameplay.Quests.Cleared.ContainsKey(quest.Id));
        Check.True(LocalQuestsRules.AcceptanceIssue(f.Account.Selected,catalog.Get(3191)!,catalog) is null);
        var claimed=f.Assets;
        await Quest(new LocalQuestCompleteCommand(quest.Id),LocalGameplayStatus.Completed);
        Check.True(LocalItemRules.SameAssets(claimed,f.Assets));
    }
    private static async Task PlayerAssistedKillReport()
    {
        // 副本85 尾刀：宠物/召唤/APC 补最后一刀时原生 owner=FFFF，但统计行仍是
        // 当前玩家的 0x0111 行（可能再附 APC / 敌方行）。这类死亡按玩家参与接受，
        // 但不再是玩家击杀，战令战斗证明必须排除它。
        var monster=new LocalDungeonMonster(61175,58,0);
        var playerStatistics=Report(429,ushort.MaxValue,0,(0x0111,2,180,24,0));
        Check.True(LocalDungeonCombatRules.PlayerAssistedKill(playerStatistics,monster,2));
        var mixed=Report(429,ushort.MaxValue,0,(0x0111,2,180,24,0),(0xF111,405,60,8,0));
        Check.True(LocalDungeonCombatRules.PlayerAssistedKill(mixed,monster,2));
        // 首行不是当前玩家的统计行（例如 APC 先手）不接受。
        var apcFirst=Report(429,ushort.MaxValue,0,(0xF111,405,180,24,0));
        Check.True(!LocalDungeonCombatRules.PlayerAssistedKill(apcFirst,monster,2));
        // 尾字节非 0（非普通死亡）不接受。
        Check.True(!LocalDungeonCombatRules.PlayerAssistedKill(Report(429,ushort.MaxValue,7,(0x0111,2,180,24,0)),monster,2));
        // 有归属的报告不需要走这条通道。
        Check.True(!LocalDungeonCombatRules.PlayerAssistedKill(Report(429,2,0,(0x0111,2,180,24,0)),monster,2));
        // Type3 Boss / 剧情终点的 AIC 击杀（owner=FFFF + 玩家统计行）不能被当成
        // 助手尾刀放行，否则会绕过剧情终点合同。
        Check.True(!LocalDungeonCombatRules.PlayerAssistedKill(playerStatistics,new LocalDungeonMonster(2004,32,3),2));
        // 读回/结算复核路径必须用玩家角色 id 而不是怪物 actor id 放行：owner=FFFF 的
        // 助手尾刀提交成功后，结算死亡复核曾拿 actor 当玩家 uid → 永远拒绝（I-0127，
        // 恐怖的信息地 312 map76918 actor1369）。这里只验证"提交→读回"这条链路：
        // 只有一个普通怪的终点同样可使用已提交的玩家助攻死亡。
        var room=new LocalDungeonRoom(0,0,901,[new LocalDungeonMonster(65740,90,0)]);
        var f=await Seed("dungeon-assisted-kill-settlement",room);
        var owner=f.Account.Selected!.Id;
        var effect=await Combat(f,Report(402,ushort.MaxValue,0,(0x0111,owner,180,24,0)));
        var outcome=(LocalDungeonCombatOutcome)f.Apply(effect).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted,outcome.Result);
        Check.True(f.Run.DungeonCleared);
        Check.True(LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,room,402).DungeonCleared);
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Confirmation(402,owner))).Result);
    }
}
