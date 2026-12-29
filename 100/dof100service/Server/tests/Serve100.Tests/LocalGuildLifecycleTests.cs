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
        yield return("Guild C805 representative is owned, unique and restored in S67",Representative);
        yield return("Guild creation resets promotion and authorization and keeps offline approval",Reset);
        yield return("Guild draft belongs to one selected character and selection generation",Selection);
        yield return("Guild permit survives wrong replies, expires at 60s and is single use",Permit);
        yield return("Guild invitation survives wrong replies, expires at 120s and is single use",Invite);
        yield return("Guild invitation and details show the same guild and an invite bypasses applications",InviteDetails);
        yield return("Guild invitation and permit are independent and cancel invalidates pending approval",Independent);
        yield return("Guild permit checks both characters through confirmation and commit",Reselect);
        yield return("Guild direct admission keeps the old application when full and reports the real outcome",DirectAdmission);
        yield return("Guild approval and denial reject wide IDs and preserve applications on failed admission",Decisions);
        yield return("Guild applications retain every row beyond 8192 bytes and bind both region widths",ApplicationKeys);
        yield return("Guild queries preserve padded fields, page boundaries and terminal cursors",Pages);
        yield return("Guild CH34 keeps names after town changes, counts dungeon members and reports character exit",Presence);
        yield return("Guild dungeon status follows entry and return for open and newly opened rosters",DungeonRoster);
        yield return("Guild cross-channel dungeon state keeps the real channel without placement or interactions",CrossChannelDungeonRoster);
        yield return("Guild remote roster registers same-channel actors for menus without town placement",RemoteRoster);
        yield return("Guild failed admission does not leak into the next file commit",SaveFailure);
        yield return("Guild recruitment, tag search, direct joining and member memo share one roster",Recruitment);
        yield return("Only an empty or zero-padded cancellation can clear the current draft",CancelShape);
        yield return("Guild creation notifies both founders and never drops an approved founder silently",Founders);
        yield return("Guild membership and pending applications refresh both sides on every decision",Pending);
        yield return("Guild roles persist, control actions and refresh the member and management panels",Roles);
        yield return("Guild transfer, expulsion, departure and disband clear the correct clients",Departures);
        yield return("Guild attendance follows the server day and a pending invite cannot be redirected",Attendance);
        yield return("Guild window binds members to the scene region and receives hall and hongbao state",Window);
        yield return("Guild attendance funds stay opt-in, cap at guardian level and resist stale GM changes",AttendanceFunds);
        yield return("Guild GM edit unlocks the guardian upgrade, reaches online members and rejects stale pages",GmHall);
        yield return("Guild GM edits facilities, contributions and trainer slots without overwriting newer changes",GmExtras);
        yield return("Guild ranking sends float scores at the client offsets, follows GM edits and settles monthly",Ranking);
        yield return("Guild gains experience once per attendance day, per clear and never past the maximum",Experience);
        yield return("Guild clears add contribution and points and feed the monthly ranking",Contribution);
        yield return("Guild experience books on 30 and 507 consume one item and credit the guild",Books);
        yield return("Guild hall button admits members only and lands inside the hall door",HallEntry);
        yield return("Guild guardian stone crafts crystals, cancels without refund and blocks its own upgrade",Crystal);
        yield return("Guild teranium and potion crafts charge the bag, mail the product and reset weekly",PersonalCraft);
        yield return("Guild hall fee debits guild coin items and gold together",Fee);
        yield return("Guild hongbao is given, split once per account, listed with history and expires",Hongbao);
        yield return("Guild hongbao uses the real cash rows, the daily cera cap and the saved wallet",HongbaoWallet);
        yield return("Guild cargo opens, swaps and moves complete items for authorized viewers only",Cargo);
        yield return("Guild small groups create, join by password, chat, invite, kick and dissolve with their leader",SmallGroups);
        yield return("Guild small groups load lists on C1774 action 11 while login retains identity",SmallGroupLogin);
        yield return("Guild hall upgrades and contract options follow the captured native packets",HallFacilities);
        yield return("Guild hall trainer exposes purchasable levels and retains owned buffs on renewal",TrainerLevels);
        yield return("Guild GM switches auto-join every character and block leaving without blocking kicks",Switches);
        yield return("Guild character deletion leaves, promotes or disbands regardless of block-leave",GuildDeletion);
        yield return("Guild auto-join admits newly online characters only while enabled",GuildAutoJoinPresence);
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
        {
            if(command is not LocalGuildFeeCommand fee)return ValueTask.FromResult(new CommandEffect("Seed",new Boot((Seed)command)));
            bool paid=Coins>=fee.Coins&&Gold>=fee.Gold&&(fee.Item==0||Envelopes>0);
            if(paid){Coins-=fee.Coins;Gold-=fee.Gold;Cera+=fee.Cera;if(fee.Item!=0)Envelopes--;}
            var account=context.Snapshot.Get<LocalAccountSnapshot>()!;
            return ValueTask.FromResult(new CommandEffect("Fee",new LocalGuildFeeOutcome(paid,account,
                new(account.OwnerGuid,account.Epoch,account.Selected!.Id,account.Selected.Revision,[]){Cera=Cera})));
        }
        // 代替背包里的公会硬币和金币。
        public static uint Coins,Gold,Envelopes,Cera;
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

    private sealed class Fixture(byte channel=19,byte? targetChannel=null):IAsyncDisposable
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
        internal async Task Register(GameSession session,ushort actor,string name)
        {
            byte location=session==Target?targetChannel??channel:channel;
            await Select(session,actor,name,1);
            await World.RegisterAsync(session,(raw,_)=>
            {
                Received.Enqueue((actor,PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient)));
                return ValueTask.CompletedTask;
            },new IPEndPoint(IPAddress.Loopback,40000+actor),location,session.Account,actor,default);
            await World.EnterTownAsync(session,new LocalCharacterView(actor,name,0,100,0,1,new byte[92],true,38,0,450,234,5,3){Channel=location},[],default);
        }
        public async Task Send(GameSession sender,ushort opcode,byte[] body,ushort error=0,byte[]? success=null,Func<byte[]>? result=null)
        {
            var frames=new List<WirePacket>();
            var context=new RouteContext(sender,(raw,_)=>
            {frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
            var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,123,body),
                TransportKind.Game,PacketDirection.ClientToServer);
            await _service.HandleAsync(request,context,default);
            var actor=sender.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Id;
            foreach(var frame in frames.Where(f=>f.Class==0||f is {Class:1,Opcode:P.MemberGradesOpcode,Sequence:0}))
                Received.Enqueue((actor,frame));
            if(error==0&&opcode==158){Check.Equal(0,frames.Count);return;}
            if(error==0&&opcode is 339 or 365 or 1761)
            {
                Check.True(frames.Count!=0&&frames.All(f=>f.Class==0));
                return;
            }
            var ack=frames.Single(p=>p.Class==1&&p.Opcode==opcode&&p.Sequence==123);
            Check.Bytes(error==0?result?.Invoke()??success??P.Ok():P.Fail(error),ack.Body);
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

    private static async Task Representative()
    {
        await using var f=new Fixture();await f.Start();
        var guild=f.Store.Data.Guilds.Single();
        var account=f.Master.Snapshot.Get<LocalAccountSnapshot>()!;
        var second=account.Selected! with {Id=4,Name="Alt"};
        await f.Master.SubmitAsync(new Seed(account with {Characters=[account.Selected!,second]},
            new LocalChannelState(LocalChannelKind.Town,true){SelectionGeneration=1}));
        guild.Members.Add(new(){Id=4,Name="Alt",Account=account.Account});
        guild.Members.Add(new(){Id=2,Name="Joe",Account=f.Creator.Account});
        await f.Send(f.Master,805,To("Joe"),P.ErrorGeneric);
        await f.Send(f.Master,805,[255,..Text("Tom")],P.ErrorGeneric);
        await f.Send(f.Master,805,[..To("Tom"),1],P.ErrorGeneric);
        await f.Send(f.Master,805,[P.MemberRegion,..Text("Tom")]);
        Check.True(guild.Member(1)!.Representative);
        await f.Send(f.Master,805,[P.MemberRegion,..Text("Alt")]);
        int saves=f.Store.Saves;
        await f.Send(f.Master,805,[P.MemberRegion,..Text("Alt")]);
        Check.Equal(saves,f.Store.Saves);
        var file=new LocalGuildFileStore(Path.Combine(Program.Work,"guild-rep-"+Guid.NewGuid().ToString("N")));
        file.Save(f.Store.Data);
        Check.Equal((ushort)4,file.Load().Guilds.Single().Members.Single(x=>x.Representative).Id);
        var row=new P.MemberRow(4,"Alt","",1,0,0,4,false,255,1,true);
        byte[] list=P.MemberList(67,1,"First",[row]);
        Check.Equal((byte)1,list[^36]);
        list[^36]=0;
        Check.Bytes(P.MemberList(67,1,"First",[row with {Representative=false}]),list);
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
        await f.Draft();
        await f.Send(f.Creator,158,[]);
        await f.Send(f.Creator,731,Text("discarded"),P.ErrorState);
        await f.Send(f.Target,262,[],36);
        await f.Send(f.Master,262,[1],P.ErrorGeneric);
        await f.Send(f.Master,262,[],success:[1,0,0,0,0]);
        await f.Send(f.Target,754,[1],P.ErrorGeneric);
        await f.Send(f.Target,754,[],success:[1,1,1,0,0,0,..Text("First"),..Text("Tom")]);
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

    private static async Task RemoteRoster()
    {
        await using var f=new Fixture(34);await f.Start();
        var guild=f.Store.Data.Guilds.Single();
        await f.Send(f.Master,151,To("Eve"));await f.Send(f.Target,152,[1]);
        var view=new LocalCharacterView(3,"Eve",0,100,0,1,new byte[92],true,38,2,450,234,5,3){Channel=34};
        await f.World.UpdateTownAsync(f.Target,view,default);
        f.Received.Clear();
        P.MemberRow[] members=[new(1,"Tom","",100,0,0,1,true,34,0),new(3,"Eve","",100,0,0,4,true,34,0)];
        await f.Send(f.Master,140,[0,0,0,0],success:P.MemberList(140,guild.Id,guild.Name,members));
        Check.Equal(1,f.Received.Count(x=>x.Actor==1&&x.Frame is {Class:0,Opcode:2}));
        Check.True(f.Received.Any(x=>x.Actor==1&&x.Frame.Opcode==283&&x.Frame.Body.SequenceEqual(P.ActorGuild(3,guild.Id,guild.Name))));
        Check.True(!f.Received.Any(x=>x.Frame.Opcode==23||x.Actor!=1&&x.Frame.Opcode==2));
        f.Received.Clear();
        await f.Send(f.Master,67,[],success:P.MemberList(67,guild.Id,guild.Name,members));
        await f.World.UpdateTownAsync(f.Target,view with {Area=1},default);
        Check.True(await f.World.ViewableAsync(f.Master,3,default)==f.Target);
        await f.World.InviteAsync(f.Master,new(3,15,42,0,0),17,default);
        Check.Bytes(LocalPartyWorldPackets.MenuNotice(3,42,null),f.Notice(1,7));
        await f.World.InviteAsync(f.Target,new(1,0,0,0,0),18,default);
        Check.Equal((byte)0,f.Notice(1,7)[2]);
        await f.World.AnswerAsync(f.Master,new(3,0,true),19,default);
        Check.True(!f.Received.Any(x=>x.Actor==1&&x.Frame.Opcode is 2 or 6 or 23));

        await f.Send(f.Master,153,To("Eve"),success:[1,2,..Text("First"),0,..Text("Eve")]);
        Check.Bytes([3,0],f.Notice(1,6));
        f.Received.Clear();
        await f.Send(f.Master,151,To("Eve"));await f.Send(f.Target,152,[1]);
        var pushed=f.Received.Where(x=>x.Actor==1&&x.Frame.Opcode is 2 or 67 or 23).Select(x=>x.Frame.Opcode);
        Check.True(pushed.SequenceEqual(new ushort[]{2,67}));
        f.Received.Clear();
        await f.World.ClearCharacterAsync(f.Target,default);
        Check.Bytes([3,0],f.Notice(1,6));
    }

    private static async Task DungeonRoster()
    {
        await using var f=new Fixture(34);await f.Start();
        var guild=f.Store.Data.Guilds.Single();
        await f.Send(f.Master,151,To("Eve"));await f.Send(f.Target,152,[1]);
        P.MemberRow[] members=[new(1,"Tom","",100,0,0,1,true,34,0),new(3,"Eve","",100,0,0,4,true,34,0)];
        await f.Send(f.Master,67,[],success:P.MemberList(67,guild.Id,guild.Name,members));
        f.Received.Clear();
        await f.World.SetInDungeonAsync(f.Target,true,default);
        Check.Bytes(LocalDungeonPackets.State(3),f.Notice(1,3));
        Check.True(!f.Received.Any(x=>x.Actor==1&&x.Frame.Opcode is 2 or 6 or 23));
        Check.Bytes([3,0],f.Notice(2,6));
        Check.True(await f.World.ViewableAsync(f.Master,3,default) is null);
        var view=new LocalCharacterView(3,"Eve",0,100,0,1,new byte[92],true,38,2,450,234,5,3){Channel=34};
        f.Received.Clear();
        await f.World.ReturnToTownAsync(f.Target,view,default);
        Check.Bytes([1,3,0,0],f.Notice(1,3));
        Check.True(!f.Received.Any(x=>x.Actor==1&&x.Frame.Opcode is 2 or 6 or 23));
        await f.World.SetInDungeonAsync(f.Target,true,default);
        f.Received.Clear();
        await f.World.ReturnToTownAsync(f.Target,view with {Area=0},default);
        Check.Bytes([1,3,0,0],f.Notice(1,3));
        Check.True(f.Received.Any(x=>x.Actor==1&&x.Frame.Opcode==23));
    }

    private static async Task CrossChannelDungeonRoster()
    {
        await using var f=new Fixture(34,19);await f.Start();
        var guild=f.Store.Data.Guilds.Single();
        await f.Send(f.Master,151,To("Eve"));await f.Send(f.Target,152,[1]);
        P.MemberRow[] members=[new(1,"Tom","",100,0,0,1,true,34,0),new(3,"Eve","",100,0,0,4,true,19,0)];
        f.Received.Clear();
        await f.Send(f.Master,140,[0,0,0,0],success:P.MemberList(140,guild.Id,guild.Name,members));
        Check.Bytes([1,3,0,0],f.Notice(1,3));
        Check.True(await f.World.ViewableAsync(f.Master,3,default) is null);
        await f.World.SetInDungeonAsync(f.Target,true,default);
        Check.Bytes(LocalDungeonPackets.State(3),f.Notice(1,3));
        await f.Send(f.Master,67,[],success:P.MemberList(67,guild.Id,guild.Name,members));
        await f.World.SetInDungeonAsync(f.Target,false,default);
        Check.Bytes([1,3,0,0],f.Notice(1,3));
        Check.True(!f.Received.Any(x=>x.Actor==1&&x.Frame.Opcode is 6 or 23));
        Check.True(await f.World.ViewableAsync(f.Master,3,default) is null);
        await f.World.ClearCharacterAsync(f.Target,default);
        Check.Bytes([3,0],f.Notice(1,6));
    }

    private static async Task Presence()
    {
        await using var f=new Fixture(34);await f.Start();
        var guild=f.Store.Data.Guilds.Single();
        await f.Send(f.Master,151,To("Eve"));
        Check.Bytes(new PacketWriter().Block(P.Encode("First")).Block(P.Encode("Tom")).U32(0).U32(1).U16(1).U8(0)
            .U32(guild.Id).Block(P.Encode("Tom")).U32(0).U32(1).U32(1).U32(100).U8(0).U8(1).Bytes(),
            f.Received.Single(x=>x.Actor==3&&x.Frame.Class==0&&x.Frame.Opcode==147).Frame.Body);
        await f.Send(f.Target,152,[1]);
        Check.Bytes([1,..Text("Eve")],f.Received.Single(x=>x.Actor==1&&x.Frame.Opcode==148).Frame.Body);
        var grades=P.MemberGrades(guild.Id,[("Tom",1),("Eve",4)]);
        Check.Bytes(grades,f.Received.Single(x=>x.Actor==3&&x.Frame.Opcode==1447).Frame.Body);
        var view=new LocalCharacterView(3,"Eve",0,100,0,1,new byte[92],true,38,0,450,234,5,3){Channel=34};
        await f.World.UpdateTownAsync(f.Target,view with {Area=2},default);
        f.Received.Clear();
        await f.World.UpdateTownAsync(f.Target,view,default);
        Check.Bytes(P.ActorGuild(3,guild.Id,guild.Name),f.Received.Single(x=>x.Actor==1&&x.Frame.Opcode==283).Frame.Body);
        Check.Bytes(P.ActorGuild(1,guild.Id,guild.Name),f.Received.Single(x=>x.Actor==3&&x.Frame.Opcode==283).Frame.Body);
        await f.World.SetInDungeonAsync(f.Target,true,default);
        f.Received.Clear();
        await f.Send(f.Master,140,[0,0,0,0],success:P.MemberList(140,guild.Id,guild.Name,
            [new(1,"Tom","",100,0,0,1,true,34,0),new(3,"Eve","",100,0,0,4,true,34,0)]));
        Check.Bytes(LocalDungeonPackets.State(3),f.Notice(1,3));
        Check.True(f.Received.Where(x=>x.Actor==1&&x.Frame.Opcode is 2 or 3 or 6 or 23)
            .Select(x=>x.Frame.Opcode).SequenceEqual(new ushort[]{2,3}));
        Check.Bytes(grades,f.Received.Single(x=>x.Actor==1&&x.Frame.Opcode==1447).Frame.Body);
        var left=new TaskCompletionSource<ushort>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.World.GuildPresenceChanged+=(peer,online)=>
        {
            if(!online)left.TrySetResult(peer.Actor);
            return ValueTask.CompletedTask;
        };
        f.Received.Clear();
        await f.World.ClearCharacterAsync(f.Target,default);
        Check.Equal((ushort)3,await left.Task.WaitAsync(TimeSpan.FromSeconds(3)));
        Check.Bytes(grades,f.Received.Single(x=>x.Actor==1&&x.Frame.Opcode==1447).Frame.Body);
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
        // 频道名按频道目录的服务器号查找，成员行必须带同一个号，否则频道显示为未知。
        Check.Equal(BinaryPrimitives.ReadUInt32LittleEndian(ChannelDirectoryPackets.Directory([new(19,10019)]).AsSpan(4)),(uint)list[^41]);
        Check.Equal((byte)0,list[^40]); // 频道大区与频道号之间的双剑标志
        Check.Equal((byte)19,list[^39]);
        foreach(ushort op in new ushort[]{67,139,140,141})
        {
            byte[] offline=P.MemberList(op,guild.Id,guild.Name,[new(3,"Eve","",100,0,0,4,false,255,1)]);
            int tail=op is 140 or 141?4:0;
            Check.Equal((byte)0,offline[^(36+tail)]);
            Check.Equal((byte)255,offline[^(35+tail)]);
        }
        foreach(ushort op in new ushort[]{339,1761})
        {
            f.Received.Clear();await f.Send(f.Master,op,[]);
            Check.Equal(128,f.Notice(1,1819).Length);
            // 公会频道：U8 1 之后是大区键和频道号，大区键必须能在频道目录里查到。
            Check.True(f.Notice(1,70).AsSpan().IndexOf(new byte[]{0,0,0,0,1,LocalChannelInformationPackets.ServerGroup,0,0,0,19,0,0,0})>=0);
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

    private static byte[] Group(uint action,uint id=0,string name="",string text="",bool secret=false,string password="",uint target=0)
    {
        var body=new byte[118];Array.Fill(body,(byte)0xCC,0,13);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0x0D),id);body[0x12]=secret?(byte)1:(byte)0;
        P.Encode(name).CopyTo(body,0x17);P.Encode(text).CopyTo(body,0x35);P.Encode(password).CopyTo(body,0x68);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0x6D),target);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0x72),action);
        return body;
    }
    private static async Task SmallGroupLogin()
    {
        await using var f=new Fixture();await f.Start();
        var guild=f.Store.Data.Guilds.Single();
        var registry=new LocalGuildRegistry(f.Store.Data);
        Check.Equal(LocalGuildError.None,registry.Join(guild.Id,new(4,"Late","late",0,0,100),1));
        await f.Send(f.Master,1774,Group(1,name:"夜班"),success:P.SmallGroupResult(1));
        var group=guild.SmallGroups.Single();
        await f.Send(f.Master,1774,Group(9,group.Id,target:4),success:P.SmallGroupResult(9));
        await using var late=new GameSession(8,new Executor()){Account="late"};
        f.Received.Clear();
        await f.Register(late,4,"Late");
        await Check.Eventually(()=>f.Received.Any(x=>x.Actor==4&&x.Frame.Opcode==P.MemberGradesOpcode));
        var login=f.Received.Where(x=>x.Actor==4).Select(x=>x.Frame.Opcode).ToArray();
        Check.True(!login.Contains(P.SmallGroupListNoticeOpcode)&&!login.Contains(P.SmallGroupMembersNoticeOpcode));
        Check.True(login.Contains(P.HongbaoCountNoticeOpcode)&&login.Contains(P.ManagementNoticeOpcode)&&login.Contains(P.GradeNoticeOpcode));
        var view=f.Service.WithMembership(new LocalCharacterView(4,"Late",0,100,0,1,new byte[92],true,38,0,450,234,5,3));
        Check.Equal(guild.Id,view.GuildId);Check.Equal(group.Id,view.SmallGroupId);
        f.Received.Clear();
        await f.Send(late,1774,Group(11),success:P.SmallGroupResult(11));
        Check.True(f.Received.Where(x=>x.Actor==4).Select(x=>(int)x.Frame.Opcode).SequenceEqual([283,70,127,1912,1914]));
        Check.Equal(1320,f.Notice(4,1912).Length);
        Check.Bytes(P.SmallGroupMembers([(group.Id,1),(group.Id,4)]),f.Notice(4,1914));
    }

    private static async Task SmallGroups()
    {
        await using var f=new Fixture();await f.Start();
        var guild=f.Store.Data.Guilds.Single();
        static LocalGuildCharacter Who(ushort id,string name)=>new(id,name,name,0,0,100);
        var registry=new LocalGuildRegistry(f.Store.Data);
        Check.Equal(LocalGuildError.None,registry.Join(guild.Id,Who(2,"Joe"),1));
        Check.Equal(LocalGuildError.None,registry.Join(guild.Id,Who(3,"Eve"),1));
        Task Act(GameSession who,uint action,byte[] body,uint error=0)=>f.Send(who,1774,body,success:P.SmallGroupResult(action,error));
        f.Received.Clear();
        await Act(f.Creator,11,Group(11));
        Check.True(f.Received.Where(x=>x.Actor==2).Select(x=>(int)x.Frame.Opcode).SequenceEqual([283,70,127,1912,1914]));
        Check.Bytes([LocalGuildRules.MemberGrade],f.Notice(2,127));
        byte[] gradeRows=[0xFE,0xFF,0x1F,0,..new byte[24],0xFE,0xFF,0x1F,0];
        Check.True(f.Notice(2,70).AsSpan().IndexOf(gradeRows)>=0);
        Check.Equal(0u,guild.PermissionsFor(0));
        guild.GradePermissions[LocalGuildRules.MemberGrade]=LocalGuildRules.Cargo;
        await Act(f.Creator,1,Group(1,name:"夜班"),1); // 会长可撤销该职位的创建权限
        guild.GradePermissions.Remove(LocalGuildRules.MemberGrade);
        await Act(f.Creator,1,Group(1,name:"早班"));
        await Act(f.Creator,8,Group(8,guild.SmallGroups.Single().Id));
        await Act(f.Master,1,Group(1,name:"夜 班"),3);
        await Act(f.Master,1,Group(1,name:"夜班",text:"晚上见",secret:true,password:"a1"));
        var group=guild.SmallGroups.Single();
        Check.Equal("夜班",group.Name);Check.Equal("晚上见",group.Text);Check.Equal((ushort)1,group.Leader);
        var row=f.Notice(1,1908);
        Check.Equal(136,row.Length);Check.Equal(1,row[0]);Check.Equal(1,row[4+0xB]);
        Check.Bytes(P.Encode("夜班"),row[(4+0xC)..(4+0x10)]);Check.Bytes(P.Encode("Tom"),row[(4+0x5D)..(4+0x60)]);Check.Equal(1,row[4+0x7C]);
        await Act(f.Master,1,Group(1,name:"第二"),4);
        await Act(f.Creator,7,Group(7,group.Id,password:"zz"),8);
        await Act(f.Creator,7,Group(7,group.Id,password:"a1"));
        var joined=f.Notice(1,1909);
        Check.Equal(45,joined.Length);Check.Equal(2,joined[6]);Check.Equal(7,joined[11]);Check.Bytes(P.Encode("Joe"),joined[15..18]);
        // 小组聊天只有组员收到。
        f.Received.Clear();
        await f.World.ChatAsync(f.Creator,73,P.Encode("在吗"),default);
        var line=f.Notice(1,1910);
        Check.Equal(313,line.Length);Check.Equal(2,line[4]);Check.Bytes(P.Encode("Joe"),line[10..13]);Check.Bytes(P.Encode("在吗"),line[57..61]);
        Check.True(f.Received.All(x=>x.Actor!=3));
        await Act(f.Creator,9,Group(9,group.Id,target:3),1);
        await Act(f.Master,9,Group(9,group.Id,target:3));
        await Act(f.Master,11,Group(11));
        Check.Equal(1320,f.Notice(1,1912).Length);
        var members=f.Notice(1,1914);
        Check.Equal(12004,members.Length);Check.Equal(3,members[0]);Check.Equal(1,members[8]);Check.Equal(2,members[20]);Check.Equal(3,members[32]);
        await f.Send(f.Creator,1775,[..new byte[13],..BitConverter.GetBytes(group.Id)],
            success:P.SmallGroupInfo(new(group.Id,100,true,"夜班","晚上见","Tom",1)));
        Check.Equal(96,P.SmallGroupInfo(null).Length);
        await Act(f.Master,10,Group(10,group.Id,target:3));
        await Act(f.Master,8,Group(8,group.Id),1); // 还有组员时组长不能直接退出
        await Act(f.Master,3,Group(3,group.Id,target:2));
        Check.Equal((ushort)2,group.Leader); // 普通会员也可担任组长
        await Act(f.Creator,3,Group(3,group.Id,target:1));
        await f.Send(f.Master,126,[..To("Joe"),2],success:P.GradeChanged(0,"Joe",2));
        await Act(f.Master,3,Group(3,group.Id,target:2));
        await Act(f.Creator,6,Group(6,group.Id));
        Check.True(!group.Private);
        await Act(f.Creator,4,Group(4,group.Id,name:"早班"));Check.Equal("早班",group.Name);
        // 组长降为普通会员，小组解散并通知组员。
        f.Received.Clear();
        await f.Send(f.Master,126,[..To("Joe"),4],success:P.GradeChanged(0,"Joe",4));
        Check.Equal(0,guild.SmallGroups.Count);
        Check.Equal(2,f.Notice(1,1908)[0]);Check.Equal(0,f.Notice(1,1914)[0]);
        // 组长退出公会同样解散；普通组员退出只离组。
        await Act(f.Master,1,Group(1,name:"a"));
        await Act(f.Target,7,Group(7,guild.SmallGroups.Single().Id));
        await f.Send(f.Target,153,To(""),success:P.Left(1,"Eve",guild.Name));
        Check.Equal(1,guild.SmallGroups.Single().Members.Count);
        // 单人组长从“退出小组”确认框发的是动作 8。不能误退公会，也不能留下空小组。
        uint lastId=guild.SmallGroups.Single().Id;
        await Act(f.Master,8,Group(8,group.Id),1); // 已解散的旧组
        f.Received.Clear();
        await Act(f.Master,8,Group(8,lastId));
        Check.Equal(0,f.Store.Data.Guilds.Single().SmallGroups.Count);
        Check.Equal((ushort)1,guild.Master!.Id);
        foreach(ushort actor in new ushort[]{1,2})
        {
            var removed=f.Notice(actor,1908);
            Check.Equal(2,removed[0]);Check.Equal(lastId,BinaryPrimitives.ReadUInt32LittleEndian(removed.AsSpan(4)));
            Check.Bytes(P.SmallGroupList([]),f.Notice(actor,1912));
            Check.Bytes(P.SmallGroupMembers([]),f.Notice(actor,1914));
        }
        await Act(f.Master,1,Group(1,name:"私密",secret:true),8);
        var open=Group(1,name:"重建");
        open[0x11]=1;open[0x12]=9; // 实机公开创建，无密码
        await Act(f.Master,1,open);
        var rebuilt=guild.SmallGroups.Single();
        Check.True(rebuilt.Id!=lastId&&!rebuilt.Private);
        await Act(f.Creator,7,Group(7,rebuilt.Id));
        await Act(f.Creator,8,Group(8,rebuilt.Id));
        Check.Equal((ushort)1,rebuilt.Members.Single());
    }

    private static async Task AttendanceFunds()
    {
        await using var f=new Fixture();await f.Start();
        var guild=f.Store.Data.Guilds.Single();var actor=guild.Master!;
        var at=DateTimeOffset.FromUnixTimeSeconds(1_900_000_000);
        guild.Attend(actor,at);Check.Equal(0u,guild.PublicFunds);
        var edit=new LocalGuildService.GmHallEdit(guild.Id,guild.Experience,0,0,0,guild.Experience,0,0,0,600_000,0);
        await f.Service.GmEditHallAsync(edit,default);
        await Check.ThrowsAsync<InvalidDataException>(()=>f.Service.GmEditHallAsync(edit,default));
        guild.Attend(actor,at);Check.Equal(0u,guild.PublicFunds);
        guild.Attend(actor,at.AddDays(1));guild.Attend(actor,at.AddDays(1));Check.Equal(600_000u,guild.PublicFunds);
        guild.Attend(actor,at.AddDays(2));Check.Equal(1_000_000u,guild.PublicFunds);
        guild.Facility(LocalGuildHallRules.GuardianStoneNpcId).Level=2;
        guild.Attend(actor,at.AddDays(3));Check.Equal(1_200_000u,guild.PublicFunds);
        guild.PublicFunds=2_000_000;guild.Attend(actor,at.AddDays(4));Check.Equal(2_000_000u,guild.PublicFunds);
        var file=new LocalGuildFileStore(Path.Combine(Program.Work,"guild-attendance-funds"));file.Save(f.Store.Data);
        var loaded=file.Load().Guilds.Single();Check.Equal(600_000u,loaded.AttendanceFunds);
        loaded.PublicFunds=0;loaded.Attend(loaded.Master!,at.AddDays(4));Check.Equal(0u,loaded.PublicFunds);
    }

    private static async Task GmHall()
    {
        await using var f=new Fixture();await f.Start();
        f.Clock.Seconds=1_800_000_000;
        var guild=f.Store.Data.Guilds.Single();const uint stone=LocalGuildHallRules.GuardianStoneNpcId;
        await f.Send(f.Master,1762,HallBody(1,stone),success:P.HallAction(1,(ushort)LocalGuildError.GuardianExperience));
        f.Received.Clear();
        await f.Service.GmEditHallAsync(new(guild.Id,1555274,100000,1,7,0,0,0,0),default);
        Check.Equal((byte)10,guild.Level);Check.Equal(7u,guild.GuildPoints);Check.Equal(1,f.Store.Saves);
        Check.True(f.Received.Any(x=>x.Actor==1&&x.Frame.Opcode==70)&&f.Received.All(x=>x.Actor==1));
        await Check.ThrowsAsync<InvalidDataException>(()=>f.Service.GmEditHallAsync(new(guild.Id,0,0,0,0,0,0,0,0),default));
        // 只有积分变了（刚通关），旧页面也不能覆盖。
        await Check.ThrowsAsync<InvalidDataException>(()=>f.Service.GmEditHallAsync(new(guild.Id,0,0,0,0,1555274,100000,1,6),default));
        await Check.ThrowsAsync<InvalidDataException>(()=>f.Service.GmHurryAsync(99,0,0,default));
        Check.Equal(100000u,guild.PublicFunds);Check.Equal(1,f.Store.Saves);
        await f.Send(f.Master,1762,HallBody(1,stone),success:P.HallAction(1));
        Check.Equal(0u,guild.PublicFunds);Check.Equal(0u,guild.GuildCrystal);
        await f.Service.GmHurryAsync(guild.Id,0,0,default);
        Check.Equal((byte)2,guild.GuardianLevel);Check.Equal(0u,guild.Facility(stone).UpgradeEndsAt);
    }

    private static async Task GmExtras()
    {
        await using var f=new Fixture();await f.Start();
        f.Clock.Seconds=1_800_000_000;
        var guild=f.Store.Data.Guilds.Single();var member=guild.Member(1)!;
        const uint trainer=LocalGuildHallRules.TrainerNpcId;
        var service=f.Service;
        int[] empty=new int[16],slots=new int[16];slots[0]=2;slots[2]=3;
        await Check.ThrowsAsync<InvalidDataException>(()=>service.GmSetTrainerAsync(guild.Id,1,slots,empty,default));
        await service.GmSetFacilityAsync(guild.Id,trainer,3,7,1,0,default);
        uint expiry=(uint)(f.Clock.Seconds+7*86400);
        Check.Equal(expiry,guild.Facility(trainer).ContractEndsAt);
        Check.Bytes([1,1,1,0,1,1,1,0,1,1,1,0,1,1,1,0],f.Notice(1,1822));
        await Check.ThrowsAsync<InvalidDataException>(()=>service.GmSetFacilityAsync(guild.Id,trainer,4,7,3,0,default));
        await Check.ThrowsAsync<InvalidDataException>(()=>service.GmSetFacilityAsync(guild.Id,trainer,4,91,3,expiry,default));
        slots[3]=2;
        await Check.ThrowsAsync<InvalidDataException>(()=>service.GmSetTrainerAsync(guild.Id,1,slots,empty,default));
        slots[3]=0;
        await service.GmSetTrainerAsync(guild.Id,1,slots,empty,default);
        Check.Bytes([2,1,3,0,1,1,1,0,1,1,1,0,1,1,1,0],f.Notice(1,1822));
        await Check.ThrowsAsync<InvalidDataException>(()=>service.GmSetTrainerAsync(guild.Id,1,empty,empty,default));
        await service.GmSetFacilityAsync(guild.Id,trainer,4,null,3,expiry,default);
        Check.Equal(expiry,guild.Facility(trainer).ContractEndsAt);
        await Check.ThrowsAsync<InvalidDataException>(()=>service.GmSetTrainerAsync(guild.Id,1,Enumerable.Repeat(3,16).ToArray(),slots,default));
        await service.GmSetFacilityAsync(guild.Id,trainer,4,0,4,expiry,default);
        Check.Bytes(P.EmptyTrainerBuffInfo(),f.Notice(1,1822));Check.Equal((byte)3,member.TrainerBuffStates[2]);
        await service.GmSetContributionAsync(guild.Id,1,500,30,120,0,0,0,default);
        Check.Equal(120u,LocalGuildRankingRules.Actual(guild,LocalGuildScore.Contribution,f.Clock.GetUtcNow()));
        await Check.ThrowsAsync<InvalidDataException>(()=>service.GmSetContributionAsync(guild.Id,1,500,40,130,500,20,120,default));
        await Check.ThrowsAsync<InvalidDataException>(()=>service.GmSetContributionAsync(guild.Id,2,500,30,120,0,0,0,default));
        member.Contribute(10,f.Clock.GetUtcNow());
        Check.Equal(510u,member.Contribution);Check.Equal(40u,member.WeeklyContribution);Check.Equal(130u,member.MonthlyContribution);
    }

    private static async Task Ranking()
    {
        await using var f=new Fixture();await f.Start();
        var guild=f.Store.Data.Guilds.Single();var tom=guild.Member(1)!;
        var now=new DateTimeOffset(2026,12,25,12,0,0,TimeSpan.FromHours(8));
        f.Clock.Seconds=now.ToUnixTimeSeconds();
        tom.LastSeen=f.Clock.Seconds;tom.AdventureLevel=35;
        guild.Members.Add(new(){Id=9,Name="Alt",Account=tom.Account,AdventureLevel=35,LastSeen=now.AddDays(-10).ToUnixTimeSeconds()});
        // 2 人、本周活跃 1 人、同账号冒险团只算一次。
        Check.Equal(38u,LocalGuildRankingRules.Total(guild,now));

        await f.Service.GmEditRankingAsync(guild.Id,[null,null,500,60,null,7000],[11,12,13,14,15,16],3,default);
        var current=new P.RankingScores(1,[2,1,500,60,35,7000]);var last=new P.RankingScores(1,[11,12,13,14,15,16]);
        var body=P.GuildRanking(guild.Id,current,last,3);
        await f.Send(f.Master,P.GuildRankingOpcode,[1,0],success:body);
        Check.Equal(117,body.Length);
        float F(int offset)=>BinaryPrimitives.ReadSingleLittleEndian(body.AsSpan(1+offset));
        uint U(int offset)=>BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1+offset));
        Check.Equal(1u,U(4));Check.Equal(7598f,F(8));Check.Equal(1u,U(12));Check.Equal(81f,F(16));Check.Equal(3u,U(20));
        // 客户端 0xE1CA10 按标尺读取的偏移。
        foreach(var (offset,value) in new[]{(0x1c,2f),(0x20,1f),(0x5c,500f),(0x24,60f),(0x4c,35f),(0x50,7000f),
            (0x34,11f),(0x38,12f),(0x70,13f),(0x3c,14f),(0x60,15f),(0x64,16f)})Check.Equal(value,F(offset));
        await f.Send(f.Master,P.GuildRankingSearchOpcode,[1,0,1,0],
            success:P.GuildRankingSearch(1,0,[new P.RankingRow(1,1,7598,"First","Tom",2,guild.GuildClass)]));

        f.Clock.Seconds=new DateTimeOffset(2027,1,1,6,0,0,TimeSpan.FromHours(8)).ToUnixTimeSeconds();
        // 新的一月本周还没人上线：2 人 + 冒险团 35。
        await f.Send(f.Master,P.GuildRankingSearchOpcode,[1,0,1,0],
            success:P.GuildRankingSearch(1,0,[new P.RankingRow(1,1,37,"First","Tom",2,guild.GuildClass)]));
        Check.Equal(7000u,guild.Ranking.Last[5]);Check.Equal(500u,guild.Ranking.Last[2]);
        Check.Equal(1u,guild.Ranking.PreviousRank);Check.True(guild.Ranking.Current.All(value=>value is null));
        var file=new LocalGuildFileStore(Path.Combine(Program.Work,"guild-ranking-roundtrip"));
        file.Save(f.Store.Data);
        Check.Equal(guild.Ranking.LastTotal,file.Load().Guilds.Single().Ranking.LastTotal);
    }

    private static async Task Experience()
    {
        await using var f=new Fixture();await f.Start();
        var guild=f.Store.Data.Guilds.Single();var tom=guild.Member(1)!;
        guild.Experience=guild.TodayExperience=0;guild.TodayExperienceDay=tom.AttendedDay=0;
        var morning=new DateTimeOffset(2026,12,25,6,0,0,TimeSpan.FromHours(8));
        guild.Attend(tom,morning);guild.Attend(tom,morning.AddHours(23));
        Check.Equal(LocalGuildExperienceRules.Attendance,guild.Experience);
        guild.Attend(tom,morning.AddHours(24));
        Check.Equal(2*LocalGuildExperienceRules.Attendance,guild.Experience);
        Check.Equal(LocalGuildExperienceRules.Attendance,guild.TodayExperience);
        Check.Equal(1_000_000u,LocalGuildExperienceRules.Clear(100,100));
        Check.Equal(1000u,LocalGuildExperienceRules.Clear(100,10));
        Check.Equal(8000u,LocalGuildExperienceRules.Clear(20,0));
        f.Received.Clear();guild.Experience=0;
        await f.Service.AddExperienceAsync(1,1_000_000,default);
        await f.Service.AddExperienceAsync(3,5,default);
        Check.Equal(1_000_000u,guild.Experience);
        Check.True(f.Received.Any(x=>x.Actor==1&&x.Frame.Opcode==70));
        guild.Experience=LocalGuildExperienceRules.Maximum-1;
        await f.Service.AddExperienceAsync(1,2000,default);
        Check.Equal(LocalGuildExperienceRules.Maximum,guild.Experience);
        Check.True(!f.Service.CanGainExperience(1)&&!f.Service.CanGainExperience(3));
    }
    private static async Task Contribution()
    {
        // 普通副本 10+10，专项副本只有经验；教程剧情不算。
        var run=LocalDungeonState.Empty with {RunId=Guid.NewGuid(),Definition=new(3,1,2,0,0,new LocalDungeonRoom(0,0,901,[])){BasisLevel=100}};
        Check.Equal(new LocalGuildClearReward(1_000_000,10,10),LocalGuildContributionRules.Clear(run,100));
        Check.Equal(new LocalGuildClearReward(1_000_000,0,0),
            LocalGuildContributionRules.Clear(run with {Definition=run.Definition with {DedicatedDropsOnly=true}},100));
        Check.Equal(new LocalGuildClearReward(1_000_000,0,0),
            LocalGuildContributionRules.Clear(run with {Definition=run.Definition with {UsesOrdinaryRewards=false}},100));
        Check.True(LocalGuildContributionRules.IsOrdinary(run with {Definition=run.Definition with {UsesOrdinaryRewards=false,DiscoveredOrdinary=true}}));

        // 五种团本：进行中→打完算一次；停在打完、或重登直接恢复成打完都不算。
        static SessionSnapshot With(params IModuleState[] states)
            =>new(true,0,null,states.ToImmutableDictionary(x=>x.GetType()));
        var ozma=new LocalRaidState((76u<<16)|1,new(7,"攻坚",0,0,0,7)){Instance=Guid.NewGuid(),Guide=new(){Normal=true}};
        var siroco=new LocalRaidState((67u<<16)|1,new(6,"攻坚",1,0,0,7)){Instance=Guid.NewGuid(),Siroco=new(true)};
        var id=Guid.NewGuid();
        (IModuleState Running,IModuleState Middle,IModuleState Done)[] raids=
        [
            (siroco,siroco with {Siroco=siroco.Siroco! with {Cleared=[100000401]}},siroco with {Siroco=siroco.Siroco! with {Cleared=[100000401,100000411]}}),
            (new LocalBlackCrowState(id,1,1,0,LocalBlackCrowPhase.Running),new LocalBlackCrowState(id,1,1,0,LocalBlackCrowPhase.Running){Leaves=1},
                new LocalBlackCrowState(id,1,1,0,LocalBlackCrowPhase.Cleared)),
            (new LocalEvildomWarState(id,1,1,0,6,LocalEvildomWarPhase.Running,[]),new LocalEvildomWarState(id,1,1,0,6,LocalEvildomWarPhase.Running,[new(1,0,true)]),
                new LocalEvildomWarState(id,1,1,0,6,LocalEvildomWarPhase.FinalCleared,[])),
            (new LocalExileState(id,1,1,0,6,LocalExilePhase.Running,[]){Rule=null!},new LocalExileState(id,1,1,0,6,LocalExilePhase.Running,[new(1,0,0,true)]){Rule=null!},
                new LocalExileState(id,1,1,0,6,LocalExilePhase.FinalCleared,[]){Rule=null!}),
        ];
        foreach(var (running,middle,done) in raids)
        {
            Check.True(LocalGuildContributionRules.RaidCleared(With(running),With(done)),done.GetType().Name);
            Check.True(!LocalGuildContributionRules.RaidCleared(With(running),With(middle)),done.GetType().Name);
            Check.True(!LocalGuildContributionRules.RaidCleared(With(done),With(done)),done.GetType().Name);
            Check.True(!LocalGuildContributionRules.RaidCleared(With(),With(done)),done.GetType().Name);
        }
        Check.True(LocalGuildContributionRules.RaidCleared(With(ozma),With(ozma with {Guide=ozma.Guide with {Cleared=[100000610]}})));

        await using var f=new Fixture();await f.Start();
        var guild=f.Store.Data.Guilds.Single();var tom=guild.Member(1)!;
        void At(int year,int month,int day)=>f.Clock.Seconds=new DateTimeOffset(year,month,day,12,0,0,TimeSpan.FromHours(8)).ToUnixTimeSeconds();
        At(2026,12,20);
        guild.Experience=LocalGuildExperienceRules.Maximum;guild.GuildPoints=0;f.Received.Clear();
        // 经验已满时贡献度和积分照加，并推给在线成员。
        await f.Service.ClearAsync(1,new(1_000_000,10,10),default);
        await f.Service.ClearAsync(1,new(0,250,0),default);
        await f.Service.ClearAsync(3,new(0,250,10),default);
        Check.Equal(LocalGuildExperienceRules.Maximum,guild.Experience);
        Check.Equal(10u,guild.GuildPoints);Check.Equal(260u,tom.Contribution);
        await f.Send(f.Target,739,[],success:[1,0,0,0,0]);
        await f.Send(f.Master,739,[],success:new PacketWriter().U8(1).U32(1).U32((uint)f.Clock.Seconds)
            .Raw([..P.Encode("Tom"),..new byte[27]]).U8(2).U8(0).U32(10).U32(10).U32(0).Bytes());
        Check.True(f.Received.Any(x=>x.Actor==1&&x.Frame.Opcode==70));
        uint Score()=>LocalGuildRankingRules.Actual(guild,LocalGuildScore.Contribution,f.Clock.GetUtcNow());
        Check.Equal(260u,Score());
        // 周一换周，月贡献继续累加；排名上限 1000。
        At(2026,12,22);
        await f.Service.ClearAsync(1,new(0,10,10),default);
        Check.Equal(10u,tom.WeeklyContribution);Check.Equal(270u,tom.MonthlyContribution);Check.Equal(270u,Score());
        // 跨月后第一次通关先结算上月，再从 0 开始记新的一月。
        At(2027,1,2);
        await f.Service.ClearAsync(1,new(0,10,10),default);
        Check.Equal(270u,guild.Ranking.Last[(int)LocalGuildScore.Contribution]);
        Check.Equal(10u,Score());Check.Equal(280u,tom.Contribution);Check.Equal(30u,guild.GuildPoints);
        for(int i=0;i<4;i++)await f.Service.ClearAsync(1,new(0,250,0),default);
        Check.Equal(1000u,Score());Check.Equal(1010u,tom.MonthlyContribution);
        var file=new LocalGuildFileStore(Path.Combine(Program.Work,"guild-contribution-roundtrip"));
        file.Save(f.Store.Data);
        var saved=file.Load().Guilds.Single().Member(1)!;
        Check.Equal(3,file.Load().Guilds.Single().PointHistory.Count);
        Check.Equal(1280u,saved.Contribution);Check.Equal(tom.ContributionMonth,saved.ContributionMonth);
    }
    private sealed class SeedAssets(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is LocalAssetsReadCommand?ValueTask.FromResult(new CommandEffect("Seed",new LocalAssetsOutcome(LocalAssetsStatus.Projected,
                f.Account,f.Assets,Apply:true,ApplyAccount:true))):inner.ExecuteAsync(command,context,token);
    }
    private sealed class Escaped:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)=>ValueTask.FromResult(new RouteResult("Escaped"));
    }
    private static async Task Books()
    {
        await using var f=new Fixture();await f.Start();
        var guild=f.Store.Data.Guilds.Single();
        var seed=await QuestCinematicTests.Fixture.Create("guild-book");
        ushort id=seed.Account.Selected!.Id;guild.Member(1)!.Id=id;
        await f.Service.RenameAccountAsync(f.Master.Account,"renamed");
        var added=LocalAssetsRules.PlanChange(seed.Account,seed.Assets,[],
            [new(LocalAncientHeroLuckyBoxTests.Template(1202),2,new(0,0)),new(LocalAncientHeroLuckyBoxTests.Template(490000175),1,new(0,0))],new(),nextCharacter:seed.Account.Selected);
        using(var write=await seed.Store.PrepareGameplayChangeAsync(seed.Account,seed.Assets,seed.Account.Selected!,added,default))write.Commit();
        await using var owner=new GameSession(8,new SeedAssets(seed,new LocalGuildBookExecutor(seed.Store,f.Service.CanGainExperience,new FoundationExecutor())));
        await seed.Reconnect(owner.Id);await owner.SubmitAsync(new LocalAssetsReadCommand());
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>
        {frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var routes=LocalGuildBookModule.Routes(new ushort[]{30,507}.Select(op=>new KeyValuePair<RouteKey,IFrameHandler>(
            new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Escaped())),f.Service).ToDictionary(x=>x.Key.Opcode,x=>x.Value);
        ushort Slot(uint item)=>seed.Assets.Items.Single(x=>x.Template.TemplateId==item).Slot;
        uint Left(uint item)=>owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.SingleOrDefault(x=>x.Template.TemplateId==item)?.Count??0;
        async Task<string> Use(ushort op,byte[] body)
        {
            frames.Clear();
            return (await routes[op].HandleAsync(PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,9,body),
                TransportKind.Game,PacketDirection.ClientToServer),context,default)).Outcome;
        }
        byte[] plain=new PacketWriter().U16(Slot(1202)).Bytes(),packet=new PacketWriter().U16(Slot(490000175)).U8(0).U32(0).U32(77).U32(0).U32(0).Bytes();
        guild.Experience=0;
        Check.Equal("LocalGuildBookUsed",await Use(30,plain));
        Check.Equal(2000u,guild.Experience);Check.Equal(1u,Left(1202));Check.Equal((byte)1,frames[0].Body[0]);
        Check.Equal("LocalGuildBookUsed",await Use(507,packet));
        Check.Equal(2500u,guild.Experience);Check.Equal(0u,Left(490000175));
        Check.Bytes(LocalQuestTicketPackets.Accepted(LocalQuestTicketPackets.Read(packet)),frames[0].Body);
        Check.Equal("Escaped",await Use(507,packet));
        guild.Experience=LocalGuildExperienceRules.Maximum;
        Check.Equal("LocalGuildBookRejected",await Use(30,plain));
        Check.Equal(1u,Left(1202));Check.Equal((byte)0,frames[0].Body[0]);
    }
    private sealed class HallTowns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>town==38&&area==1;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    private static async Task HallEntry()
    {
        var seed=await QuestCinematicTests.Fixture.Create("guild-hall");
        bool member=false;
        await using var owner=new GameSession(8,new SeedAssets(seed,new LocalEntryExecutor(seed.Store,new LocalEntryTests.SyntheticTemplates(),new HallTowns(),guildMember:_=>member)));
        await seed.Reconnect(owner.Id);await owner.SubmitAsync(new LocalAssetsReadCommand());
        var from=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        // 客户端 E18660：城镇 8、区域 0、坐标 2110,270。
        var button=new LocalTownChangeCommand(8,0,2110,270,0,from.Town,(byte)from.Area);
        Check.Equal(LocalEntryStatus.Invalid,((LocalEntryOutcome)(await owner.SubmitAsync(button)).Outcome!).Status);
        member=true;
        Check.Equal(LocalEntryStatus.TownAreaChanged,((LocalEntryOutcome)(await owner.SubmitAsync(button)).Outcome!).Status);
        Check.Equal(LocalTownRules.GuildHall,LocalTownRules.Point(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!));
        Check.Equal(LocalEntryStatus.TownAreaReplay,((LocalEntryOutcome)(await owner.SubmitAsync(button)).Outcome!).Status);
    }

    private static async Task Crystal()
    {
        await using var f=new Fixture();await f.Start();
        f.Clock.Seconds=1_800_000_000;
        var guild=f.Store.Data.Guilds.Single();const uint stone=LocalGuildHallRules.GuardianStoneNpcId;
        guild.Experience=1_600_000;guild.GuildCrystal=10;guild.PublicFunds=9_999;
        // 客户端 action 4/5 的设施号为 0，参数是产品编号。
        await f.Send(f.Master,1762,HallBody(4,0,1009),success:P.HallAction(4,14));
        await f.Send(f.Master,1762,HallBody(4,0,1004),success:P.HallAction(4,17));
        guild.PublicFunds=500_000;
        await f.Send(f.Master,1762,HallBody(5,0,1004),success:P.HallAction(5,14));
        uint ends=(uint)f.Clock.Seconds+86400;
        await f.Send(f.Master,1762,HallBody(4,0,1004),success:P.HallAction(4));
        Check.Equal(490_000u,guild.PublicFunds);Check.Equal(10u,guild.GuildCrystal);
        Check.Bytes(P.BenefitInfo(new(1004,1,ends)),f.Notice(1,P.BenefitInfoNoticeOpcode));
        Check.Bytes(P.BenefitInfoAll([new(1004,1,ends)],[]),f.Notice(1,P.BenefitInfoAllNoticeOpcode));
        await f.Send(f.Master,1762,HallBody(4,0,1004),success:P.HallAction(4,18));
        await f.Send(f.Master,1762,HallBody(1,stone),success:P.HallAction(1,19));
        await f.Send(f.Master,1762,HallBody(5,0,1004),success:P.HallAction(5));
        Check.Equal(490_000u,guild.PublicFunds);
        Check.Bytes(P.BenefitInfo(new(1004,0,0)),f.Notice(1,P.BenefitInfoNoticeOpcode));
        await f.Send(f.Master,1762,HallBody(4,0,1004),success:P.HallAction(4));
        f.Clock.Seconds+=86399;await f.Send(f.Master,339,[]);
        Check.Equal(10u,guild.GuildCrystal);
        f.Clock.Seconds++;await f.Send(f.Master,339,[]);
        Check.Equal(11u,guild.GuildCrystal);
        Check.Bytes(P.EmptyBenefitInfoAll(),f.Notice(1,P.BenefitInfoAllNoticeOpcode));
        await f.Send(f.Master,1762,HallBody(4,0,1004),success:P.HallAction(4));
        await f.Service.GmHurryAsync(guild.Id,0,0,default);
        Check.Equal(12u,guild.GuildCrystal);Check.True(guild.CrystalCraft is null);
        await f.Send(f.Master,1762,HallBody(1,stone),success:P.HallAction(1));
        await f.Send(f.Master,1762,HallBody(4,0,1004),success:P.HallAction(4,23));
    }

    private static async Task PersonalCraft()
    {
        await using var f=new Fixture();await f.Start();
        f.Clock.Seconds=1_800_000_000;
        var guild=f.Store.Data.Guilds.Single();var member=guild.Member(1)!;
        const uint sprite=LocalGuildHallRules.GuardianSpriteNpcId;
        long reset=LocalGuildHallRules.NextThursday(f.Clock.Seconds);
        var local=DateTimeOffset.FromUnixTimeSeconds(reset).ToOffset(TimeSpan.FromHours(8));
        Check.True(local.DayOfWeek==DayOfWeek.Thursday&&local.Hour==6&&reset>f.Clock.Seconds&&reset-f.Clock.Seconds<=604800);
        Executor.Coins=399;Executor.Gold=0;
        await f.Send(f.Master,1762,HallBody(4,0,2001),success:P.HallAction(4,17));
        await f.Send(f.Master,1762,HallBody(4,0,2003),success:P.HallAction(4,14));
        Check.Equal(0,member.Benefits.Count);
        Executor.Coins=1000;
        await f.Send(f.Master,1762,HallBody(4,0,2001),success:P.HallAction(4));
        uint ends=(uint)f.Clock.Seconds+86400;
        Check.Equal(600u,Executor.Coins);
        Check.Bytes(P.BenefitInfo(new(2001,0,ends)),f.Notice(1,P.BenefitInfoNoticeOpcode));
        await f.Send(f.Master,1762,HallBody(4,0,2001),success:P.HallAction(4,18));
        await f.Send(f.Master,1762,HallBody(5,0,2001),success:P.HallAction(5));
        Check.Equal(600u,Executor.Coins);
        await f.Send(f.Master,1762,HallBody(4,0,2001),success:P.HallAction(4));
        await f.Send(f.Master,1762,HallBody(4,0,7002),success:P.HallAction(4,17));
        Executor.Gold=100_000;
        await f.Send(f.Master,1762,HallBody(4,0,7002),success:P.HallAction(4));
        Check.Equal(0u,Executor.Coins);Check.Equal(0u,Executor.Gold);
        Check.Equal(0,(await f.Service.DeliveriesAsync(default)).Length);
        // GM 加速只影响点的那个设施。
        await f.Service.GmHurryAsync(guild.Id,sprite,3600,default);
        Check.Equal(ends-3600,member.Benefits.Single(e=>e.BenefitId==2001).ExpireAt);
        Check.Equal(ends,member.Benefits.Single(e=>e.BenefitId==7002).ExpireAt);
        await f.Service.GmHurryAsync(guild.Id,sprite,0,default);
        var stone=(await f.Service.DeliveriesAsync(default)).Single();
        Check.Equal((ushort)1,stone.Actor);Check.Equal(10158964u,stone.Delivery.Item);Check.Equal(4u,stone.Delivery.Count);
        await f.Service.DeliveredAsync(1,stone.Delivery.Key,default);
        Check.Equal(0,member.Deliveries.Count);
        Check.Bytes(P.BenefitInfoAll([],[new(2001,1,0),new(7002,0,ends)]),f.Notice(1,P.BenefitInfoAllNoticeOpcode));
        Executor.Coins=1000;
        await f.Send(f.Master,1762,HallBody(4,0,2001),success:P.HallAction(4,18));
        Check.Equal(1000u,Executor.Coins);
        f.Clock.Seconds+=86400;
        var potion=(await f.Service.DeliveriesAsync(default)).Single();
        Check.Equal(490013243u,potion.Delivery.Item);Check.Equal(30u,potion.Delivery.Count);
        f.Clock.Seconds=Math.Max(reset,f.Clock.Seconds);
        await f.Send(f.Master,1762,HallBody(4,0,2001),success:P.HallAction(4));
        await f.Send(f.Master,1762,HallBody(1,sprite),success:P.HallAction(1,(ushort)LocalGuildError.HallRequirement));
        // 产物和公会硬币都要能进背包、能发邮件。
        using var pvf=new Serve100.Infrastructure.Resources.PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var items=new Serve100.Infrastructure.Resources.LocalPvfItemTemplates(pvf);
        foreach(uint id in LocalGuildHallRules.BenefitSpecs.Values.Where(x=>LocalGuildHallRules.IsPersonalCraft(x.BenefitId)).Select(x=>x.OutputItemId).Append(LocalGuildFeeCommand.CoinItem).Distinct())
        {items.PrepareGm(id);var item=items.GetGm(id)!;Check.True(LocalMailboxRules.GmMailMaximumCount(item)>=30&&LocalItemRules.BagLocation(item)==0);}
    }
    private static async Task Fee()
    {
        var seed=await QuestCinematicTests.Fixture.Create("guild-fee");
        var added=LocalAssetsRules.PlanChange(seed.Account,seed.Assets,[],
            [new(LocalAncientHeroLuckyBoxTests.Template(LocalGuildFeeCommand.CoinItem),500,new(0,0))],new(Gold:150_000-seed.Assets.Gold),nextCharacter:seed.Account.Selected);
        using(var write=await seed.Store.PrepareGameplayChangeAsync(seed.Account,seed.Assets,seed.Account.Selected!,added,default))write.Commit();
        await using var owner=new GameSession(8,new SeedAssets(seed,new LocalGuildFeeExecutor(seed.Store,new FoundationExecutor())));
        await seed.Reconnect(owner.Id);await owner.SubmitAsync(new LocalAssetsReadCommand());
        async Task<bool> Pay(uint coins,uint gold)=>((LocalGuildFeeOutcome)(await owner.SubmitAsync(new LocalGuildFeeCommand(coins,gold))).Outcome!).Paid;
        Check.True(!await Pay(501,0)&&!await Pay(200,150_001)&&await Pay(200,100_000));
        var assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(50_000L,assets.Gold);
        Check.Equal(300u,assets.Items.Single(x=>x.Template.TemplateId==LocalGuildFeeCommand.CoinItem).Count);
    }

    private static byte[] HongbaoBody(uint value,byte? shares=null)
    {
        var w=new PacketWriter().Raw(Enumerable.Repeat((byte)0xCC,13).ToArray()).U32(value);
        return (shares is {} count?w.U8(count):w).Bytes();
    }
    private static async Task Hongbao()
    {
        await using var f=new Fixture();await f.Start();
        var guild=f.Store.Data.Guilds.Single();
        guild.Members.Add(new(){Id=3,Name="Eve",Account="target",Level=100});
        for(ushort i=10;i<13;i++)guild.Members.Add(new(){Id=i,Name="m"+i,Account="a"+i,Level=100});
        const uint item=490003266;
        f.Clock.Seconds=1_800_000_000;long now=f.Clock.Seconds;
        Executor.Envelopes=1;Executor.Cera=0;
        foreach(byte shares in new byte[]{4,31})await f.Send(f.Master,1297,HongbaoBody(item,shares),P.ErrorGeneric);
        await f.Send(f.Master,1297,HongbaoBody(1,5),P.ErrorGeneric);
        await f.Send(f.Creator,1297,HongbaoBody(item,5),success:P.HongbaoGiven(34,item,0));
        Check.Equal(1u,Executor.Envelopes);
        await f.Send(f.Master,1297,HongbaoBody(item,5),success:[1,0,0,0,0,..BitConverter.GetBytes(item),1,0,0,0]);
        Check.Equal(0u,Executor.Envelopes);
        Check.Bytes([1,0,0,0,0,0,0,0],f.Notice(3,1256));
        await f.Send(f.Master,1297,HongbaoBody(item,5),P.ErrorGeneric);

        // 每行 44B：ID、道具、名字[30]、剩余份数、是否结束、到期时间。
        byte[] Row(byte left,byte finished)=>[1,0,0,0,..BitConverter.GetBytes(item),..System.Text.Encoding.ASCII.GetBytes("Tom"),..new byte[27],left,finished,
            ..BitConverter.GetBytes((uint)(now+86400))];
        await f.Send(f.Target,1294,[],success:[1,5,0,0,0,0,0,0,0,0,0,1,0,0,0,..Row(5,0)]);
        await f.Send(f.Creator,1298,HongbaoBody(1),P.ErrorGeneric);
        f.Received.Clear();await f.Send(f.Target,1298,HongbaoBody(1),result:Taken);
        byte[] Taken()=>P.HongbaoTaken(0,guild.Hongbaos.Single().Takers[^1].Amount);
        uint first=guild.Hongbaos.Single().Takers.Single().Amount;
        Check.Equal(first,Executor.Cera);Check.Bytes(LocalEntryPackets.AccountWallet(first,0),f.Notice(3,53));
        await f.Send(f.Target,1298,HongbaoBody(1),P.ErrorGeneric);
        await f.Send(f.Target,1294,[],success:[1,5,0,0,0,0,0,1,0,0,0,1,0,0,0,..Row(4,1)]);
        await f.Send(f.Master,1296,HongbaoBody(1),success:[1,1,0,0,0,1,..System.Text.Encoding.ASCII.GetBytes("Eve"),..new byte[27],..BitConverter.GetBytes(first),0]);

        // 其余四份领完，总和等于 5000 点券的 80%。
        foreach(string account in new[]{"a10","a11","a12"})LocalGuildHongbaoRules.Take(guild.Hongbaos.Single(),account,account,now);
        await f.Send(f.Master,1298,HongbaoBody(1),result:Taken);
        Check.Equal(4000L,guild.Hongbaos.Single().Takers.Sum(t=>t.Amount));Check.True(guild.Hongbaos.Single().Takers.All(t=>t.Amount>0));

        // 每个账号每天最多 5 个，次日 06:00 重新计数；领完、过期都回“已领完”。
        for(int i=0;i<6;i++)LocalGuildHongbaoRules.Give(guild,"Tom",item,5,now);
        for(uint id=2;id<=5;id++)await f.Send(f.Target,1298,HongbaoBody(id),result:()=>P.HongbaoTaken(0,Peek(id)));
        uint Peek(uint id)=>guild.Hongbaos.Single(h=>h.Id==id).Takers.SingleOrDefault()?.Amount??0;
        await f.Send(f.Target,1298,HongbaoBody(6),P.ErrorGeneric);
        f.Clock.Seconds=now+86400-1;
        await f.Send(f.Target,1298,HongbaoBody(6),result:()=>P.HongbaoTaken(0,Peek(6)));
        f.Clock.Seconds=now+86400;
        await f.Send(f.Target,1298,HongbaoBody(7),success:P.HongbaoTaken(1,0));

        // 可领取的满 500 个后不能再发，道具不扣。
        while(!LocalGuildHongbaoRules.Full(guild,f.Clock.Seconds))LocalGuildHongbaoRules.Give(guild,"Tom",item,5,f.Clock.Seconds);
        Check.Equal(LocalGuildHongbaoRules.ListLimit,guild.Hongbaos.Count);
        Executor.Envelopes=1;
        await f.Send(f.Master,1297,HongbaoBody(item,5),success:P.HongbaoGiven(4,item,0));
        Check.Equal(1u,Executor.Envelopes);
    }
    private sealed class HongbaoItems(ILocalItemTemplates inner,LocalItemTemplate[] added):ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>added.FirstOrDefault(t=>t.TemplateId==id)??inner.Get(id);
    }
    private static async Task HongbaoWallet()
    {
        using var pvf=new Serve100.Infrastructure.Resources.PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        string Text(string path)=>pvf.ReadCommerceText(path);
        string shop=Text("etc/(r)cerashop.etc");
        (uint Sku,uint Item,uint Cera)[] goods=[(103938,490003263,50000),(103939,490003264,20000),(103940,490003265,10000),(103941,490003266,5000)];
        var templates=new List<LocalItemTemplate>();var catalogs=new Dictionary<uint,Serve100.Infrastructure.Resources.LocalCommerceCatalog>();
        foreach(var (sku,item,cera) in goods)
        {
            var row=System.Text.RegularExpressions.Regex.Match(shop,$@"\b{sku}\s+{item}\s+1\s+0\s+0\s+{cera}\s+`[^`]*`\s+2\s+0\b");
            Check.True(row.Success);
            string definition=Text($"stackable/490003001/chn_{item}.stk");
            catalogs[sku]=CashOrdinaryPurchaseTests.Catalog(row:row.Value,definition:definition,source:item);
            templates.Add(Serve100.Infrastructure.Resources.LocalPvfGiftItemTemplates.Parse(item,false,definition,
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(definition)))));
        }
        // 真实商城目录会收录这四个商品。
        var resources=new Serve100.Infrastructure.Resources.CommerceResourceTexts(pvf);
        var real=Serve100.Infrastructure.Resources.LocalPvfCashOrdinaryCatalog.Prepare(resources,new(resources),new HashSet<uint>())
            .Where(o=>LocalGuildHongbaoRules.IsItem(o.TemplateId)).Select(o=>(o.Commodity,o.TemplateId,o.Cera)).ToArray();
        Check.True(real.Order().SequenceEqual(goods));
        var seed=await QuestCinematicTests.Fixture.Create("guild-hongbao");
        var rich=LocalAssetsRules.PlanChange(seed.Account,seed.Assets,[],[],new(Cera:200_000-seed.Assets.Cera),nextCharacter:seed.Account.Selected);
        var now=new DateTimeOffset(2026,12,26,12,0,0,TimeSpan.FromHours(8));
        var items=new HongbaoItems(new CashOrdinaryPurchaseTests.Items(),templates.ToArray());
        LocalCashCartPlan Buy(LocalCharacter buyer,uint sku,DateTimeOffset at)=>LocalCashCartRules.Plan(seed.Account with {Selected=buyer,Cera=rich.Cera},rich,
            [new LocalCashBuySelection(sku,0,255,255)],at,catalogs[sku],items,null);
        var small=Buy(seed.Account.Selected!,103941,now);
        Check.Equal(195_000L,small.Assets.Cera);Check.Equal(5000u,LocalGuildHongbaoRules.SpentToday(small.Character,now));
        Check.Throws<InvalidDataException>(()=>Buy(small.Character,103938,now));
        Check.Equal(25000u,LocalGuildHongbaoRules.SpentToday(Buy(small.Character,103939,now).Character,now));
        Check.Equal(50000u,LocalGuildHongbaoRules.SpentToday(Buy(small.Character,103938,now.AddDays(1)).Character,now.AddDays(1)));

        // 真实存档：买红包扣点券、不返积分；发放扣一个道具，领到的点券进钱包。
        using(var write=await seed.Store.PrepareGameplayChangeAsync(seed.Account,seed.Assets,seed.Account.Selected!,rich,default))write.Commit();
        await using var owner=new GameSession(8,new SeedAssets(seed,new LocalCommerceExecutor(seed.Store,catalogs[103941],items,
            new LocalGuildFeeExecutor(seed.Store,new FoundationExecutor()),clock:()=>now)));
        await seed.Reconnect(owner.Id);await owner.SubmitAsync(new LocalAssetsReadCommand());
        long mileage=owner.Snapshot.Get<LocalAssetsSnapshot>()!.Mileage;
        var bought=(LocalCommerceOutcome)(await owner.SubmitAsync(new LocalCashBuyCommand(901,103941u))).Outcome!;
        Check.Equal(LocalCommerceStatus.CashBought,bought.Result);Check.Equal(195_000L,bought.Assets!.Cera);Check.Equal(mileage,bought.Assets.Mileage);
        Check.Equal(5000u,LocalGuildHongbaoRules.SpentToday(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!,now));
        async Task<bool> Pay(uint item,uint cera)=>((LocalGuildFeeOutcome)(await owner.SubmitAsync(new LocalGuildFeeCommand(0,0){Item=item,Cera=cera})).Outcome!).Paid;
        Check.True(!await Pay(490003263,0)&&await Pay(490003266,0)&&!await Pay(490003266,0)&&await Pay(0,1234));
        Check.Equal(196_234L,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Cera);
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
        var row=new P.GuildRow(guild.Id,guild.Name,"Tom","",guild.JoinMode,1,guild.Level,CreatedAt:1,WeeklyVisitors:1,Rank:1);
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
            .U8(2).U8(0).U8(2).Raw(Text("欢迎")).U8(1).U32(5).U32(1).U32(1).U32(100).U32(0).U8(0).U8(1).Bytes());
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
    private static async Task InviteDetails()
    {
        await using var f=new Fixture();await f.Start();
        var guild=f.Store.Data.Guilds.Single();
        const uint created=1_798_439_872;
        f.Clock.Seconds=created+60;
        guild.CreatedAt=created;guild.Tags=5;guild.Promotion="欢迎";
        guild.Facility(LocalGuildHallRules.GuardianStoneNpcId).Level=2;
        guild.Experience=3_051_465; // 中级 Lv3
        guild.Members.Add(new(){Id=2,Name="Joe",Account="creator",Grade=LocalGuildRules.ViceGrade,LastSeen=created});
        await f.Send(f.Target,737,[..Text("First"),0,0,0,0],success:new PacketWriter()
            .U8(1).U32(guild.Id).Raw(Text("First")).U16(2).Raw(Text("Tom")).U32(1)
            .U8(2).U8(0).U8(2).Raw(Text("欢迎")).U8(0)
            .U32(5).U32(1).U32(created).U32(100).U32(0).U8(1).U8(3).Bytes());
        await f.Send(f.Creator,151,To("Eve"));
        Check.Bytes(new PacketWriter().Raw(Text("First")).Raw(Text("Joe")).Raw(Text("欢迎"))
            .U32(1).U16(2).U8(2).U8(0).U8(2).U32(guild.Id).Raw(Text("Tom"))
            .U32(5).U32(1).U32(created).U32(100).U8(1).U8(3).Bytes(),f.Notice(3,147));
        await f.Send(f.Target,152,[0]);
        Check.Bytes([0,..Text("Eve")],f.Notice(2,148));
        Check.True(guild.Member(3) is null&&guild.Applications.Count==0);
        await f.Send(f.Creator,151,To("Eve"));
        await f.Send(f.Target,152,[1]);
        Check.Bytes([1,..Text("Eve")],f.Notice(2,148));
        Check.True(guild.Member(3) is not null&&guild.Applications.Count==0);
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
    private static async Task TrainerLevels()
    {
        await using var f=new Fixture();await f.Start();
        f.Clock.Seconds=1_800_000_000;
        var guild=f.Store.Data.Guilds.Single();
        var trainer=guild.Facility(LocalGuildHallRules.TrainerNpcId);
        trainer.Level=3;guild.PublicFunds=100_000;
        Executor.Coins=600;Executor.Gold=800_000;
        await f.Send(f.Master,1762,HallBody(2,trainer.NpcId,0),success:P.HallAction(2));
        byte[] slots=[1,1,1,0, 1,1,1,0, 1,1,1,0, 1,1,1,0];
        Check.Bytes(slots,f.Notice(1,P.TrainerBuffNoticeOpcode));
        Check.Bytes(new byte[16],guild.Member(1)!.TrainerBuffStates);
        await f.Send(f.Master,1762,HallBody(3,trainer.NpcId,5016),success:P.HallAction(3,(uint)LocalGuildError.InvalidBenefit));
        await f.Send(f.Master,1762,HallBody(3,trainer.NpcId,5015),success:P.HallAction(3));
        Check.Equal(0u,Executor.Coins);Check.Equal(0u,Executor.Gold);
        slots[14]=2;Check.Bytes(slots,f.Notice(1,P.TrainerBuffNoticeOpcode));
        await f.Send(f.Master,1762,HallTrainerBody(5015),success:P.HallAction(6));
        slots[14]=3;Check.Bytes(slots,f.Notice(1,P.TrainerBuffNoticeOpcode));
        f.Clock.Seconds=trainer.ContractEndsAt;
        await f.Send(f.Master,339,[]);
        Check.Bytes(P.EmptyTrainerBuffInfo(),f.Notice(1,P.TrainerBuffNoticeOpcode));
        await f.Send(f.Master,1762,HallBody(3,trainer.NpcId,5001),success:P.HallAction(3,(uint)LocalGuildError.InvalidBenefit));
        await f.Send(f.Master,1762,HallTrainerBody(),success:P.HallAction(6,(uint)LocalGuildError.InvalidHallAction));
        await f.Send(f.Master,1762,HallBody(2,trainer.NpcId,0),success:P.HallAction(2));
        Check.Bytes(slots,f.Notice(1,P.TrainerBuffNoticeOpcode));
    }
    private static async Task HallFacilities()
    {
        await using var f=new Fixture();await f.Start();
        f.Clock.Seconds=1_800_000_000;
        var guild=f.Store.Data.Guilds.Single();
        const uint stone=LocalGuildHallRules.GuardianStoneNpcId,trainer=LocalGuildHallRules.TrainerNpcId;
        Check.Equal(8,guild.Facilities.Count);
        Check.Equal((byte)0,guild.GuildClass);Check.Equal((byte)1,guild.Level);
        await f.Send(f.Master,1762,HallBody(1,stone),success:P.HallAction(1,(ushort)LocalGuildError.GuardianExperience));
        Check.Equal(0u,guild.Facility(stone).UpgradeEndsAt);
        // 客户端按数值选提示：22 是公会经验未满，183 是未满足升级条件；19 会误报结晶体生产中。
        Check.Bytes([1,1,0,0,0,22,0,0,0],P.HallAction(1,(uint)LocalGuildError.GuardianExperience));
        await f.Send(f.Master,1762,HallBody(1,trainer),success:[1,1,0,0,0,183,0,0,0]);
        guild.Experience=1_600_000;
        await f.Send(f.Master,1762,HallBody(1,stone),success:[1,1,0,0,0,183,0,0,0]);
        guild.PublicFunds=1_000_000;guild.GuildCrystal=100;
        Check.Equal((byte)10,guild.Level);
        f.Received.Clear();
        await f.Send(f.Master,1762,HallBody(1,stone),success:P.HallAction(1));
        var facility=guild.Facility(stone);
        Check.Equal((byte)1,facility.Level);
        Check.Equal((uint)(f.Clock.Seconds+5*86400),facility.UpgradeEndsAt);
        Check.Equal(900_000u,guild.PublicFunds);Check.Equal(99u,guild.GuildCrystal);
        Check.Equal((byte)4,f.Notice(1,P.ManagementNoticeOpcode)[^1]);
        Check.Bytes(P.NpcInfo(new(stone,1,facility.UpgradeEndsAt,0)),f.Notice(1,P.NpcInfoNoticeOpcode));
        Check.Bytes(P.NpcInfoAll(guild.Facilities.Select(x=>new P.HallNpcRow(x.NpcId,x.Level,x.UpgradeEndsAt,x.ContractEndsAt)).ToArray()),
            f.Notice(1,P.NpcInfoAllNoticeOpcode));
        Check.Bytes(P.EmptyBenefitInfoAll(),f.Notice(1,P.BenefitInfoAllNoticeOpcode));
        Check.Bytes(P.EmptyTrainerBuffInfo(),f.Notice(1,P.TrainerBuffNoticeOpcode));
        await f.Send(f.Master,1762,HallBody(1,stone),success:P.HallAction(1,(ushort)LocalGuildError.HallBusy));
        await f.Send(f.Target,1762,HallBody(1,stone),success:P.HallAction(1,(ushort)LocalGuildError.InvalidHallAction));
        f.Clock.Seconds+=5*86400;
        await f.Send(f.Master,339,[]);
        Check.Equal((byte)2,guild.GuardianLevel);Check.Equal((byte)1,guild.GuildClass);Check.Equal((byte)1,guild.Level);
        Check.Equal(0u,facility.UpgradeEndsAt);
        var panel=f.Notice(1,P.ManagementNoticeOpcode);
        Check.Equal((byte)11,panel[Text("First").Length]);
        Check.Equal((byte)1,panel[Text("First").Length+9]);
        Check.Equal(guild.PublicFunds,BinaryPrimitives.ReadUInt32LittleEndian(panel.AsSpan(panel.Length-9)));
        Check.Equal(guild.GuildCrystal,BinaryPrimitives.ReadUInt32LittleEndian(panel.AsSpan(panel.Length-5)));
        // 1 弹“公会晋阶”。窗口没开时客户端会丢掉它，所以一直发到弹窗发来 C1761；之后必须回 0，否则客户端死循环。
        Check.Equal((byte)1,panel[^1]);
        await f.Send(f.Master,339,[]);
        Check.Equal((byte)1,f.Notice(1,P.ManagementNoticeOpcode)[^1]);
        await f.Send(f.Master,1761,[]);
        Check.Equal((byte)0,f.Notice(1,P.ManagementNoticeOpcode)[^1]);
        var npcAll=f.Notice(1,P.NpcInfoAllNoticeOpcode);
        Check.Equal(2u,BinaryPrimitives.ReadUInt32LittleEndian(npcAll.AsSpan(4)));
        Check.Equal(0u,BinaryPrimitives.ReadUInt32LittleEndian(npcAll.AsSpan(8)));
        f.Received.Clear();
        await f.Send(f.Creator,1762,HallBody(2,trainer,2),success:P.HallAction(2,(ushort)LocalGuildError.InvalidHallAction));
        await f.Send(f.Master,1762,HallBody(2,trainer,4),success:P.HallAction(2,(ushort)LocalGuildError.InvalidHallAction));
        uint funds=guild.PublicFunds;
        await f.Send(f.Master,1762,HallBody(2,trainer,1),success:P.HallAction(2));
        var contract=guild.Facility(trainer);
        Check.Equal((uint)(f.Clock.Seconds+7*86400),contract.ContractEndsAt);
        Check.Equal(funds-21000,guild.PublicFunds);
        Check.Bytes(P.NpcInfo(new(trainer,1,0,contract.ContractEndsAt)),f.Notice(1,P.NpcInfoNoticeOpcode));
        var previous=contract.ContractEndsAt;
        await f.Send(f.Master,1762,HallBody(2,trainer,0),success:P.HallAction(2));
        Check.Equal(previous+86400,contract.ContractEndsAt);
        previous=contract.ContractEndsAt;
        await f.Send(f.Master,1762,HallBody(2,trainer,2),success:P.HallAction(2));
        Check.Equal(previous+15*86400,contract.ContractEndsAt);
        Check.Equal(funds-21000-3000-45000,guild.PublicFunds);
        contract.ContractEndsAt=(uint)(f.Clock.Seconds+89*86400);
        guild.PublicFunds=1_000_000;
        await f.Send(f.Master,1762,HallBody(2,trainer,0),success:P.HallAction(2));
        Check.Equal((uint)(f.Clock.Seconds+90*86400),contract.ContractEndsAt);
        await f.Send(f.Master,1762,HallBody(2,trainer,0),success:P.HallAction(2,(ushort)LocalGuildError.HallContractLimit));
        Check.Equal((uint)(f.Clock.Seconds+90*86400),contract.ContractEndsAt);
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
        var member=guild.Member(1)!;Executor.Coins=0;Executor.Gold=300_000;
        await f.Send(f.Master,1762,HallBody(3,LocalGuildHallRules.UpgradeMachineNpcId,3002),success:P.HallAction(3,21));
        Check.Equal(0,member.Benefits.Count);Executor.Coins=1000;
        await f.Send(f.Master,1762,HallBody(3,LocalGuildHallRules.UpgradeMachineNpcId,3002),success:P.HallAction(3));
        var individual=member.Benefits.Single();
        Check.Equal(3002u,individual.BenefitId);Check.Equal((byte)0,member.TrainerBuffStates[0]);
        Check.Equal(800u,Executor.Coins);Check.Equal(beforeBenefit-30_000,guild.PublicFunds);
        var benefitAll=f.Notice(1,P.BenefitInfoAllNoticeOpcode);
        Check.Equal(1080,benefitAll.Length);
        Check.Bytes(P.BenefitInfo(new(individual.BenefitId,individual.CountOrValue,individual.ExpireAt)),
            benefitAll.AsSpan(480,12).ToArray());
        await f.Send(f.Master,1762,HallBody(3,LocalGuildHallRules.UpgradeMachineNpcId,1004),
            success:P.HallAction(3,(ushort)LocalGuildError.InvalidBenefit));
        await f.Send(f.Master,1762,HallBody(3,LocalGuildHallRules.TrainerNpcId,5001),success:P.HallAction(3));
        Check.Equal((byte)2,member.TrainerBuffStates[0]);Check.Equal(600u,Executor.Coins);Check.Equal(0u,Executor.Gold);
        Check.Bytes([2,0,0,0, 1,0,0,0, 1,0,0,0, 1,0,0,0],f.Notice(1,P.TrainerBuffNoticeOpcode));
        await f.Send(f.Master,1762,HallTrainerBody(5001),success:P.HallAction(6));
        Check.Equal((byte)3,member.TrainerBuffStates[0]);
        Check.Bytes([3,0,0,0, 1,0,0,0, 1,0,0,0, 1,0,0,0],f.Notice(1,P.TrainerBuffNoticeOpcode));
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
        // 与抓包只差公会频道的大区键：抓包服务器是 1，我们的频道目录是 0。
        int region=captured.AsSpan().IndexOf(new byte[]{1,LocalChannelInformationPackets.ServerGroup,0,0,0,31,0,0,0})+1;
        Check.True(region>0);captured[region]=1;
        Check.Equal("B8B1F07C63EA04D6B39D51F3D69E73ABF2CD8AD50BDFB88261A45C6D38FB75B1",
            Convert.ToHexString(SHA256.HashData(captured)));
    }

    private static async Task Switches()
    {
        await using var f=new Fixture();await f.Start();
        var guild=f.Store.Data.Guilds.Single();
        f.Service.RosterProvider=()=>new LocalGuildCharacter[]
        {
            new(1,"Tom","master",0,0,100),new(2,"Joe","creator",0,0,100),
            new(3,"Eve","target",0,0,100),new(4,"Rook","new",0,0,1)
        };
        // 开启自动入会：存档里的角色全部入会，开关和目标公会落盘。
        var enabled=await f.Service.GmSetGuildSwitchesAsync(true,null,null,default);
        Check.True(f.Store.Data.AutoJoin);Check.Equal(guild.Id,f.Store.Data.AutoJoinGuildId);
        Check.Equal(4,guild.Members.Count);Check.True(guild.Member(4) is not null);
        Check.True(System.Text.Json.JsonSerializer.Serialize(enabled).Contains("\"guildCreated\":false",StringComparison.Ordinal));
        Check.True(f.Received.Any(x=>x.Actor==2&&x.Frame.Class==0&&x.Frame.Opcode==58));
        Check.True(f.Received.Any(x=>x.Actor==3&&x.Frame.Class==0&&x.Frame.Opcode==58));
        // 开启后新建的角色同样自动入会。
        await f.Service.CharacterCreatedAsync(new(5,"Five","new",0,0,1),default);
        Check.True(guild.Member(5) is not null);
        var settings=System.Text.Json.JsonSerializer.Serialize(await f.Service.GmGuildSettingsAsync(default));
        Check.True(settings.Contains("\"autoJoin\":true",StringComparison.Ordinal));
        // 禁止退会：主动退出和会长解散都被拒绝，踢人不受影响。
        await f.Service.GmSetGuildSwitchesAsync(null,true,null,default);
        f.Received.Clear();
        await f.Send(f.Creator,153,To(""),36);
        await f.Send(f.Master,303,[],36);
        Check.True(guild.Member(2) is not null);
        Check.True(f.Store.Data.Guilds.Any(g=>g.Id==guild.Id));
        await f.Send(f.Master,153,To("Eve"),success:[1,2,..Text("First"),0,..Text("Eve")]);
        Check.True(guild.Member(3) is null);
        // 关闭禁止退会后可以正常退出。
        await f.Service.GmSetGuildSwitchesAsync(null,false,null,default);
        await f.Send(f.Creator,153,To(""),success:P.Left(1,"Joe",guild.Name));
        Check.True(guild.Member(2) is null);
    }

    private static async Task GuildDeletion()
    {
        await using var f=new Fixture();await f.Start();
        var guild=f.Store.Data.Guilds.Single();
        await f.Send(f.Master,151,To("Joe"));await f.Send(f.Creator,152,[1]);
        await f.Send(f.Master,151,To("Eve"));await f.Send(f.Target,152,[1]);
        f.Service.RosterProvider=()=>new LocalGuildCharacter[]
        {
            new(1,"Tom","master",0,0,100),new(2,"Joe","creator",0,0,100),new(3,"Eve","target",0,0,100)
        };
        await f.Service.GmSetGuildSwitchesAsync(true,true,null,default);
        Check.True(f.Store.Data.BlockLeave);
        // 删除普通成员：即便开启禁止退会也照常移出公会。
        await f.Service.CharacterDeletedAsync(3,default);
        Check.True(guild.Member(3) is null);
        Check.Bytes(P.Departed(guild.Id,guild.Name,3,"Eve",1),f.Notice(1,59));
        // 删除会长：顺位转给剩余成员（同职位按入会时间、角色号）。
        await f.Service.CharacterDeletedAsync(1,default);
        Check.True(guild.Member(1) is null);
        Check.Equal((ushort)2,guild.Master!.Id);
        Check.Bytes(P.MasterChanged("Joe"),f.Notice(2,149));
        // 删除最后一名会长兼成员：公会解散，自动入会目标清空。
        await f.Service.CharacterDeletedAsync(2,default);
        Check.Equal(0,f.Store.Data.Guilds.Count);
        Check.Equal(0u,f.Store.Data.AutoJoinGuildId);
        // 自动入会仍开启：之后新建的角色会按需重建默认公会并成为会长。
        await f.Service.CharacterCreatedAsync(new(9,"Nine","acc",0,0,1),default);
        var reborn=f.Store.Data.Guilds.Single();
        Check.Equal("阿拉德冒险团",reborn.Name);
        Check.Equal((ushort)9,reborn.Master!.Id);
        Check.Equal(1,reborn.Members.Count);
    }

    private static async Task GuildAutoJoinPresence()
    {
        await using var f=new Fixture();await f.Start();
        var guild=f.Store.Data.Guilds.Single();
        f.Service.RosterProvider=()=>new LocalGuildCharacter[]{new(1,"Tom","master",0,0,100)};
        await f.Service.GmSetGuildSwitchesAsync(true,null,null,default);
        Check.Equal(1,guild.Members.Count);
        // 自动入会开启后，新上线（进城）的角色无需申请或邀请就会入会。
        var late=new GameSession(8,new Executor()){Account="late"};
        await f.Register(late,4,"Late");
        var deadline=DateTime.UtcNow.AddSeconds(5);
        while(guild.Member(4) is null&&DateTime.UtcNow<deadline)await Task.Delay(50);
        Check.True(guild.Member(4) is not null);
        Check.True(f.Received.Any(x=>x.Actor==4&&x.Frame.Class==0&&x.Frame.Opcode==58));
        await late.DisposeAsync();
        // 关闭自动入会后，新上线角色不再自动入会。
        await f.Service.GmSetGuildSwitchesAsync(false,null,null,default);
        var other=new GameSession(8,new Executor()){Account="other"};
        await f.Register(other,5,"Other");
        await Task.Delay(1600);
        Check.True(guild.Member(5) is null);
        await other.DisposeAsync();
    }
}
