using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalGuildScrollTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("C507 guild purification scrolls action 167 real PVF, cooldown, gate cap and shared rollback",Scrolls);
    }
    private sealed class Memory(LocalGuildState source):ILocalGuildStore
    {
        public LocalGuildState Load()=>source;
        public void Save(LocalGuildState state)=>throw new InvalidOperationException("Scroll must not write the guild file");
    }
    private sealed class Other:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult("Other"));
    }

    private static async Task Scrolls()
    {
        using(var config=EffectiveConfiguration.Load(Program.Root))
        using(var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath))
        {
            var index=provider.ReadIndex("stackable",1024*1024).Entries;
            for(uint id=10161078;id<=10161083;id++)
            {
                string script=provider.ReadText(index[id],32768);
                Check.True(script.Contains($"[guild dungeon clear count]` {LocalGuildScrollExecutor.Gate(id)} 0 1"));
                Check.True(script.Contains("[guildmember]")&&script.Contains("[village]")&&script.Contains("[waste]"));
            }
            Check.Equal(0u,LocalGuildScrollExecutor.Gate(10310216));
        }
        var gate=new LocalGuildDungeon{Scrolls=new Dictionary<uint,int>{{8500,99}}};
        Check.Equal(33,gate.Gauge(8500));Check.True(!gate.Open(8504));
        gate.Wins[8500]=1;
        Check.Equal(67,gate.Gauge(8500));Check.True(gate.Open(8504));

        await using var f=await ActivityFixture.New("guild-scroll",(store,inner,clock)=>new LocalGuildScrollExecutor(store,inner,clock));
        var templates=new ActivityFixture.Templates(_=>false);
        var item=templates.Get(10161083)! with {FirstBagSlot=65,LastBagSlot=120};
        var grant=LocalAssetMutations.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(item,3,f.Time.Now));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,grant,default))
        {write.Commit();await f.Reseed(write.ProposedAccount);}
        LocalItemAsset Row()=>LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==10161083);
        ushort slot=Row().Slot;
        var guild=new LocalGuild{Id=35,Name="scroll",CreatedAt=99};
        var service=new LocalGuildService(new Memory(new(){Guilds=[guild]}),null,NullLogger.Instance,f.Time);
        await service.RestoreScrollsAsync(f.Store,default);
        IFrameHandler Handler(LocalGuildService instance)=>instance.ScrollRoutes([new(
            new(TransportKind.Game,PacketDirection.ClientToServer,1,507),new Other())]).Single().Value;
        var handler=Handler(service);
        async Task<string> Send(ushort seq,uint action=167,uint arg=0)
        {
            f.Frames.Clear();
            var body=new PacketWriter().U16(slot).U8(0).U32(0).U32(action).U32(arg).U32(0).Bytes();
            var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,507,seq,body),
                TransportKind.Game,PacketDirection.ClientToServer);
            return (await handler.HandleAsync(request,f.Context,default)).Outcome;
        }
        Check.Equal("Other",await Send(1,220));
        Check.Equal("LocalGuildScrollRejected",await Send(2));
        guild.Members.Add(new(){Id=f.Account.Selected!.Id});
        Check.Equal("LocalGuildScrollRejected",await Send(3,arg:1));
        Check.Equal("LocalGuildScrollApplied",await Send(4));
        Check.True(f.Frames.Select(x=>x.Opcode).SequenceEqual(new ushort[]{507,14,731}));
        Check.Equal(1u,BitConverter.ToUInt32(f.Frames[2].Body,21));Check.Equal(2u,Row().Count);
        Check.Equal("LocalGuildScrollRejected",await Send(5));
        f.Time.Now=f.Time.Now.AddSeconds(1);
        Check.Equal("LocalGuildScrollRejected",await Send(4));
        Check.Equal("LocalGuildScrollApplied",await Send(6));
        Check.Equal(1u,Row().Count);Check.Equal(2,guild.Dungeon.Gauge(8500));
        Check.Equal(0u,guild.Dungeon.MonthlyClears);Check.True(guild.Dungeon.Wins.Count==0);
        var remove=LocalAssetMutations.PlanChange(f.Account,f.Assets,[new(Row().InstanceId,1,Row())],[],new());
        using(var cancel=await f.Store.PrepareGuildScrollAsync(f.Account,f.Assets,remove,new(35,99,8500,2),
            f.Time.Now.AddMinutes(1).ToUnixTimeMilliseconds(),default)){}
        Check.Equal(2,(await f.Store.ReadGuildScrollsAsync(default)).Single().Count);
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
        var cold=new LocalGuild{Id=35,CreatedAt=99,Name="scroll",Members=guild.Members};
        var restart=new LocalGuildService(new Memory(new(){Guilds=[cold]}),null,NullLogger.Instance,f.Time);
        await restart.RestoreScrollsAsync(f.Store,default);
        Check.Equal(2,cold.Dungeon.Gauge(8500));handler=Handler(restart);
        cold.Dungeon.Wins[8500]=65;
        f.Time.Now=f.Time.Now.AddSeconds(2);
        Check.Equal("LocalGuildScrollRejected",await Send(7));Check.Equal(1u,Row().Count);
        cold.CreatedAt=100;
        await restart.RestoreScrollsAsync(f.Store,default);Check.Equal(65,cold.Dungeon.Gauge(8500));
    }
}
