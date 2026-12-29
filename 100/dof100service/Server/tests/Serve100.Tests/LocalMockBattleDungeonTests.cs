using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using static Serve100.Game.MonsterMockBattleCN;

namespace Serve100.Tests;

internal static class LocalMockBattleDungeonTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("EV2532 story, tower and PvP cost, unlock and result evidence",Rules);
        yield return("EV2532 native room index and C16 C37 C39 C46 C72 C42 lifecycle",Replay);
    }

    private static Task Rules()
    {
        var book=new MockBattleBook().EnsureReady(1,100,"勇士",new Random(11));
        Run? Start(int id,MockOpponent? opponent=null)=>LocalMockBattleDungeon.Begin(book,"local",1,FindWorldByIndex(id)!,0,opponent);
        Check.True(Start(0)==null);
        book.Cards[0]=new(3,1,0,0,0);
        book.AttackDeck[3]=new(0,0);
        Check.True(Start(1)==null&&Start(54)==null&&Start(35)==null);
        for(int i=50;i<54;i++)
        {
            var run=Start(i)!;
            Check.True(run.Spawns.All(row=>row.Team==0));
            Check.Throws<InvalidOperationException>(()=>LocalMockBattleDungeon.Settle(book,run,true,101));
            foreach(uint actor in run.EnemyActorIds)run.Down(actor);
            var result=LocalMockBattleDungeon.Settle(book,run,true,101);
            int bonus=i==53?run.World.Hidden.OrdealToken:0;
            Check.Equal(book.OrdealToken+run.World.Beginning.OrdealToken+bonus,result.Book.OrdealToken);
            book=result.Book;
        }
        Check.True(book.OrdealFloor==1&&Start(54)!=null&&book.OrdealStageCleared.All(v=>v==0));
        var repeat=Start(50)!;
        Check.Equal(false,repeat.Down(2001)!.Value);
        var defeat=LocalMockBattleDungeon.Settle(book,repeat,false,107);
        Check.Equal(48,defeat.Book.ActionPoint);
        Check.Equal(0,defeat.Grants.Length);
        var ai=BuildAiOpponent(8,100,1,0,"训练");
        var duel=Start(35,ai)!;
        Check.True(duel.Spawns.Any(row=>row.Team==1)&&duel.Spawns.Any(row=>row.Team==0));
        var loss=LocalMockBattleDungeon.Settle(book,duel,false,111);
        Check.True(loss.Book.ActionPoint==47&&loss.Book.PvpDailyCount==0&&loss.Grants.Length==0&&loss.Book.MonsterCoin==book.MonsterCoin);
        foreach(uint enemy in duel.EnemyActorIds)duel.Down(enemy);
        var win=LocalMockBattleDungeon.Settle(book,duel,true,111);
        Check.True(win.Book.PvpDailyCount==1&&win.Grants.Single()==(EventCoin,5));
        return Task.CompletedTask;
    }

    private sealed class NoDungeons:ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate,byte level)=>[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>null;
    }
    private sealed class Passthrough:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult("other"));
    }

    private static async Task Replay()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        bool patched=pvf.ReadIndex("map",1024*1024).Entries.ContainsKey(Worlds[0].MapId);
        foreach(var world in Worlds)
            Check.True(LocalMockBattleDungeonModule.Available(pvf,world)==patched,$"PVF world {world.Index} / {world.MapId}");
        await using var fixture=await ActivityFixture.New("mock-native",(store,inner,clock)=>
            new LocalMockBattleExecutor(store,store,new ActivityFixture.Templates(_=>false),
                new LocalRevivalExecutor(store,new LocalDungeonExecutor(store,new LocalTeleportTests.Towns(),new NoDungeons(),inner,store)),
                clock.GetUtcNow));
        await fixture.Store.ReloadFestivalCalendarAsync(default);
        ushort[] codes=[16,37,39,42,46,72];
        var routes=LocalMockBattleDungeonModule.Routes(codes.Select(code=>new KeyValuePair<RouteKey,IFrameHandler>(
            new(TransportKind.Game,PacketDirection.ClientToServer,1,code),new Passthrough())),pvf).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        async Task<string> Send(ushort opcode,byte[] body)
        {
            fixture.Frames.Clear();
            var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,5,false,body,[]);
            return (await routes[opcode].HandleAsync(packet,fixture.Context,default)).Outcome;
        }
        byte[] Death(uint victim)
        {
            byte[] body=new byte[74];
            BinaryPrimitives.WriteUInt32LittleEndian(body,victim);
            return body;
        }
        var entry=new byte[25];
        Check.Equal("other",await Send(16,entry));
        BinaryPrimitives.WriteUInt32LittleEndian(entry,Worlds[0].DungeonId);
        Check.Equal("LocalMockBattleEntryRejected",await Send(16,entry));
        if(!patched)
        {
            Check.True(!fixture.Frames.Any(f=>f.Opcode is 28 or 29 or 1813));
            return;
        }
        foreach(var body in new[]{LocalMockBattleTests.Body(0,1),LocalMockBattleTests.Body(5)})
            Check.True((await fixture.Session.SubmitAsync(new LocalMockBattleCommand(body))).Outcome is LocalMockBattleOutcome {Accepted:true});
        Check.Equal("LocalMockBattleEntered",await Send(16,entry));
        var frames=fixture.Frames;
        int before=frames.FindIndex(p=>p.Opcode==1813);
        Check.True(before>0&&frames[before+1].Opcode==28&&frames[before+2].Opcode==29);
        var map=frames[before+2].Body;
        Check.Equal(Worlds[0].MapId,BitConverter.ToUInt32(map,14));
        Check.Equal((byte)2,map[18]);
        Check.Equal((ushort)1001,BitConverter.ToUInt16(map,25));
        Check.Equal("LocalMockBattleIgnored",await Send(39,Death(1001)));
        Check.Equal("LocalMockBattleLoaded",await Send(37,new byte[8]));
        Check.Equal("LocalMockBattleUnconfirmed",await Send(46,[1]));
        Check.Equal("LocalMockBattleIgnored",await Send(39,Death(9001)));
        await Send(39,Death(1001));
        await Send(39,Death(1001));
        Check.True(!frames.Any(f=>f.Opcode==31));
        await Send(39,Death(1002));
        Check.Equal(1,frames.Count(f=>f.Opcode==31));
        Check.Equal(460,BitConverter.ToInt32(frames.Single(f=>f.Opcode==1812).Body));
        await Send(39,Death(1002));
        Check.True(!frames.Any(f=>f.Opcode is 31 or 1812));
        Check.Equal("LocalMockBattleResult",await Send(46,[1]));
        Check.True(frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{34,35}));
        Check.Equal("LocalMockBattleIgnored",await Send(46,[1]));
        Check.True(frames.Count==0);
        Check.Equal("LocalMockBattleExitPreview",await Send(72,[2,2,1]));
        Check.Equal("LocalMockBattleReturned",await Send(72,[1,2,1]));
        Check.Bytes([1,1,2],frames[0].Body);
        Check.True(frames.Any(f=>f.Opcode==24)&&fixture.Session.Snapshot.Get<LocalDungeonState>()==LocalDungeonState.Empty);
        Check.Equal("other",await Send(42,[]));
        var persisted=await fixture.Store.ReadMockBattleAsync(fixture.Account,false,default);
        Check.True(persisted.Book.StoryCleared[0]&&persisted.Book.MonsterCoin==460&&persisted.Book.ActiveRun==Guid.Empty);
        Check.Equal("LocalMockBattleEntryRejected",await Send(16,entry));
        await fixture.Session.SubmitAsync(new LocalTownRecoveryConfirmedCommand());
        Check.Equal("LocalMockBattleEntered",await Send(16,entry));
        Check.Equal("LocalMockBattleLoaded",await Send(37,new byte[8]));
        Check.Equal("LocalMockBattleReturned",await Send(42,[]));
        Check.True(!frames.Any(f=>f.Opcode is 31 or 34 or 35 or 1817));
        var abandoned=await fixture.Store.ReadMockBattleAsync(fixture.Account,false,default);
        Check.True(abandoned.Book.ActiveRun==Guid.Empty&&abandoned.Book.MonsterCoin==460&&abandoned.Book.ActionPoint==50);
    }
}
