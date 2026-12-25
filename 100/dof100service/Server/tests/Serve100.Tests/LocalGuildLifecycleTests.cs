using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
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
        yield return("Guild CH34 keeps names after town changes, counts dungeon members and reports character exit",Presence);
        yield return("Guild failed admission does not leak into the next file commit",SaveFailure);
        yield return("Guild recruitment, tag search, direct joining and member memo share one roster",Recruitment);
        yield return("Only an empty or zero-padded cancellation can clear the current draft",CancelShape);
        yield return("Guild creation notifies both founders and never drops an approved founder silently",Founders);
        yield return("Guild membership and pending applications refresh both sides on every decision",Pending);
        yield return("Guild roles persist, control actions and refresh the member and management panels",Roles);
        yield return("Guild transfer, expulsion, departure and disband clear the correct clients",Departures);
        yield return("Guild attendance follows the server day and a pending invite cannot be redirected",Attendance);
        yield return("Guild window binds members to the scene region and receives hall and hongbao state",Window);
        yield return("Guild GM edit unlocks the guardian upgrade, reaches online members and rejects stale pages",GmHall);
        yield return("Guild cargo opens, swaps and moves complete items for authorized viewers only",Cargo);
        yield return("Guild hall upgrades and contract options follow the captured native packets",HallFacilities);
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

    private sealed class Fixture(byte channel=19):IAsyncDisposable
    {
        public readonly GameSession Master=new(8,new Executor()){Account="master"};
        public readonly GameSession Creator=new(8,new Executor()){Account="creator"};
        public readonly GameSession Target=new(8,new Executor()){Account="target"};
        public readonly Store Store=new();
        public readonly Clock Clock=new();
        public readonly LocalPartyWorld World=new(new LocalPartyOptions{Enabled=true,EnableUdp=false},
            new ServerOptions{Address="127.0.0.1",AdvertisedAddress="127.0.0.1"},NullLogger.Instance,
            channel==19?null:LocalChannelCatalog.Read(Path.Combine(Program.Root,"Data","channel_info.etc"),publishAll:true));
        public readonly System.Collections.Concurrent.ConcurrentQueue<(ushort Actor,WirePacket Frame)> Received=new();
        private LocalGuildService _service=null!;

        public async Task Start(LocalGuildFileStore? file=null,params LocalItemAsset[] cargo)
        {
            await Register(Master,1,"Tom");
            await Register(Creator,2,"Joe");
            await Register(Target,3,"Eve");
            var (_,error)=new LocalGuildRegistry(Store.Data).Create(new(1,"Tom",Master.Account,0,0,100),"First","",null,1);
            Check.Equal(LocalGuildError.None,error);
            Store.Data.Guilds.Single().Cargo.AddRange(cargo);
            if(file is not null)
            {
                Store.Data.Guilds.Single().JoinMode=1;
                file.Save(Store.Data);
            }
            _service=new LocalGuildService(file is null?Store:file,World,NullLogger.Instance,Clock);
        }
        private async Task Register(GameSession session,ushort actor,string name)
        {
            await Select(session,actor,name,1);
            await World.RegisterAsync(session,(raw,_)=>
            {
                Received.Enqueue((actor,PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient)));
                return ValueTask.CompletedTask;
            },new IPEndPoint(IPAddress.Loopback,40000+actor),channel,session.Account,actor,default);
            await World.EnterTownAsync(session,new LocalCharacterView(actor,name,0,100,0,1,new byte[92],true,38,1,450,234,5,3){Channel=channel},[],default);
        }
        public async Task Send(GameSession sender,ushort opcode,byte[] body,ushort error=0,byte[]? success=null)
        {
            var frames=new List<WirePacket>();
            var context=new RouteContext(sender,(raw,_)=>
            {frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
            var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,123,body),
                TransportKind.Game,PacketDirection.ClientToServer);
            await _service.HandleAsync(request,context,default);
            var actor=sender.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Id;
            foreach(var frame in frames.Where(f=>f.Class==0))Received.Enqueue((actor,frame));
            if(error==0&&opcode is 339 or 365 or 1761)
            {
                Check.True(frames.Count!=0&&frames.All(f=>f.Class==0));
                return;
            }
            var ack=frames.Single(p=>p.Class==1&&p.Opcode==opcode&&p.Sequence==123);
            Check.Bytes(error==0?success??P.Ok():P.Fail(error),ack.Body);
            if(error!=0)Check.Equal(1,frames.Count);
        }
        public LocalGuildService Service=>_service;
        public byte[] Notice(ushort actor,ushort opcode)=>Received.Last(x=>x.Actor==actor&&x.Frame.Class==0&&x.Frame.Opcode==opcode).Frame.Body;
        public async Task Draft()
        {
            await Send(Creator,156,Text("Second"));
            await Send(Creator,731,Text("welcome"));
        }
        public async ValueTask DisposeAsync()
        {
            await World.DisposeAsync();
            await Target.DisposeAsync();
            await Creator.DisposeAsync();
            await Master.DisposeAsync();
        }
    }
    private static byte[] Text(string value)=>new PacketWriter().Block(P.Encode(value)).Bytes();
    private static byte[] To(string name)=>[0,..Text(name)];
    private static byte[] Commit=>[1,0,0,0];
    private static byte[] Application(string guild)=>[..Text(guild),..Text("hello")];
    private static byte[] ExpectedApply(LocalGuild guild,ushort count)
        =>P.Applied(new(guild.Id,guild.Name,guild.Master!.Name,guild.Promotion,guild.JoinMode,count,guild.Level));
    private static void Fill(LocalGuild guild)
    {
        for(ushort id=100;guild.Members.Count<LocalGuildRules.MemberLimit;id++)
            guild.Members.Add(new LocalGuildMember{Id=id,Name="member"+id,Level=100});
    }

    private static async Task Cargo()
    {
        static byte[] Move(ushort from,uint source,ushort to,uint target)
            =>new PacketWriter().U16(from).U32(source).U16(to).U32(target).Bytes();
        var file=new LocalGuildFileStore(Path.Combine(Program.Work,"guild-cargo"));
        var stack=new LocalItemTemplate(110,LocalItemKind.Stackable,121,176,ushort.MaxValue,10,0,1,ushort.MaxValue,new string('A',64));
        var sword=new LocalItemTemplate(120,LocalItemKind.Weapon,9,64,12,1,45,1,ushort.MaxValue,new string('A',64));
        var first=new LocalItemAsset(Guid.NewGuid(),stack,7,0,4,new(0,0),[..new byte[119]],[]);
        var second=new LocalItemAsset(Guid.NewGuid(),sword,1,0,0,new(67,40,9),[..new byte[119]],[8,7]);
        await using var f=new Fixture();await f.Start(file,first,second);
        await f.Send(f.Target,261,[],36);
        await f.Send(f.Master,261,[1],P.ErrorGeneric);
        await f.Send(f.Master,303,[],P.ErrorGeneric);
        await f.Send(f.Master,153,To(""),P.ErrorGeneric);
        await f.Send(f.Master,151,To("Joe"));await f.Send(f.Creator,152,[1]);
        byte[] header=[8,0,0,0,2,0];
        byte[] swordRow=[0,0,120,0,0,0,67,0,0,0,9,40,0,..new byte[140]];
        byte[] stackRow=[4,0,110,0,0,0,7,0,0,0,..new byte[143]];
        foreach(var player in new[]{f.Master,f.Creator})
            await f.Send(player,261,[0,0],success:[1,..header,..swordRow,..stackRow]);
        var swap=Move(0,120,4,110);
        await f.Send(f.Creator,249,swap[..11],P.ErrorGeneric);
        await f.Send(f.Creator,249,[..swap,1],P.ErrorGeneric);
        await f.Send(f.Creator,249,Move(0,120,4,0),P.ErrorGeneric);
        await f.Send(f.Creator,249,Move(0,120,8,0),P.ErrorGeneric);
        await f.Send(f.Creator,249,[..swap,0,0],success:[1,0,0,4,0]);
        swordRow[0]=4;stackRow[0]=0;
        foreach(ushort actor in new ushort[]{1,2})
            Check.Bytes([..header,..stackRow,..swordRow],f.Notice(actor,237));
        Check.True(!f.Received.Any(x=>x.Actor==3&&x.Frame.Opcode==237));
        await f.Send(f.Creator,249,swap,P.ErrorGeneric);
        await f.Send(f.Master,740,[4,0,0,0,0]);
        Check.Bytes(new byte[6],f.Notice(2,237));
        await f.Send(f.Creator,249,Move(4,120,7,0),36);
        await f.Send(f.Creator,261,[],36);
        f.Received.Clear();
        await f.Send(f.Master,249,Move(4,120,7,0),success:[1,4,0,7,0]);
        Check.True(!f.Received.Any(x=>x.Actor==2&&x.Frame.Opcode==237));
        var items=file.Load().Guilds.Single().Cargo;
        var equipment=items.Single(x=>x.Slot==7);
        Check.Equal(second.InstanceId,equipment.InstanceId);Check.Equal(second.Attributes,equipment.Attributes);
        Check.Bytes([8,7],equipment.Detail.ToArray());
        Check.Equal(7u,items.Single(x=>x.Slot==0).Count);
    }

    private static async Task Founders()
    {
        await using var f=new Fixture();await f.Start();
        await f.Send(f.Creator,156,Text("Second"));
        await f.Send(f.Creator,731,Text(""));
        await f.Send(f.Creator,733,To("Tom"),P.ErrorAlreadyMember);
        await f.Send(f.Creator,733,[1,..Text("Eve")]);
        Check.Bytes([..Text("Joe"),1,..Text("Second"),..Text("")],f.Notice(3,672));
        await f.Send(f.Creator,735,[]);
        Check.Bytes([],f.Notice(3,674));
        await f.Send(f.Target,734,[1],P.ErrorState);
        await f.Draft();
        await f.Send(f.Creator,733,To("Eve"));
        await f.Send(f.Target,734,[1]);
        await f.World.SetInDungeonAsync(f.Target,true,default);
        await f.Send(f.Creator,68,Commit,P.ErrorState);
        Check.Equal(1,f.Store.Data.Guilds.Count);
        await f.World.SetInDungeonAsync(f.Target,false,default);
        await f.Send(f.Creator,68,Commit);
        Check.Bytes([2,0,0,0,..Text("Second")],f.Notice(2,71));
        Check.Bytes([2,0,0,0,3,0,0,0,..Text("Second"),..Text("Eve")],f.Notice(3,58));
        Check.Bytes([1],f.Notice(2,127));Check.Bytes([2],f.Notice(3,127));
        Check.True(!f.Received.Any(x=>x.Actor==1&&x.Frame.Class==0&&x.Frame.Opcode is 58 or 71));
    }

    private static async Task Attendance()
    {
        await using var f=new Fixture();await f.Start();
        var first=f.Store.Data.Guilds.Single();
        f.Clock.Seconds=86400-7201;
        await f.Draft();
        await f.Send(f.Creator,733,To("Joe"));
        await f.Send(f.Creator,68,Commit);
        await f.Send(f.Master,151,To("Eve"));
        await f.Send(f.Creator,151,To("Eve"),P.ErrorGeneric);
        await f.Send(f.Target,152,[1]);
        Check.True(first.Member(3) is not null);
        await f.Send(f.Target,738,[1],P.ErrorGeneric);
        await f.World.SetInDungeonAsync(f.Target,true,default);
        await f.Send(f.Master,738,[],success:[1,2,0,..Text("Tom"),..Text("Eve")]);
        var left=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.World.GuildPresenceChanged+=(peer,online)=>
        {
            if(peer.Actor==3&&!online)left.TrySetResult();
            return ValueTask.CompletedTask;
        };
        await f.World.ClearCharacterAsync(f.Target,default);
        await left.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await f.Send(f.Master,738,[0],success:[1,2,0,..Text("Tom"),..Text("Eve")]);
        f.Clock.Seconds++;
        await f.Send(f.Master,738,[],success:[1,1,0,..Text("Tom")]);
        await f.Send(f.Creator,738,[],success:[1,1,0,..Text("Joe")]);
    }

    private static async Task Pending()
    {
        await using var f=new Fixture();await f.Start();
        var guild=f.Store.Data.Guilds.Single();
        await f.Send(f.Master,151,To("Joe"));
        await f.Send(f.Creator,152,[1]);
        await f.Send(f.Target,348,Application(guild.Name),success:ExpectedApply(guild,2));
        Check.Bytes([1,1,0,0,0,..Text("First"),..Text("Tom"),0,0,0,0,2,0,0,0,0,0,0,0,0],f.Notice(3,308));
        Check.Bytes(P.ApplyList([new(3,"Eve",0,0,100,"hello")]),f.Received.Last(x=>x.Actor==1&&x.Frame.Opcode==352).Frame.Body);
        Check.True(!f.Received.Any(x=>x.Actor==2&&x.Frame.Opcode==352));
        await f.Send(f.Creator,352,[],success:[1,0,0,0,0]);
        await f.Send(f.Master,740,[4,128,128,0,0]);
        Check.Bytes(P.ApplyList([new(3,"Eve",0,0,100,"hello")]),f.Received.Last(x=>x.Actor==2&&x.Frame.Opcode==352).Frame.Body);
        await f.Send(f.Master,740,[4,0,128,0,0]);
        Check.Bytes([1,0,0,0,0],f.Received.Last(x=>x.Actor==2&&x.Frame.Opcode==352).Frame.Body);
        await f.Send(f.Creator,350,[3,0,0,0,0],P.ErrorGeneric);
        await f.Send(f.Target,349,[1,0,0,0]);
        Check.Bytes(new byte[16],f.Notice(3,308));
        Check.Bytes([1,0,0,0,0],f.Received.Last(x=>x.Actor==1&&x.Frame.Opcode==352).Frame.Body);
        await f.Send(f.Target,348,Application(guild.Name),success:ExpectedApply(guild,2));
        await f.Send(f.Master,351,[3,0,0,0,0,0,0,0],success:P.Decided(3,0));
        Check.Bytes(new byte[16],f.Notice(3,308));
        await f.Send(f.Target,348,Application(guild.Name),success:ExpectedApply(guild,2));
        await f.Send(f.Master,350,[3,0,0,0,0],success:P.Decided(3,0));
        foreach(ushort actor in new ushort[]{1,2,3})
            Check.Bytes([1,0,0,0,3,0,0,0,..Text("First"),..Text("Eve")],f.Notice(actor,58));
        Check.Bytes(new byte[16],f.Notice(3,308));
        await f.Send(f.Target,365,[]);
        Check.Bytes(new byte[16],f.Notice(3,308));
        Check.True(guild.Member(3) is not null&&guild.Applications.Count==0);
    }

    private static async Task Roles()
    {
        var file=new LocalGuildFileStore(Path.Combine(Program.Work,"guild-roles"));
        await using var f=new Fixture();await f.Start(file);
        await f.Send(f.Master,151,To("Joe"));await f.Send(f.Creator,152,[1]);
        await f.Send(f.Creator,740,[4,16,0,0,0],36);
        await f.Send(f.Creator,741,[4,..Text("职员")],36);
        await f.Send(f.Creator,154,Text("before"),P.ErrorGeneric);
        await f.Send(f.Creator,151,To("Eve"),P.ErrorGeneric);
        await f.Send(f.Master,740,[1,16,0,0,0],P.ErrorGeneric);
        await f.Send(f.Master,740,[4,16,0,0,128],P.ErrorGeneric);
        await f.Send(f.Master,740,[4,0,2,0,0],P.ErrorGeneric);
        await f.Send(f.Master,740,[4,16,0,0],P.ErrorGeneric);
        await f.Send(f.Master,741,[4,..Text("会长")],159);
        await f.Send(f.Master,741,[4,..Text(new string('甲',12))],P.ErrorGeneric);
        await f.Send(f.Master,741,[4,..Text("职员")]);
        await f.Send(f.Master,740,[4,18,12,0,0,0,0]);
        var saved=file.Load().Guilds.Single();
        Check.Equal("职员",saved.GradeName(4));
        Check.Equal(0xC12u,saved.PermissionsFor(4));
        var masterPanel=f.Notice(1,70);var memberPanel=f.Notice(2,70);
        Check.Equal((byte)1,masterPanel[Text("First").Length]);
        Check.Equal((byte)1,memberPanel[Text("First").Length]);
        Check.Equal((byte)1,masterPanel[Text("First").Length+9]);
        Check.Equal((byte)0,memberPanel[Text("First").Length+9]);
        byte[] gradeSlot=[18,12,0,0,..P.Encode("职员"),0];
        Check.True(f.Notice(2,70).AsSpan().IndexOf(gradeSlot)>=0);
        await f.Send(f.Creator,154,Text("周末活动"));
        Check.Bytes(Text("周末活动"),f.Notice(1,141));
        await f.Send(f.Creator,151,To("Eve"));
        await f.Send(f.Master,740,[4,16,12,0,0]);
        await f.Send(f.Target,152,[1],P.ErrorGeneric);
        Check.True(file.Load().Guilds.Single().Member(3) is null);
        await f.Send(f.Master,151,To("Eve"));await f.Send(f.Target,152,[1]);
        await f.Send(f.Creator,126,[..To("Eve"),5],P.ErrorGeneric);
        await f.Send(f.Creator,153,To("Eve"),P.ErrorGeneric);
        await f.Send(f.Master,126,[..To("Eve"),5],success:[1,0,0,..Text("Eve"),5]);
        Check.Bytes([5],f.Notice(3,140));
        await f.Send(f.Creator,126,[..To("Eve"),4],P.ErrorGeneric);
        await f.Send(f.Creator,1447,[],success:[1,1,0,0,0,3,0,3,0,0,..Text("Tom"),1,0,0,
            0,..Text("Joe"),4,0,0,0,..Text("Eve"),5,0,0]);
        foreach(ushort op in new ushort[]{339,1761})
        {
            f.Received.Clear();await f.Send(f.Target,op,[0,0]);
            Check.Bytes(P.ActorGuild(3,1,"First"),f.Notice(3,283));
            Check.Bytes([5],f.Notice(3,127));
            Check.True(f.Notice(3,70).AsSpan().IndexOf(P.Encode("周末活动"))>=0);
        }
        await f.Send(f.Master,740,[4,0,0,0,0]);
        await f.Send(f.Creator,154,Text("after"),P.ErrorGeneric);
        Check.Equal("周末活动",file.Load().Guilds.Single().Notice);
    }

    private static async Task Departures()
    {
        await using var f=new Fixture();await f.Start();
        var guild=f.Store.Data.Guilds.Single();
        await f.Send(f.Master,151,To("Joe"));await f.Send(f.Creator,152,[1]);
        await f.Send(f.Master,151,To("Eve"));await f.Send(f.Target,152,[1]);
        await f.Send(f.Master,153,To(""),P.ErrorGeneric);
        await f.Send(f.Creator,155,To("Eve"),P.ErrorGeneric);
        await f.Send(f.Master,155,To("Joe"));
        Check.Equal((ushort)2,guild.Master!.Id);
        Check.Bytes([2],f.Notice(1,140));Check.Bytes([1],f.Notice(2,140));Check.Bytes(Text("Joe"),f.Notice(3,149));
        await f.Send(f.Master,303,[],P.ErrorGeneric);
        await f.Send(f.Creator,303,[1],P.ErrorGeneric);
        await f.Send(f.Master,153,To("Eve"),success:[1,2,..Text("First"),0,..Text("Eve")]);
        Check.Bytes([1,0,0,0,3,0,0,0,2,..Text("First"),..Text("Eve"),0],f.Notice(2,59));
        Check.Bytes([],f.Notice(3,151));Check.Bytes([100],f.Notice(3,127));
        Check.True(!f.World.GuildMembersOf!(1).Contains((ushort)3));
        await f.Send(f.Master,153,[0,0,0,0,0],success:[1,1,..Text("First"),0,..Text("Tom")]);
        Check.Bytes([1,0,0,0,1,0,0,0,1,..Text("First"),..Text("Tom"),0],f.Notice(2,59));
        Check.Bytes([],f.Notice(1,151));Check.Equal(1,guild.Members.Count);
        await f.Send(f.Creator,151,To("Tom"));await f.Send(f.Master,152,[1]);
        await f.Send(f.Target,348,Application(guild.Name),success:ExpectedApply(guild,2));
        f.Received.Clear();await f.Send(f.Creator,303,new byte[16]);
        Check.Equal(0,f.Store.Data.Guilds.Count);
        foreach(ushort actor in new ushort[]{1,2})
        {
            Check.Bytes([],f.Notice(actor,151));Check.Bytes([100],f.Notice(actor,127));
            Check.True(f.World.GuildMembersOf!(actor).Count==0);
        }
        Check.Bytes(new byte[16],f.Notice(3,308));
        Check.True(!f.Received.Any(x=>x.Actor==3&&x.Frame.Opcode==151));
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

    private static async Task SaveFailure()
    {
        var file=new LocalGuildFileStore(Path.Combine(Program.Work,"guild-save-failure"));
        await using var f=new Fixture();await f.Start(file);
        var guild=f.Store.Data.Guilds.Single();
        using(var locked=new FileStream(file.FilePath+".tmp",FileMode.Create,FileAccess.Write,FileShare.None))
            await f.Send(f.Target,348,Application(guild.Name),P.ErrorGeneric);
        Check.True(file.Load().Guilds.Single().Member(3) is null);
        await f.Send(f.Creator,348,Application(guild.Name),success:ExpectedApply(guild,2));
        var saved=file.Load().Guilds.Single();
        Check.True(saved.Member(3) is null&&saved.Member(2) is not null);
        Check.True(!f.World.GuildMembersOf!(1).Contains((ushort)3));
    }

    private static async Task Presence()
    {
        await using var f=new Fixture(34);await f.Start();
        var guild=f.Store.Data.Guilds.Single();
        await f.Send(f.Master,151,To("Eve"));
        Check.Bytes(new PacketWriter().Block(P.Encode("First")).Block(P.Encode("Tom")).U32(0).U32(0).U16(1).U8(0)
            .U32(guild.Id).Block(P.Encode("Tom")).Raw(new byte[18]).Bytes(),
            f.Received.Single(x=>x.Actor==3&&x.Frame.Class==0&&x.Frame.Opcode==147).Frame.Body);
        await f.Send(f.Target,152,[1]);
        Check.Bytes([1,..Text("Eve")],f.Received.Single(x=>x.Actor==1&&x.Frame.Opcode==148).Frame.Body);
        var view=new LocalCharacterView(3,"Eve",0,100,0,1,new byte[92],true,38,1,450,234,5,3){Channel=34};
        await f.World.UpdateTownAsync(f.Target,view with {Area=2},default);
        f.Received.Clear();
        await f.World.UpdateTownAsync(f.Target,view,default);
        Check.Bytes(P.ActorGuild(3,guild.Id,guild.Name),f.Received.Single(x=>x.Actor==1&&x.Frame.Opcode==283).Frame.Body);
        Check.Bytes(P.ActorGuild(1,guild.Id,guild.Name),f.Received.Single(x=>x.Actor==3&&x.Frame.Opcode==283).Frame.Body);
        await f.World.SetInDungeonAsync(f.Target,true,default);
        await f.Send(f.Master,140,[0,0,0,0],success:P.MemberList(140,guild.Id,guild.Name,
            [new(1,"Tom","",100,0,0,1,true,34,0),new(3,"Eve","",100,0,0,4,true,34,0)]));
        var left=new TaskCompletionSource<ushort>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.World.GuildPresenceChanged+=(peer,online)=>
        {
            if(!online)left.TrySetResult(peer.Actor);
            return ValueTask.CompletedTask;
        };
        f.Received.Clear();
        await f.World.ClearCharacterAsync(f.Target,default);
        Check.Equal((ushort)3,await left.Task.WaitAsync(TimeSpan.FromSeconds(3)));
        Check.Bytes(P.MemberList(140,guild.Id,guild.Name,
            [new(1,"Tom","",100,0,0,1,true,34,0),new(3,"Eve","",100,0,0,4,false,255,1)]),
            f.Received.Single(x=>x.Actor==1&&x.Frame.Opcode==140).Frame.Body);
    }

    // 窗口左侧资料要求成员行的大区等于人物头部的大区，否则客户端找不到本人而整块保留占位文字。
    private static async Task Window()
    {
        await using var f=new Fixture();await f.Start();
        var guild=f.Store.Data.Guilds.Single();
        Check.Equal(LocalChannelInformationPackets.ServerGroup,P.MemberRegion);
        var list=P.MemberList(140,guild.Id,guild.Name,[new(1,"Tom","",100,0,0,1,true,19,0)]);
        // 大区之后：U8、U8、U32×3、U8、U8，再加 4 字节游标。
        Check.Equal(LocalChannelInformationPackets.ServerGroup,list[^(4+16+1)]);
        foreach(ushort op in new ushort[]{339,1761})
        {
            f.Received.Clear();await f.Send(f.Master,op,[]);
            Check.Equal(128,f.Notice(1,1819).Length);
            // 客户端先建立本公会，才处理设施状态。
            var order=f.Received.Where(x=>x.Actor==1).Select(x=>(int)x.Frame.Opcode).ToArray();
            Check.True(Array.IndexOf(order,283)<Array.IndexOf(order,70)&&Array.IndexOf(order,70)<Array.IndexOf(order,1819));
            f.Received.Clear();await f.Send(f.Creator,op,[]);
            Check.True(f.Received.All(x=>x.Frame.Opcode!=1819));
        }
        await f.Send(f.Master,1294,[],success:[1,1,0,0,0,0,0,0,0,0,0,0,0,0,0]);
        Check.Bytes([0,34,0,0,0,0,0],P.HongbaoFail(P.ErrorGeneric));
        Check.Equal(0,f.Store.Saves);
    }

    private static async Task GmHall()
    {
        await using var f=new Fixture();await f.Start();
        var guild=f.Store.Data.Guilds.Single();const uint stone=LocalGuildHallRules.GuardianStoneNpcId;
        await f.Send(f.Master,1762,HallBody(1,stone),success:P.HallAction(1,(ushort)LocalGuildError.HallLevel));
        f.Received.Clear();
        await f.Service.GmEditHallAsync(new(guild.Id,1555274,100000,1,7,0,0,0),default);
        Check.Equal((byte)10,guild.Level);Check.Equal(7u,guild.GuildPoints);Check.Equal(1,f.Store.Saves);
        Check.True(f.Received.Any(x=>x.Actor==1&&x.Frame.Opcode==70)&&f.Received.All(x=>x.Actor==1));
        await Check.ThrowsAsync<InvalidDataException>(()=>f.Service.GmEditHallAsync(new(guild.Id,0,0,0,0,0,0,0),default));
        await Check.ThrowsAsync<InvalidDataException>(()=>f.Service.GmFinishUpgradesAsync(99,default));
        Check.Equal(100000u,guild.PublicFunds);Check.Equal(1,f.Store.Saves);
        await f.Send(f.Master,1762,HallBody(1,stone),success:P.HallAction(1));
        Check.Equal(0u,guild.PublicFunds);Check.Equal(0u,guild.GuildCrystal);
        await f.Service.GmFinishUpgradesAsync(guild.Id,default);
        Check.Equal((byte)2,guild.GuardianLevel);Check.Equal(0u,guild.Facility(stone).UpgradeEndsAt);
    }

    private static async Task Decisions()
    {
        await using var f=new Fixture();await f.Start();
        var guild=f.Store.Data.Guilds.Single();
        await f.Send(f.Target,348,Application(guild.Name),success:ExpectedApply(guild,1));
        await f.Send(f.Master,350,[3,0,1,0,0],P.ErrorGeneric);
        await f.Send(f.Master,351,[3,0,1,0,0,0,0,0],P.ErrorGeneric);
        Check.Equal((ushort)3,guild.Applications.Single().Id);Check.True(guild.Member(3) is null);
        await f.Send(f.Master,351,[3,0,0,0,0,0,0,0],success:P.Decided(3,0));
        Check.Equal(0,guild.Applications.Count);Check.True(guild.Member(3) is null);
        await f.Send(f.Target,348,Application(guild.Name),success:ExpectedApply(guild,1));
        Fill(guild);
        await f.Send(f.Master,350,[3,0,0,0,0],P.ErrorGeneric);
        Check.Equal(3,f.Store.Saves);Check.Equal((ushort)3,guild.Applications.Single().Id);
        Check.True(guild.Member(3) is null);
        guild.Members.RemoveAt(guild.Members.Count-1);
        await f.Send(f.Master,350,[3,0,0,0,0],success:P.Decided(3,0));
        Check.Equal(4,f.Store.Saves);
        Check.Equal(LocalGuildRules.MemberGrade,guild.Member(3)!.Grade);
        Check.Equal(0,guild.Applications.Count);
    }

    private static async Task ApplicationKeys()
    {
        await using var f=new Fixture();await f.Start();
        var guild=f.Store.Data.Guilds.Single();
        await f.Send(f.Target,348,Application(guild.Name),success:ExpectedApply(guild,1));
        foreach(byte[] body in new byte[][]{[3,0,0,0,1],[3,0,0,0,2],[3,0,0,0,0,1]})
            await f.Send(f.Master,350,body,P.ErrorGeneric);
        foreach(byte[] body in new byte[][]{[3,0,0,0,0],[3,0,0,0,2,0,0,0],[3,0,0,0,0,0,1,0],[3,0,0,0,0,0,0,0,1]})
            await f.Send(f.Master,351,body,P.ErrorGeneric);
        Check.Equal(1,f.Store.Saves);Check.Equal((ushort)3,guild.Applications.Single().Id);
        Check.True(guild.Member(3) is null);
        await f.Send(f.Master,351,[3,0,0,0,0,0,0,0,0,0],success:[1,3,0,0,0,0]);
        Check.Equal(2,f.Store.Saves);Check.Equal(0,guild.Applications.Count);
        string message=new('申',LocalGuildRules.MessageMax);
        var registry=new LocalGuildRegistry(f.Store.Data);
        var expected=new PacketWriter().U8(1).U32(101);
        for(ushort id=100;id<=200;id++)
        {
            var name="Name"+id;
            Check.Equal(LocalGuildError.None,registry.Apply(guild.Name,new(id,name,"account"+id,1,2,90),message,0,out _));
            expected.U32(id).Block(P.Encode(name)).U8(1).U8(2).U8(90).U8(0).Block(P.Encode(message)).U32(0).U8(0).U8(0);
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
        var row=new P.GuildRow(guild.Id,guild.Name,"Tom","",guild.JoinMode,1,guild.Level,CreatedAt:1);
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
        await f.Send(f.Master,1445,[2,0,0,0,0,1],success:P.BoardList(32,1,rows[30..]));
        await f.Send(f.Master,1445,[2,0,0,0,0,255],success:[1,32,0,0,0,255,0]);
        await f.Send(f.Master,1445,[2,0,1,0,0,0],P.ErrorGeneric);
        await f.Send(f.Master,1445,[2,255,255,255,255,0],P.ErrorGeneric);
        await f.Send(f.Master,1445,[0,..Text("irst")],success:P.BoardList(1,0,[row]));
        await f.Send(f.Master,1445,[1,..Text("om")],success:P.BoardList(1,0,[row]));
        Check.Throws<ProtocolException>(()=>P.BoardList(32,0,rows));
    }
    private static async Task Recruitment()
    {
        await using var f=new Fixture();await f.Start();
        var guild=f.Store.Data.Guilds.Single();
        static byte[] Settings(uint mask,uint tags,byte mode)=>new PacketWriter().U32(mask).Block(P.Encode("欢迎"))
            .U8(0).U32(tags).U8(mode).Bytes();
        await f.Send(f.Target,732,Settings(0x20022,5,1),P.ErrorGeneric);
        await f.Send(f.Master,732,Settings(0x20022,15,1),P.ErrorGeneric);
        await f.Send(f.Master,732,Settings(0x20022,5,1)[..^1],P.ErrorGeneric);
        Check.Equal(0,f.Store.Saves);
        await f.Send(f.Master,732,Settings(0x20022,5,1));
        Check.Equal(5u,guild.Tags);Check.Equal("欢迎",guild.Promotion);Check.Equal((byte)1,guild.JoinMode);
        var row=new P.GuildRow(guild.Id,guild.Name,"Tom","欢迎",1,1,guild.Level,5,1);
        await f.Send(f.Target,1445,[2,1,0,0,0,0],success:P.BoardList(1,0,[row]));
        await f.Send(f.Target,1445,[2,2,0,0,0,0],success:P.BoardList(0,0,[]));
        await f.Send(f.Target,737,[..Text("First"),0,0,0,0],success:new PacketWriter()
            .U8(1).U32(guild.Id).Raw(Text("First")).U16(1).Raw(Text("Tom")).U32(1)
            .U8(2).U8(0).U8(2).Raw(Text("欢迎")).U8(1).U32(5).U32(0).U32(1).U32(100).U32(0).U8(0).U8(0).Bytes());
        await f.Send(f.Target,224,Text("outside"),P.ErrorGeneric);
        await f.Send(f.Target,348,Application(guild.Name),success:ExpectedApply(guild,2));
        await f.Send(f.Target,732,Settings(2,0,0),P.ErrorGeneric);
        await f.Send(f.Target,224,Text(new string('甲',11)),P.ErrorGeneric);
        await f.Send(f.Target,224,Text("周末上线"));
        Check.Equal("周末上线",guild.Member(3)!.Memo);
        Check.Bytes([..Text("Eve"),..Text("周末上线")],f.Received.Single(x=>x.Actor==1&&x.Frame.Opcode==197).Frame.Body);
        await f.Send(f.Target,224,Text(""));
        Check.Equal("",guild.Member(3)!.Memo);
        await f.Send(f.Master,732,Settings(2,0,0));
        Check.Equal((byte)0,guild.JoinMode);Check.Equal(5u,guild.Tags);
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
    private static byte[] HallBody(uint action,uint npc,uint arg=0)
    {
        var body=new byte[69];
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(13),action);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(17),npc);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(21),arg);
        return body;
    }
    private static byte[] HallTrainerBody(params uint[] ids)
    {
        var body=new byte[69];
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(13),6);
        for(int i=0;i<Math.Min(ids.Length,12);i++)BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(21+i*4),ids[i]);
        return body;
    }
    private static async Task HallFacilities()
    {
        await using var f=new Fixture();await f.Start();
        f.Clock.Seconds=1_800_000_000;
        var guild=f.Store.Data.Guilds.Single();
        const uint stone=LocalGuildHallRules.GuardianStoneNpcId,trainer=LocalGuildHallRules.TrainerNpcId;
        Check.Equal(8,guild.Facilities.Count);
        Check.Equal((byte)0,guild.GuildClass);Check.Equal((byte)1,guild.Level);
        await f.Send(f.Master,1762,HallBody(1,stone),success:P.HallAction(1,(ushort)LocalGuildError.HallLevel));
        Check.Equal(0u,guild.Facility(stone).UpgradeEndsAt);
        guild.Experience=1_600_000;guild.PublicFunds=1_000_000;guild.GuildCrystal=100;
        Check.Equal((byte)10,guild.Level);
        f.Received.Clear();
        await f.Send(f.Master,1762,HallBody(1,stone),success:P.HallAction(1));
        var facility=guild.Facility(stone);
        Check.Equal((byte)1,facility.Level);
        Check.Equal((uint)(f.Clock.Seconds+5*86400),facility.UpgradeEndsAt);
        Check.Equal(900_000u,guild.PublicFunds);Check.Equal(99u,guild.GuildCrystal);
        Check.Bytes(P.NpcInfo(new(stone,1,facility.UpgradeEndsAt,0)),f.Notice(1,P.NpcInfoNoticeOpcode));
        Check.Bytes(P.NpcInfoAll(guild.Facilities.Select(x=>new P.HallNpcRow(x.NpcId,x.Level,x.UpgradeEndsAt,x.ContractEndsAt)).ToArray()),
            f.Notice(1,P.NpcInfoAllNoticeOpcode));
        Check.Bytes(P.EmptyBenefitInfoAll(),f.Notice(1,P.BenefitInfoAllNoticeOpcode));
        Check.Bytes(P.EmptyTrainerBuffInfo(),f.Notice(1,P.TrainerBuffNoticeOpcode));
        await f.Send(f.Master,1762,HallBody(1,stone),success:P.HallAction(1,(ushort)LocalGuildError.HallBusy));
        await f.Send(f.Target,1762,HallBody(1,stone),success:P.HallAction(1,(ushort)LocalGuildError.InvalidHallAction));
        f.Clock.Seconds+=5*86400;
        await f.Send(f.Master,1761,[]);
        Check.Equal((byte)2,guild.GuardianLevel);Check.Equal((byte)1,guild.GuildClass);Check.Equal((byte)1,guild.Level);
        Check.Equal(0u,facility.UpgradeEndsAt);
        var panel=f.Notice(1,P.ManagementNoticeOpcode);
        Check.Equal((byte)11,panel[Text("First").Length]);
        Check.Equal((byte)1,panel[Text("First").Length+9]);
        Check.Equal(guild.PublicFunds,BinaryPrimitives.ReadUInt32LittleEndian(panel.AsSpan(panel.Length-9)));
        Check.Equal(guild.GuildCrystal,BinaryPrimitives.ReadUInt32LittleEndian(panel.AsSpan(panel.Length-5)));
        Check.Equal(0u,panel[^1]);
        var npcAll=f.Notice(1,P.NpcInfoAllNoticeOpcode);
        Check.Equal(2u,BinaryPrimitives.ReadUInt32LittleEndian(npcAll.AsSpan(4)));
        Check.Equal(0u,BinaryPrimitives.ReadUInt32LittleEndian(npcAll.AsSpan(8)));
        f.Received.Clear();
        await f.Send(f.Creator,1762,HallBody(2,trainer,2),success:P.HallAction(2,(ushort)LocalGuildError.InvalidHallAction));
        await f.Send(f.Master,1762,HallBody(2,trainer,4),success:P.HallAction(2,(ushort)LocalGuildError.InvalidHallAction));
        uint funds=guild.PublicFunds;
        await f.Send(f.Master,1762,HallBody(2,trainer,2),success:P.HallAction(2));
        var contract=guild.Facility(trainer);
        Check.Equal((uint)(f.Clock.Seconds+7*86400),contract.ContractEndsAt);
        Check.Equal(funds-21000,guild.PublicFunds);
        Check.Bytes(P.NpcInfo(new(trainer,1,0,contract.ContractEndsAt)),f.Notice(1,P.NpcInfoNoticeOpcode));
        var previous=contract.ContractEndsAt;
        await f.Send(f.Master,1762,HallBody(2,trainer,0),success:P.HallAction(2));
        Check.Equal(previous+86400,contract.ContractEndsAt);
        previous=contract.ContractEndsAt;
        await f.Send(f.Master,1762,HallBody(2,trainer,7),success:P.HallAction(2));
        Check.Equal(previous+7*86400,contract.ContractEndsAt);
        Check.Equal(funds-21000-3000-21000,guild.PublicFunds);
        contract.ContractEndsAt=(uint)(f.Clock.Seconds+89*86400);
        guild.PublicFunds=1_000_000;
        await f.Send(f.Master,1762,HallBody(2,trainer,1),success:P.HallAction(2));
        Check.Equal((uint)(f.Clock.Seconds+90*86400),contract.ContractEndsAt);
        await f.Send(f.Master,1762,HallBody(2,trainer,1),success:P.HallAction(2,(ushort)LocalGuildError.HallContractLimit));
        Check.Equal((uint)(f.Clock.Seconds+90*86400),contract.ContractEndsAt);
        await f.Send(f.Master,P.GuildRankingOpcode,[1,0],success:P.GuildRanking(1,1,1));
        await f.Send(f.Master,P.GuildRankingSearchOpcode,[1,0,1,0],
            success:P.GuildRankingSearch(1,0,[new P.RankingRow(1,1,100,"First","Tom",1,1)]));
        Check.Equal("678C56578477F1B8FE7C0434E67424ABA81CE241A4FA910184B15D46E503375F",
            Convert.ToHexString(SHA256.HashData(P.GuildRanking(1,2,1))));
        Check.Equal("21F8368A7FD7A34BE9A6ADAFE3DA8A53FBB09E0F0B19CA8BC7BA91D79BC7D176",
            Convert.ToHexString(SHA256.HashData(P.GuildRankingSearch(1,0,
                [new P.RankingRow(1,1,100,"123123123","123123123",2,1)]))));
        uint beforeBenefit=guild.PublicFunds;
        await f.Send(f.Master,1762,HallBody(3,LocalGuildHallRules.UpgradeMachineNpcId,3001),success:P.HallAction(3));
        var common=guild.CommonBenefits.Single();
        Check.Equal(3001u,common.BenefitId);Check.Equal((short)1,common.CountOrValue);
        Check.Equal((uint)(f.Clock.Seconds+180*60),common.ExpireAt);
        Check.Equal(beforeBenefit-30_000,guild.PublicFunds);
        Check.Bytes(P.BenefitInfo(new(common.BenefitId,common.CountOrValue,common.ExpireAt)),f.Notice(1,P.BenefitInfoNoticeOpcode));
        Check.Bytes(P.BenefitInfoAll([new(common.BenefitId,common.CountOrValue,common.ExpireAt)],[]),f.Notice(1,P.BenefitInfoAllNoticeOpcode));
        var benefitPanel=f.Notice(1,P.ManagementNoticeOpcode);
        Check.Equal(guild.PublicFunds,BinaryPrimitives.ReadUInt32LittleEndian(benefitPanel.AsSpan(benefitPanel.Length-9)));
        var member=guild.Member(1)!;member.GuildCoin=1000;
        await f.Send(f.Master,1762,HallBody(3,LocalGuildHallRules.UpgradeMachineNpcId,3002),success:P.HallAction(3));
        var individual=member.Benefits.Single();
        Check.Equal(3002u,individual.BenefitId);Check.Equal((byte)0,member.TrainerBuffStates[0]);
        Check.Equal(800u,member.GuildCoin);Check.Equal(beforeBenefit-30_000,guild.PublicFunds);
        var benefitAll=f.Notice(1,P.BenefitInfoAllNoticeOpcode);
        Check.Equal(1080,benefitAll.Length);
        Check.Bytes(P.BenefitInfo(new(individual.BenefitId,individual.CountOrValue,individual.ExpireAt)),
            benefitAll.AsSpan(480,12).ToArray());
        await f.Send(f.Master,1762,HallBody(3,LocalGuildHallRules.UpgradeMachineNpcId,1004),
            success:P.HallAction(3,(ushort)LocalGuildError.InvalidBenefit));
        await f.Send(f.Master,1762,HallBody(3,LocalGuildHallRules.TrainerNpcId,5001),success:P.HallAction(3));
        Check.Equal((byte)2,member.TrainerBuffStates[0]);Check.Equal(600u,member.GuildCoin);
        Check.Bytes(new byte[]{2,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0},f.Notice(1,P.TrainerBuffNoticeOpcode));
        await f.Send(f.Master,1762,HallTrainerBody(5001),success:P.HallAction(6));
        Check.Equal((byte)3,member.TrainerBuffStates[0]);
        Check.Bytes(new byte[]{3,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0},f.Notice(1,P.TrainerBuffNoticeOpcode));
        await f.Send(f.Master,1762,HallTrainerBody(5002),
            success:P.HallAction(6,(ushort)LocalGuildError.InvalidHallAction));
        var file=new LocalGuildFileStore(Path.Combine(Program.Work,"guild-hall-roundtrip"));
        file.Save(f.Store.Data);
        var loaded=file.Load().Guilds.Single();
        Check.Equal((byte)2,loaded.GuardianLevel);Check.Equal((byte)1,loaded.Level);
        Check.Equal(contract.ContractEndsAt,loaded.Facility(trainer).ContractEndsAt);
        Check.Equal(8,loaded.Facilities.Count);
        var captured=P.ManagementState(new("123123123",2,1,"祝您游戏愉快 ^^123123",1,1600000,"123123123","12312312123123",
            [(0,""),(2097151,""),(445746,""),(32770,""),(32768,""),(0,"")],100,0,0,true,
            GuildClass:1,GuildPoints:1000000,TodayExperience:5000,PublicFunds:994000,GuildCrystal:100,
            CreatedAt:1798192011,CurrentChannel:31));
        Check.Equal(328,captured.Length);
        Check.Equal("B8B1F07C63EA04D6B39D51F3D69E73ABF2CD8AD50BDFB88261A45C6D38FB75B1",
            Convert.ToHexString(SHA256.HashData(captured)));
    }
}
