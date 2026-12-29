using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using Fixture=Serve100.Tests.QuestCinematicTests.Fixture;

namespace Serve100.Tests;

internal static partial class TitleQuestTests
{
    private static LocalDungeonDefinition DimensionDungeon(PvfResourceProvider pvf)
    {
        var dungeons=pvf.ReadIndex("dungeon",1048576).Entries;
        var maps=pvf.ReadIndex("map",1048576).Entries;
        var monsters=pvf.ReadIndex("monster",1048576).Entries;
        return LocalDungeonCatalog.ParseDefinition(7100,pvf.ReadText(dungeons[7100],1048576),
            id=>pvf.ReadText(maps[id],1048576),id=>monsters.ContainsKey(id))!;
    }

    private static async Task DimensionCoinLimit()
    {
        using var pvf=TitleResources();
        var rules=LocalTitleBookCatalog.Load(pvf);
        var rule=rules.Single(r=>r.RequiresDimensionCoins);
        Check.Equal(6555u,rule.Quest);
        var dungeon=DimensionDungeon(pvf);
        Check.Equal((byte)8,dungeon.DimensionCoinLimit);
        var executor=new Executor();await using var session=new GameSession(8,executor);
        var f=await Fixture.Create("title-dimension-coins",session.Id);
        executor.Inner=new LocalTitleQuestExecutor(f.Store,new LocalRevivalExecutor(f.Store,new FoundationExecutor()),()=>rules);
        var coins=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Coin:20-f.Assets.Coin));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected! with {Level=100},coins,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        ushort id=f.Account.Selected!.Id;
        async Task Play(byte members,uint startCycle,bool earned)
        {
            var run=Battle(f.Account) with {Definition=dungeon,Room=dungeon.Start,DeathCycle=startCycle,PartyMemberCount=members};
            await session.SubmitAsync(new SetScene(f.Account,f.Assets,run));
            for(uint i=startCycle+1;i<=8;i++)
            {
                long balance=f.Assets.Coin;
                Check.Equal("Dead",(await session.SubmitAsync(new LocalPlayerDeathCommand(300,200,0))).Status);
                Check.Equal("Revived",(await session.SubmitAsync(new LocalCoinRevivalCommand(id))).Status);
                Check.Equal("Replay",(await session.SubmitAsync(new LocalCoinRevivalCommand(id))).Status);
                f.Sync(session);
                Check.Equal(balance-1,f.Assets.Coin);
                Check.Equal((ushort)(earned&&i==8?0:1),LocalTitleQuestRules.Remaining(f.Account.Selected!,rule));
            }
        }
        await Play(2,0,false);
        await Play(1,7,false);
        await Play(1,0,true);
        await f.Reconnect(Guid.NewGuid());
        Check.Equal((ushort)0,f.Account.Selected!.Gameplay.TitleQuestRemaining![rule.Quest]);
    }

    private static async Task ExplosionEvent()
    {
        using var pvf=TitleResources();
        var rules=LocalTitleBookCatalog.Load(pvf);
        var rule=rules.Single(r=>r.Quest==6561);
        Check.True(rule.EventActors.SequenceEqual([61340u]));
        var dungeon=DimensionDungeon(pvf);
        var room=dungeon.Rooms.Single(r=>r.MapId==53071);
        int index=Array.FindIndex(room.Monsters.ToArray(),m=>m.Code==61340);
        Check.True(index>=0);
        var executor=new Executor();await using var session=new GameSession(8,executor);
        var f=await Fixture.Create("title-explosion",session.Id);
        executor.Inner=new LocalTitleQuestExecutor(f.Store,new FoundationExecutor(),()=>rules);
        await f.Save(f.Account.Selected! with {Level=100});
        var run=Battle(f.Account) with {Definition=dungeon,Room=room,
            InitializedRooms=ImmutableHashSet.Create((room.X,room.Y))};
        var module=new LocalTitleQuestModule(()=>rules);
        var handler=module.Observe([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,33),new EntryReply())]).Single().Value;
        var frames=new List<WirePacket>();
        var context=new RouteContext(session,(bytes,_)=>{
            frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        async Task Send(LocalDungeonState scene,ushort seq,ushort? left)
        {
            frames.Clear();
            await session.SubmitAsync(new SetScene(f.Account,f.Assets,scene));
            var body=new PacketWriter().U16(33).U16(6561).U16(0).Bytes();
            await handler.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,33,seq,false,body,[]),context,default);
            Check.Bytes(left.HasValue?LocalQuestsPackets.Triggered(6561,left.Value):LocalQuestsPackets.Rejected(),frames.First().Body);
            f.Sync(session);
        }
        await Send(run with {Room=dungeon.Start,InitializedRooms=ImmutableHashSet.Create((dungeon.Start.X,dungeon.Start.Y))},1,null);
        await Send(run with {DeadActors=ImmutableHashSet.Create((ushort)(LocalDungeonNavigation.ActorBase(run)+index))},1,null);
        await Send(run with {TitleGmKill=true},1,null);
        await Send(run with {InitializedRooms=[]},1,null);
        await Send(run,1,99);
        var saved=f.Facts();
        await Send(run,1,99);Check.Equal(saved,f.Facts());
        var direct=await session.SubmitAsync(new LocalTitleQuestCommand(rule,1,2));
        Check.True(direct.Outcome is LocalTitleQuestOutcome {Result:LocalGameplayStatus.Rejected});
        await Send(run,2,98);
        await f.Reconnect(Guid.NewGuid());
        Check.Equal((ushort)98,f.Account.Selected!.Gameplay.TitleQuestRemaining![rule.Quest]);
    }
}
