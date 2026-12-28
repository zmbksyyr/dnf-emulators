using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    internal static async Task AeternaBattle()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var towns=new LocalTownRoutes(resources);
        var catalog=new LocalDungeonCatalog(resources);
        var world=catalog.Expedition;
        for(byte area=0;area<=54;area++)
        {
            var zone=world.Field(area);
            foreach(var target in zone.Points.Where(x=>x.Target is not null).DistinctBy(x=>x.Target!.Group))
            {
                var map=world.Arena(area,target);
                Check.True(map.Rooms.Any(r=>map.IsBossRoom(r)&&r.Monsters.Length>0),$"Empty Aeterna target {area}/{target.Target!.Group}");
            }
        }
        var f=await StormFixture("aeterna-field");
        var c=f.Account.Selected!;
        var hero=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with
            {Cleared=c.Gameplay.Quests.Cleared.SetItem(8751,1)}}};
        using(var change=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,hero,f.Assets,default))
        {change.Commit();f.Account=change.ProposedAccount;f.Assets=change.ProposedAssets;}
        hero=f.Account.Selected! with {Town=47,Area=2,X=320,Y=220,Revision=f.Account.Selected.Revision+1};
        using(var position=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=hero,Characters=[hero]},false,default))
        {position.Commit();f.Account=position.Proposed;f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);}
        f.Run=LocalDungeonState.Empty;
        var executor=new LocalDungeonExecutor(f.Store,towns,catalog,new FoundationExecutor(),f.Store,f.Quests,true);
        async Task<LocalDungeonOutcome> Dungeon(SessionCommand command)
            =>(LocalDungeonOutcome)f.Apply(await executor.ExecuteAsync(command,f.Context,default)).Outcome!;
        var field=world.Field(2);
        var point=field.Points.First(p=>p.Target is {RequiredLevel:<=1});
        var arena=world.Arena(2,point);
        var items=new LocalPvfItemTemplates(resources);
        var drops=new LocalDungeonDropCatalog(resources,items);drops.Prepare([arena]);
        // 世界材料目录只认普通副本，永恒大陆不能因此让击杀被拒，否则怪物留下白色尸体。
        var materials=new LocalAwakeningMaterialDropCatalog(resources,items);
        materials.Prepare([StormLaneTests.Catalog().GetForCharacter(182,100000003,hero with {Gameplay=hero.Gameplay with
            {Quests=hero.Gameplay.Quests with {Cleared=hero.Gameplay.Quests.Cleared.SetItem(12172,1)}}},0,[],4,0)!]);
        var combat=new LocalDungeonCombatExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),
            new FoundationExecutor(),true,drops,questItems:items.Get,materialDrops:materials,enableServerQuestDropRolls:true);
        var enter=new LocalDungeonEnterCommand(arena.Id,true,0){Difficulty=arena.Difficulty};
        Check.Equal(LocalDungeonStatus.Rejected,(await Dungeon(enter)).Result);
        var started=await Dungeon(enter with {AeternaEntry=arena});
        Check.True(started.Result==LocalDungeonStatus.EntryStarted,started.Reason??"Aeterna field not admitted");
        Check.Equal((ushort)152,f.Account.Selected!.Gameplay.Progression.Fatigue);
        Check.Equal(LocalDungeonStatus.Loaded,(await Dungeon(new LocalDungeonLoadedCommand())).Result);
        Check.Equal(LocalDungeonStatus.RoomStarted,(await Dungeon(new LocalDungeonMoveCommand(arena.BossX,arena.BossY))).Result);
        Check.Equal(LocalDungeonStatus.Loaded,(await Dungeon(new LocalDungeonLoadedCommand())).Result);
        ushort first=LocalDungeonNavigation.ActorBase(f.Run);
        for(int i=0;i<arena.Rooms.Single(arena.IsBossRoom).Monsters.Length;i++)
        {
            var kill=await combat.ExecuteAsync(Death((ushort)(first+i),hero.Id),f.Context,default);
            Check.True(kill.Prepared is not null,((LocalDungeonCombatOutcome?)kill.Outcome)?.Reason??"Field kill rejected");
            f.Apply(kill);
        }
        Check.True(f.Run.DungeonCleared);
        var cards=new LocalDungeonCardRewardCatalog(resources,items);
        // 普通、困难首领的专属掉落。
        foreach(var (area,group,item,count) in new (byte,int,uint,int)[]{(5,104,490019276,2),(5,105,490019980,1)})
        {
            var target=Enumerable.Range(0,64).Select(_=>world.Field(area)).SelectMany(z=>z.Points).FirstOrDefault(p=>p.Target?.Group==group);
            Check.True(target is not null,"Missing boss group "+group);
            var lair=world.Arena(area,target!);
            var room=lair.Rooms.Single(lair.IsBossRoom);
            var run=f.Run with {Definition=lair,Room=room,RunId=Guid.NewGuid()};
            var rewards=drops.Plan(run,LocalDungeonNavigation.ActorBase(run),room.Monsters[0],f.Account.Selected!).Rewards;
            Check.True(rewards.Where(r=>r.Template?.TemplateId==item).Sum(r=>Math.Max(1,(int)r.StackCount))==count,
                $"{group}/{room.Monsters[0].Code}: "+string.Join(',',rewards.Select(r=>r.Template?.TemplateId+"x"+r.StackCount)));
            Check.True(!LocalAwakeningMaterialDropRules.Eligible(run,room.Monsters[0]));
            // 普通首领发免费牌，困难首领由 PVF 关闭。
            Check.Equal(group==105,lair.DisableClearReward);
            if(group==104)
            {
                cards.Prepare();
                var card=cards.Plan(run with {Phase=LocalDungeonPhase.Ready},4,0,f.Account.Selected!,null);
                Check.True(card.Gold>0,"Normal boss card has no gold");
            }
        }
        var cold=await new SqliteStateStore(f.Path).ReadAssetsAsync(f.Account,default);
        var victory=cold.Receipts.Single(x=>x.Key.StartsWith(LocalAeternaEncounter.ClearPrefix,StringComparison.Ordinal)).Value;
        Check.Equal((point.Target!.Experience,point.Target.Group),LocalAeternaEncounter.Victory(victory.Result));
        var settled=await Execute(f,Confirmation(LocalDungeonNavigation.ActorBase(f.Run),hero.Id));
        Check.True(settled.Result==LocalDungeonSettlementStatus.Entered,settled.Reason??"Field battle confirmation");
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play())).Result);
        Check.Equal(LocalDungeonSettlementStatus.Exited,(await Execute(f,new LocalDungeonSettlementExitCommand(1,2,[1,2]))).Result);
        Check.Equal((ushort)47,f.Account.Selected!.Town);
    }

    private sealed record AeternaSeed:SessionCommand;
    private sealed record AeternaSeeded(ImmutableArray<IModuleState> StateChanges):IModuleOutcome{public string Status=>"Seeded";}
    private sealed class AeternaSession(Fixture f,ICommandExecutor inner):ICommandExecutor
    {
        public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is LocalAeternaVisitCommand?new("Aeterna",new LocalAeternaOutcome(true,f.Account,new(){Level=50}))
                :command is AeternaSeed?new("Seeded",new AeternaSeeded([f.Account,f.Assets,f.Run]))
                :f.Apply(await inner.ExecuteAsync(command,f.Context,token));
    }
    private sealed class AeternaTown:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)=>new(new RouteResult("Town"));
    }

    // 真实 C1858 路由：拒绝必须说明原因并重发怪物；放行必须先切加载场景（N27）再发 N28/N29。
    internal static async Task AeternaEntryRoute()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var catalog=new LocalDungeonCatalog(resources);
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            var boss=await Visit(5,836,383);
            Check.True(boss.Frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{2015,2013,2014,2016,2017,2019,2020}));
            Check.True(boss.Frames.Single(p=>p.Opcode==2015).Body is [50,..]&&boss.Frames.Single(p=>p.Opcode==2015).Body.Length==105);
            var denied=await boss.Attack(0);
            Check.Equal("LocalAeternaRejected",denied.Outcome);
            Check.True(boss.Frames.Select(p=>(p.Class,p.Opcode)).SequenceEqual(
                [((byte)1,(ushort)1858),((byte)0,LocalServerNoticePackets.Opcode),((byte)0,(ushort)2013),((byte)0,(ushort)2014)]));
            Check.True(boss.Fixture.Run.Phase!=LocalDungeonPhase.Loading);

            var beach=await Visit(2,320,220);
            var list=beach.Frames.Last(p=>p.Opcode==2013).Body;
            int target=Enumerable.Range(0,25).First(i=>BitConverter.ToInt32(list,8+41*i+8)==1);
            var entered=await beach.Attack(target);
            Check.True(entered.Outcome=="LocalAeternaEntered",entered.Detail??entered.Outcome);
            var order=beach.Frames.Where(p=>p.Class==0).Select(p=>p.Opcode).ToList();
            Check.Equal((ushort)1858,beach.Frames[0].Opcode);Check.Equal((byte)1,beach.Frames[0].Body[0]);
            Check.Equal(1,order.Count(op=>op==27));
            Check.True(order.IndexOf(27)<order.IndexOf(28)&&order.IndexOf(28)<order.IndexOf(29));
            Check.Equal(LocalDungeonPhase.Loading,beach.Fixture.Run.Phase);
            // 入场的怪物当场从地图移走，回城重发时不再出现。
            Check.Equal(0,BitConverter.ToInt32(beach.Frames.First(p=>p.Opcode==2013).Body,8+41*target+8));
        }
        finally{NativeGameCodec.Enabled=previous;}

        async Task<(Fixture Fixture,List<WirePacket> Frames,Func<int,Task<RouteResult>> Attack)> Visit(byte area,ushort x,ushort y)
        {
            var f=await StormFixture("aeterna-route-"+area);
            var c=f.Account.Selected!;
            var hero=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.SetItem(8751,1)}}};
            using(var change=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,hero,f.Assets,default))
            {change.Commit();f.Account=change.ProposedAccount;f.Assets=change.ProposedAssets;}
            hero=f.Account.Selected! with {Town=47,Area=area,X=x,Y=y,Revision=f.Account.Selected.Revision+1};
            using(var position=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=hero,Characters=[hero]},false,default))
            {position.Commit();f.Account=position.Proposed;f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);}
            f.Account=f.Account with {Phase=LocalEntryPhase.TownReady};
            f.Run=LocalDungeonState.Empty;
            var session=new GameSession(4,new AeternaSession(f,new LocalDungeonExecutor(f.Store,new LocalTownRoutes(resources),catalog,
                new FoundationExecutor(),f.Store,f.Quests,true)));
            await session.SubmitAsync(new AeternaSeed());
            var frames=new List<WirePacket>();
            var context=new RouteContext(session,(raw,_)=>
            {
                frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask){ChannelId=LocalChannelCatalog.AeternaId};
            var sync=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,120);
            var routes=LocalAeternaModule.Routes([new(sync,new AeternaTown())],catalog).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
            WirePacket Packet(ushort op,byte[] body)=>PacketCodec.Decode(
                PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,1,body),TransportKind.Game,PacketDirection.ClientToServer) with {Body=body};
            await routes[120].HandleAsync(Packet(120,[]),context,default);
            return (f,frames,async id=>
            {
                frames.Clear();
                return await routes[1858].HandleAsync(Packet(1858,[..new byte[13],..BitConverter.GetBytes(id)]),context,default);
            });
        }
    }
}
