using System.Collections.Immutable;
using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using P = Serve100.Protocol.LocalGuildPackets;

namespace Serve100.Tests;

internal static class LocalGuildLifecycleTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Guild creation resets promotion and authorization and keeps offline approval",Reset);
        yield return("Guild draft belongs to one selected character and selection generation",Selection);
        yield return("Guild permit survives wrong replies, expires at 60s and is single use",Permit);
        yield return("Guild invitation survives wrong replies, expires at 120s and is single use",Invite);
        yield return("Guild invitation and permit are independent and cancel invalidates pending approval",Independent);
        yield return("Guild permit checks both characters through confirmation and commit",Reselect);
        yield return("Guild direct admission keeps the old application when full and reports the real outcome",DirectAdmission);
        yield return("Guild approval and denial reject wide IDs and preserve applications on failed admission",Decisions);
        yield return("Guild applications retain every row beyond 8192 bytes and bind both region widths",ApplicationKeys);
        yield return("Guild queries preserve padded fields, page boundaries and terminal cursors",Pages);
        yield return("Only an empty or zero-padded cancellation can clear the current draft",CancelShape);
    }

    private sealed record Seed(LocalAccountSnapshot Account,LocalChannelState Channel):SessionCommand;
    private sealed record Boot(Seed Seed):IModuleOutcome
    {
        public string Status=>"Boot";
        public ImmutableArray<IModuleState> StateChanges=>[Seed.Account,Seed.Channel];
    }
    private sealed class Executor:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>ValueTask.FromResult(new CommandEffect("Seed",new Boot((Seed)command)));
    }
    private sealed class Clock:TimeProvider
    {
        public long Seconds;
        public override DateTimeOffset GetUtcNow()=>DateTimeOffset.UnixEpoch.AddSeconds(Seconds);
    }
    private sealed class Store:ILocalGuildStore
    {
        public LocalGuildState Data=new();
        public int Saves;
        public LocalGuildState Load()=>Data;
        public void Save(LocalGuildState state){Data=state;Saves++;}
    }
    private static async Task Select(GameSession session,ushort id,string name,long generation,long epoch=1)
    {
        var character=new LocalCharacter(id,0,name,0,100,1,1,new LocalCharacterStats(ImmutableDictionary<string,long>.Empty),38,1,450,234,5,0,"hash");
        await session.SubmitAsync(new Seed(new(session.Account,session.Id,epoch,LocalEntryPhase.TownReady,[character],character),
            new LocalChannelState(LocalChannelKind.Town,true){SelectionGeneration=generation}));
    }

    private sealed class Fixture:IAsyncDisposable
    {
        public readonly GameSession Master=new(8,new Executor()){Account="master"};
        public readonly GameSession Creator=new(8,new Executor()){Account="creator"};
        public readonly GameSession Target=new(8,new Executor()){Account="target"};
        public readonly Store Store=new();
        public readonly Clock Clock=new();
        private readonly LocalPartyWorld _world=new(new LocalPartyOptions{Enabled=true,EnableUdp=false},
            new ServerOptions{Address="127.0.0.1",AdvertisedAddress="127.0.0.1"},NullLogger.Instance);
        private LocalGuildService _service=null!;

        public async Task Start()
        {
            await Register(Master,1,"Tom");
            await Register(Creator,2,"Joe");
            await Register(Target,3,"Eve");
            var (_,error)=new LocalGuildRegistry(Store.Data).Create(new(1,"Tom",Master.Account,0,0,100),"First","",null,1);
            Check.Equal(LocalGuildError.None,error);
            _service=new LocalGuildService(Store,_world,NullLogger.Instance,Clock);
        }
        private async Task Register(GameSession session,ushort actor,string name)
        {
            await Select(session,actor,name,1);
            await _world.RegisterAsync(session,(_,_)=>ValueTask.CompletedTask,new IPEndPoint(IPAddress.Loopback,40000+actor),
                19,session.Account,actor,default);
            await _world.EnterTownAsync(session,new LocalCharacterView(actor,name,0,100,0,1,new byte[92],true,38,1,450,234,5,3),[],default);
        }
        public async Task Send(GameSession sender,ushort opcode,byte[] body,ushort error=0,byte[]? success=null)
        {
            var frames=new List<WirePacket>();
            var context=new RouteContext(sender,(raw,_)=>
            {frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
            var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,123,body),
                TransportKind.Game,PacketDirection.ClientToServer);
            await _service.HandleAsync(request,context,default);
            var ack=frames.Single(p=>p.Class==1&&p.Opcode==opcode&&p.Sequence==123);
            Check.Bytes(error==0?success??P.Ok():P.Fail(error),ack.Body);
            if(error!=0)Check.Equal(1,frames.Count);
        }
        public async Task Draft()
        {
            await Send(Creator,156,Text("Second"));
            await Send(Creator,731,Text("welcome"));
        }
        public async ValueTask DisposeAsync()
        {
            await _world.DisposeAsync();
            await Target.DisposeAsync();
            await Creator.DisposeAsync();
            await Master.DisposeAsync();
        }
    }
    private static byte[] Text(string value)=>new PacketWriter().Block(P.Encode(value)).Bytes();
    private static byte[] To(string name)=>[1,..Text(name)];
    private static byte[] Commit=>[1,0,0,0];
    private static byte[] Application(string guild)=>[..Text(guild),..Text("hello")];
    private static byte[] ExpectedApply(LocalGuild guild,ushort count)
        =>P.Applied(new(guild.Id,guild.Name,guild.Master!.Name,guild.Promotion,guild.JoinMode,count,guild.Level));
    private static void Fill(LocalGuild guild)
    {
        for(ushort id=100;guild.Members.Count<LocalGuildRules.MemberLimit;id++)
            guild.Members.Add(new LocalGuildMember{Id=id,Name="member"+id,Level=100});
    }

    private static async Task DirectAdmission()
    {
        await using var f=new Fixture();await f.Start();
        var first=f.Store.Data.Guilds.Single();
        await f.Send(f.Target,348,Application(first.Name),success:ExpectedApply(first,1));
        var (_,error)=new LocalGuildRegistry(f.Store.Data).Create(new(2,"Joe",f.Creator.Account,0,0,100),"Open","",null,1);
        Check.Equal(LocalGuildError.None,error);
        var open=f.Store.Data.Guilds.Single(g=>g.Name=="Open");
        open.JoinMode=1;Fill(open);
        await f.Send(f.Target,348,Application(open.Name),P.ErrorGeneric);
        Check.Equal(1,f.Store.Saves);Check.True(open.Member(3) is null);
        Check.Equal((ushort)3,first.Applications.Single().Id);
        Check.Equal("hello",first.Applications.Single().Message);
        Check.Equal(0,open.Applications.Count);
        open.Members.RemoveAt(open.Members.Count-1);
        await f.Send(f.Target,348,Application(open.Name),success:ExpectedApply(open,LocalGuildRules.MemberLimit));
        Check.Equal(2,f.Store.Saves);
        Check.Equal(LocalGuildRules.MemberGrade,open.Member(3)!.Grade);
        Check.Equal(0,first.Applications.Count);Check.Equal(0,open.Applications.Count);
    }

    private static async Task Decisions()
    {
        await using var f=new Fixture();await f.Start();
        var guild=f.Store.Data.Guilds.Single();
        await f.Send(f.Target,348,Application(guild.Name),success:ExpectedApply(guild,1));
        await f.Send(f.Master,350,[3,0,1,0,1],P.ErrorGeneric);
        await f.Send(f.Master,351,[3,0,1,0,1,0,0,0],P.ErrorGeneric);
        Check.Equal((ushort)3,guild.Applications.Single().Id);Check.True(guild.Member(3) is null);
        await f.Send(f.Master,351,[3,0,0,0,1,0,0,0],success:P.Decided(3,1));
        Check.Equal(0,guild.Applications.Count);Check.True(guild.Member(3) is null);
        await f.Send(f.Target,348,Application(guild.Name),success:ExpectedApply(guild,1));
        Fill(guild);
        await f.Send(f.Master,350,[3,0,0,0,1],P.ErrorGeneric);
        Check.Equal(3,f.Store.Saves);Check.Equal((ushort)3,guild.Applications.Single().Id);
        Check.True(guild.Member(3) is null);
        guild.Members.RemoveAt(guild.Members.Count-1);
        await f.Send(f.Master,350,[3,0,0,0,1],success:P.Decided(3,1));
        Check.Equal(4,f.Store.Saves);
        Check.Equal(LocalGuildRules.MemberGrade,guild.Member(3)!.Grade);
        Check.Equal(0,guild.Applications.Count);
    }

    private static async Task ApplicationKeys()
    {
        await using var f=new Fixture();await f.Start();
        var guild=f.Store.Data.Guilds.Single();
        await f.Send(f.Target,348,Application(guild.Name),success:ExpectedApply(guild,1));
        foreach(byte[] body in new byte[][]{[3,0,0,0,0],[3,0,0,0,2],[3,0,0,0,1,1]})
            await f.Send(f.Master,350,body,P.ErrorGeneric);
        foreach(byte[] body in new byte[][]{[3,0,0,0,1],[3,0,0,0,2,0,0,0],[3,0,0,0,1,0,1,0],[3,0,0,0,1,0,0,0,1]})
            await f.Send(f.Master,351,body,P.ErrorGeneric);
        Check.Equal(1,f.Store.Saves);Check.Equal((ushort)3,guild.Applications.Single().Id);
        Check.True(guild.Member(3) is null);
        await f.Send(f.Master,351,[3,0,0,0,1,0,0,0,0,0],success:[1,3,0,0,0,1]);
        Check.Equal(2,f.Store.Saves);Check.Equal(0,guild.Applications.Count);
        string message=new('申',LocalGuildRules.MessageMax);
        var registry=new LocalGuildRegistry(f.Store.Data);
        var expected=new PacketWriter().U8(1).U32(101);
        for(ushort id=100;id<=200;id++)
        {
            var name="Name"+id;
            Check.Equal(LocalGuildError.None,registry.Apply(guild.Name,new(id,name,"account"+id,1,2,90),message,0,out _));
            expected.U32(id).Block(P.Encode(name)).U8(1).U8(2).U8(90).U8(0).Block(P.Encode(message)).U32(0).U8(0).U8(1);
        }
        var all=expected.Bytes();Check.True(all.Length>8192);
        await f.Send(f.Master,352,[0,0],success:all);
        await f.Send(f.Master,352,[1],P.ErrorGeneric);
        await f.Send(f.Creator,352,[],success:[1,0,0,0,0]);
        Check.Equal(101,guild.Applications.Count);Check.Equal(2,f.Store.Saves);
    }
    private static async Task Pages()
    {
        await using var f=new Fixture();await f.Start();
        var guild=f.Store.Data.Guilds.Single();
        var row=new P.GuildRow(guild.Id,guild.Name,"Tom","",guild.JoinMode,1,guild.Level);
        await f.Send(f.Master,140,[0,0],P.ErrorGeneric);
        await f.Send(f.Master,140,[0,0,0,0,1],P.ErrorGeneric);
        await f.Send(f.Master,140,new byte[16],success:P.MemberList(140,guild.Id,guild.Name,[new(1,"Tom","",100,0,0,1,true,19,0)]));
        await f.Send(f.Master,139,[],success:new PacketWriter().U8(1).U32(guild.Id).U16(0).Bytes());
        await f.Send(f.Master,141,[0],success:new PacketWriter().U8(1).U32(guild.Id).U16(0).U32(0).Bytes());
        await f.Send(f.Master,141,[1],P.ErrorGeneric);
        await f.Send(f.Creator,139,[],P.ErrorGeneric);
        await f.Send(f.Creator,737,Text("First"),P.ErrorGeneric);
        await f.Send(f.Creator,737,[..Text("First"),0,0,0,0],success:P.Detail(row,LocalGuildRules.MemberLimit));
        var registry=new LocalGuildRegistry(f.Store.Data);
        for(ushort id=100;id<131;id++)
            Check.Equal(LocalGuildError.None,registry.Create(new(id,"Name"+id,"account"+id,0,0,90),"G"+id,"",null,1).Item2);
        var rows=f.Store.Data.Guilds.OrderBy(g=>g.Id)
            .Select(g=>new P.GuildRow(g.Id,g.Name,g.Master!.Name,g.Promotion,g.JoinMode,1,g.Level)).ToArray();
        await f.Send(f.Master,1445,[2,0,0,0,0],P.ErrorGeneric);
        await f.Send(f.Master,1445,[2,0,0,0,0,0,1],P.ErrorGeneric);
        await f.Send(f.Master,1445,[2,0,0,0,0,0,0,0],success:P.BoardList(32,0,rows[..30]));
        await f.Send(f.Master,1445,[2,1,0,0,0,0],success:P.BoardList(32,1,rows[30..]));
        await f.Send(f.Master,1445,[2,255,0,0,0,0],success:[1,32,0,0,0,255,0]);
        await f.Send(f.Master,1445,[2,0,1,0,0,0],P.ErrorGeneric);
        await f.Send(f.Master,1445,[2,255,255,255,255,0],P.ErrorGeneric);
        await f.Send(f.Master,1445,[0,..Text("irst")],success:P.BoardList(1,0,[row]));
        Check.Throws<ProtocolException>(()=>P.BoardList(32,0,rows));
    }
    private static async Task CancelShape()
    {
        await using var f=new Fixture();await f.Start();await f.Draft();
        await f.Send(f.Creator,733,To("offline"));
        await f.Send(f.Creator,735,[0,1],P.ErrorGeneric);
        await f.Send(f.Creator,68,Commit);
        Check.Equal(1,f.Store.Saves);Check.Equal("Second",f.Store.Data.Guilds.Single(g=>g.Member(2)!=null).Name);
        await f.Send(f.Target,156,Text("Third"));
        await f.Send(f.Target,731,Text("welcome"));
        await f.Send(f.Target,733,To("offline"));
        await f.Send(f.Target,735,new byte[16]);
        await f.Send(f.Target,68,Commit,P.ErrorState);
        Check.Equal(1,f.Store.Saves);
    }

    private static async Task Reset()
    {
        await using var f=new Fixture();await f.Start();
        await f.Draft();
        await f.Send(f.Creator,733,To("offline"));
        await f.Send(f.Creator,156,Text("Third"));
        await f.Send(f.Creator,68,Commit,P.ErrorState);
        await f.Send(f.Creator,733,To("offline"),P.ErrorGeneric);
        await f.Send(f.Creator,731,Text("fresh"));
        await f.Send(f.Creator,733,To("offline"));
        await f.Send(f.Creator,68,[0,0,0,0],P.ErrorState);
        Check.Equal(0,f.Store.Saves);
        await f.Send(f.Creator,68,Commit);
        await f.Send(f.Creator,68,Commit,P.ErrorState);
        var guild=f.Store.Data.Guilds.Single(g=>g.Name=="Third");
        Check.Equal("fresh",guild.Promotion);
        Check.Equal((ushort)2,guild.Members.Single().Id);
        Check.Equal(1,f.Store.Saves);
    }
    private static async Task Selection()
    {
        await using var f=new Fixture();await f.Start();
        foreach(var (id,generation,epoch) in new (ushort,long,long)[]{(4,1,1),(4,2,1),(4,2,2)})
        {
            await f.Draft();
            await f.Send(f.Creator,733,To("offline"));
            await Select(f.Creator,id,"Jim",generation,epoch);
            await f.Send(f.Creator,68,Commit,P.ErrorState);
            await f.Send(f.Creator,731,Text("stale"),P.ErrorState);
        }
        Check.Equal(0,f.Store.Saves);
    }
    private static async Task Permit()
    {
        await using var f=new Fixture();await f.Start();await f.Draft();
        await f.Send(f.Creator,733,To("Eve"));
        f.Clock.Seconds=60;
        await f.Send(f.Target,734,[1],P.ErrorState);
        await f.Send(f.Creator,68,Commit,P.ErrorState);
        await f.Send(f.Creator,733,To("Eve"));
        await f.Send(f.Target,152,[1],P.ErrorGeneric);
        await f.Send(f.Target,734,[2],P.ErrorState);
        await f.Send(f.Target,734,[1,2],P.ErrorState);
        f.Clock.Seconds=119;
        await f.Send(f.Target,734,[1,0,0]);
        await f.Send(f.Target,734,[1],P.ErrorState);
        await f.Send(f.Creator,68,Commit);
        var guild=f.Store.Data.Guilds.Single(g=>g.Name=="Second");
        Check.Equal(LocalGuildRules.ViceGrade,guild.Member(3)!.Grade);
        Check.Equal(1,f.Store.Saves);
    }
    private static async Task Invite()
    {
        await using var f=new Fixture();await f.Start();
        await f.Send(f.Master,151,To("Eve"));
        await Select(f.Target,3,"Eve",2);
        await f.Send(f.Target,152,[1],P.ErrorGeneric);
        await f.Send(f.Master,151,To("Eve"));
        f.Clock.Seconds=120;
        await f.Send(f.Target,152,[1],P.ErrorGeneric);
        await f.Send(f.Master,151,To("Eve"));
        await f.Send(f.Target,734,[0],P.ErrorState);
        await f.Send(f.Target,152,[2],P.ErrorGeneric);
        await f.Send(f.Target,152,[1,2],P.ErrorGeneric);
        f.Clock.Seconds=239;
        await f.Send(f.Target,152,[1,0]);
        await f.Send(f.Target,152,[1],P.ErrorGeneric);
        Check.Equal(LocalGuildRules.MemberGrade,f.Store.Data.Guilds.Single().Member(3)!.Grade);
        Check.Equal(1,f.Store.Saves);
    }
    private static async Task Independent()
    {
        await using var f=new Fixture();await f.Start();await f.Draft();
        await f.Send(f.Master,151,To("Eve"));
        await f.Send(f.Creator,733,To("Eve"));
        await f.Send(f.Target,152,[0]);
        await f.Send(f.Target,734,[0]);
        await f.Send(f.Creator,68,Commit,P.ErrorState);
        await f.Send(f.Creator,733,To("Eve"));
        await f.Send(f.Creator,735,[]);
        await f.Send(f.Target,734,[1],P.ErrorState);
        await f.Draft();
        await f.Send(f.Creator,733,To("Eve"));
        await f.Send(f.Creator,731,Text("edited"));
        await f.Send(f.Target,734,[1],P.ErrorState);
        await f.Send(f.Creator,68,Commit,P.ErrorState);
        Check.Equal(0,f.Store.Saves);
    }
    private static async Task Reselect()
    {
        await using var f=new Fixture();await f.Start();await f.Draft();
        await f.Send(f.Creator,733,To("Eve"));
        await Select(f.Creator,2,"Joe",2);
        await f.Send(f.Target,734,[1],P.ErrorState);
        await f.Draft();
        await f.Send(f.Creator,733,To("Eve"));
        await Select(f.Target,3,"Eve",2);
        await f.Send(f.Target,734,[1],P.ErrorState);
        await f.Send(f.Creator,733,To("Eve"));
        await f.Send(f.Target,734,[1]);
        await Select(f.Target,3,"Eve",3);
        await f.Send(f.Creator,68,Commit,P.ErrorState);
        await f.Send(f.Creator,733,To("Eve"));
        f.Creator.Cancel();
        await f.Send(f.Target,734,[1],P.ErrorState);
        Check.Equal(0,f.Store.Saves);
    }
}
