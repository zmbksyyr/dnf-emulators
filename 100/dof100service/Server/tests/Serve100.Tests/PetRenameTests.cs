using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class PetRenameTests
{
    private static readonly string Hash=new('A',64);
    private const string Source="[name]\n`Rename`\n[grade]\n1\n[attach type]\n`[trade]`\n[rarity]\n1\n[weight]\n0\n[usable job]\n`[all]`\n[/usable job]\n[creature minimum level]\n1\n[stackable type]\n`[creature]` 1\n[cool time]\n10000\n";
    private sealed class Catalog:ILocalPetRenameCatalog
    {
        public LocalPetRenameDefinition Card=LocalPetRenameCatalog.ParseCard(25,Source,Hash);
        public LocalPetRenameDefinition? GetCard(uint id)=>id==25?Card:null;
        public LocalPetRenameTarget? GetPet(uint id)=>id==200?new(200,Hash,"PET"):null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Pet rename native captured request ACK source and N101 encoded boundaries",Wire);
        yield return("Pet rename qualification exact card slot equipped target full identities and unknown resource rejection",Rules);
        yield return("Pet rename SQLite debit name cooldown atomic rollback forged plan stale owner and reconnect",Storage);
        yield return("Pet rename uncertain commit retires owner and preserves durable facts",UnknownCommit);
        yield return("Pet rename TCP ACK N101 inventory N105 replay and same-name debit protection",Tcp);
        yield return("Pet speech C122 and N119 preserve the actor and bounded GBK line",Speech);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual PVF rename card and both purchased egg outputs prepare with intact acquisition metadata",Actual);}
    private static LocalPetRenameCommand Request(ushort sequence=100,string name="NewPet")=>new(sequence,216,7,name);
    private static LocalSpecialAsset Pet(LocalAccountSnapshot account)=>account.Selected!.Gameplay.SpecialAssets.Items.Single();
    private static async Task<(QuestCinematicTests.Fixture F,Catalog C)> Create()
    {
        var f=await QuestCinematicTests.Fixture.Create("pet-rename");var c=new Catalog();
        var grant=LocalGiftSpecialRewards.Pet(SpecialAssetsTests.Template(LocalSpecialItemKind.Pet,id:200),DateTimeOffset.UtcNow,"PET");
        var character=f.Account.Selected!;
        var profile=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,[grant]);
        var assets=LocalAssetsRules.PlanGrant(f.Account,f.Assets,[LocalGiftBoxRules.Grant(c.Card.Source,3,DateTimeOffset.UtcNow)]);
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,character with {Gameplay=profile},assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        character=f.Account.Selected!;
        await f.Save(character with {Gameplay=character.Gameplay with {SpecialAssets=character.Gameplay.SpecialAssets with
            {Items=[Pet(f.Account) with {Location=3,Slot=26}]}}});
        return(f,c);
    }
    private static Task Wire()
    {
        Check.Equal(((ushort)70,(byte)7,"23123"),LocalPetRenamePackets.Read(Convert.FromHexString("460007050000003233313233")));
        Check.Bytes([1,70,0,7],LocalPetRenamePackets.Accepted(70));Check.Bytes([0,0,0],LocalPetRenamePackets.Rejected());
        Check.Bytes(Convert.FromHexString("0300050000003233313233"),LocalPetRenamePackets.Renamed(3,"23123"));
        foreach(byte[] invalid in new byte[][]{[70,0,7],[70,0,7,1,0,0,0],[70,0,7,0,0,0,0,0],new PacketWriter().U16(70).U8(7).Block(new byte[20]).Bytes()})
            Check.Throws<ProtocolException>(()=>LocalPetRenamePackets.Read(invalid));
        LocalPetRenameRules.RequireName(new string('a',19));LocalPetRenameRules.RequireName(new string('宠',9));
        foreach(string bad in new[]{""," ","a\0b",new string('a',20),new string('宠',10)})Check.Throws<InvalidDataException>(()=>LocalPetRenameRules.RequireName(bad));
        return Task.CompletedTask;
    }
    private static async Task Rules()
    {
        var(f,c)=await Create();long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();var original=Pet(f.Account);
        var plan=LocalPetRenameRules.Plan(f.Account,f.Assets,Request(),c,now);
        Check.True(LocalSpecialAssetsRules.Same(original with {Pet=original.Pet! with {Name="NewPet"}},Pet(f.Account with {Selected=plan.Character})));
        Check.Equal(2u,plan.Assets.Items.Single().Count);Check.Equal(f.Assets.Items.Single().InstanceId,plan.Assets.Items.Single().InstanceId);
        foreach(var bad in new[]{Request() with {Kind=0},Request() with {SourceSlot=217},Request(name:"PET"),Request(name:"")})
            Check.Throws<InvalidDataException>(()=>LocalPetRenameRules.Plan(f.Account,f.Assets,bad,c,now));
        foreach(var bad in new[]{original with {Location=7,Slot=0},original with {Attributes=original.Attributes with {Locked=true}},
            original with {Attributes=original.Attributes with {ExpiresAt=1}},original with {Template=original.Template with {ResourceHash=new string('B',64)}}})
        {
            var account=f.Account with {Selected=f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with {SpecialAssets=new([bad])}}};
            Check.Throws<InvalidDataException>(()=>LocalPetRenameRules.Plan(account,f.Assets,Request(),c,now));
        }
        var card=f.Assets.Items.Single();
        foreach(var bad in new[]{card with {Attributes=card.Attributes with {Locked=true}},card with {Attributes=card.Attributes with {ExpiresAt=1}},
            card with {Template=card.Template with {ResourceHash=new string('B',64)}}})
            Check.Throws<InvalidDataException>(()=>LocalPetRenameRules.Plan(f.Account,f.Assets with {Items=[bad]},Request(),c,now));
        foreach(string text in new[]{Source+"[hp recovery]\n100\n",Source.Replace("10000","5000"),Source.Replace("`[creature]` 1","`[feed]` 1")})
            Check.Throws<InvalidDataException>(()=>LocalPetRenameCatalog.ParseCard(25,text,Hash));
        Check.Throws<InvalidDataException>(()=>LocalPetRenameCatalog.ParseCard(26,Source,Hash));
        Check.Throws<InvalidDataException>(()=>LocalPetRenameRules.ValidatePlan(f.Account,f.Assets,plan with {Assets=plan.Assets with {Gold=1}}));
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var forged=await f.Store.PreparePetRenameAsync(f.Account,f.Assets,plan with {Character=plan.Character with {Level=99}},default);});
    }
    private static async Task Storage()
    {
        var(f,c)=await Create();var before=f.Assets;var original=Pet(f.Account);string facts=f.Facts();long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var plan=LocalPetRenameRules.Plan(f.Account,before,Request(),c,now);
        using(var abandoned=await f.Store.PreparePetRenameAsync(f.Account,before,plan,default)){}
        Check.Equal(facts,f.Facts());Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        f.Sql("CREATE TRIGGER reject_rename BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'rename rollback'); END");
        try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var w=await f.Store.PreparePetRenameAsync(f.Account,before,plan,default);w.Commit();});}
        finally{f.Sql("DROP TRIGGER reject_rename");}
        Check.Equal(facts,f.Facts());Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        var old=f.Account;
        using(var w=await f.Store.PreparePetRenameAsync(f.Account,before,plan,default)){w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
        Check.True(LocalSpecialAssetsRules.Same(original with {Pet=original.Pet! with {Name="NewPet"}},Pet(f.Account)));Check.Equal(2u,f.Assets.Items.Single().Count);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var stale=await f.Store.PreparePetRenameAsync(old,before,plan,default);});
        await f.Reconnect(Guid.NewGuid());Check.Equal("NewPet",Pet(f.Account).Pet!.Name);Check.Equal(2u,f.Assets.Items.Single().Count);
        Check.Throws<InvalidDataException>(()=>LocalPetRenameRules.Plan(f.Account,f.Assets,Request(101,"Other"),c,now+9999));
        var reset=LocalPetRenameRules.Plan(f.Account,f.Assets,Request(102,"没有名字"),c,now+10000);
        using(var w=await f.Store.PreparePetRenameAsync(f.Account,f.Assets,reset,default)){w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
        Check.Equal("PET",Pet(f.Account).Pet!.Name);Check.Equal(1u,f.Assets.Items.Single().Count);
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"RenameBoot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"RenameBoot"}?ValueTask.FromResult(new CommandEffect("RenameBoot",new Boot(f.Account,f.Assets))):inner.ExecuteAsync(command,context,token);
    }
    private static async Task UnknownCommit()
    {
        foreach(var fault in new[]{PotionTests.Fault.Before,PotionTests.Fault.After})
        {
            var(f,c)=await Create();var store=new PotionTests.FaultStore(f.Store){Next=fault};
            await using var owner=new GameSession(8,new Bootstrap(f,new LocalPetRenameExecutor(store,c,new FoundationExecutor())));
            await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("RenameBoot"));var old=f.Assets;
            Exception? error=null;try{await owner.SubmitAsync(Request());}catch(Exception ex){error=ex;}
            Check.True(ReferenceEquals(store.Cause,error));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(store.Cause,owner.UncertainCommit!.Cause));
            Check.True(LocalItemRules.SameAssets(old,owner.Snapshot.Get<LocalAssetsSnapshot>()!));Check.Equal(1,store.Calls);Check.Equal(1,store.Disposals);
            await f.Reconnect(Guid.NewGuid());bool saved=fault==PotionTests.Fault.After;
            Check.Equal(saved?2u:3u,f.Assets.Items.Single().Count);Check.Equal(saved?"NewPet":"PET",Pet(f.Account).Pet!.Name);
        }
    }
    private static Task Speech()
    {
        byte[] line=[0xB2,0xE2,0xCA,0xD4];
        byte[] Build(uint actor,byte[] text)=>new PacketWriter().U8(3).U16(0).U32(actor).Block(text).Bytes();
        var body=Build(0x1234,line);
        var request=LocalPetSpeechPackets.Read(body);
        Check.Equal((ushort)0x1234,request.Actor);
        Check.Bytes([3,0x34,0x12,0,4,0,0,0,..line],LocalPetSpeechPackets.Spoken(request.Actor,request.Line));
        // 20261219: the current client sends type 2 for the request while the
        // native N119 notice remains type 3. Accept the observed older type 3 too.
        var current=body.ToArray();current[0]=2;
        var currentRequest=LocalPetSpeechPackets.Read(current);
        Check.Equal(request.Actor,currentRequest.Actor);Check.Bytes(request.Line,currentRequest.Line);
        var invalidChannel=body.ToArray();invalidChannel[0]=1;
        var targeted=body.ToArray();targeted[1]=1;
        foreach(byte[] bad in new byte[][]{body[..^1],[..body,0],invalidChannel,targeted,Build(0,line),Build(65537,line),
            Build(1,[]),Build(1,[0x81]),Build(1,[65,0]),Build(1,new byte[256])})
            Check.Throws<ProtocolException>(()=>LocalPetSpeechPackets.Read(bad));
        return Task.CompletedTask;
    }
    private static async Task Tcp()
    {
        var(f,c)=await Create();long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalPetRenameExecutor(f.Store,c,
            new LocalEntryExecutor(f.Store,new LocalEntryTests.SyntheticTemplates()),()=>now)));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("RenameBoot"));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(LocalPetSpeechModule.Routes(
            LocalPetRenameModule.Routes([]))),new MemorySink(),NullLogger.Instance,()=>owner);
        await server.StartAsync();using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancel=deadline.Token.Register(socket.Dispose);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        byte[] body=Convert.FromHexString("D80007050000003233313233");
        await LocalEntryTests.Send(socket,100,body,500);
        Check.Bytes([1,216,0,7],(await LocalEntryTests.ReadExpected(socket,1,100,500)).Body);
        Check.Bytes(LocalPetRenamePackets.Renamed(f.Account.Selected!.Id,"23123"),(await LocalEntryTests.ReadExpected(socket,0,101,500)).Body);
        Check.Equal((byte)7,(await LocalEntryTests.ReadExpected(socket,0,13,500)).Body[0]);
        await LocalEntryTests.ReadExpected(socket,0,105,500);
        var committed=owner.Snapshot.Get<LocalAssetsSnapshot>()!;Check.Equal(2u,committed.Items.Single().Count);
        ushort actor=f.Account.Selected!.Id;
        byte[] Say(uint who)=>new PacketWriter().U8(2).U16(0).U32(who).Block([0xB2,0xE2,0xCA,0xD4]).Bytes();
        await LocalEntryTests.Send(socket,122,Say(actor+1u),510);
        await LocalEntryTests.Send(socket,122,Say(actor),511);
        Check.Bytes(new PacketWriter().U8(3).U16(actor).U8(0).Block([0xB2,0xE2,0xCA,0xD4]).Bytes(),
            (await LocalEntryTests.ReadExpected(socket,0,119,511)).Body);
        Check.True(LocalItemRules.SameAssets(committed,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
        await LocalEntryTests.Send(socket,100,body,500);Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,100,500)).Body);
        await LocalEntryTests.ReadExpected(socket,0,101,500);await LocalEntryTests.ReadExpected(socket,0,13,500);await LocalEntryTests.ReadExpected(socket,0,105,500);
        now+=10000;await LocalEntryTests.Send(socket,100,body,501);Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,100,501)).Body);
        Check.Equal(committed.Revision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);Check.Equal(2u,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single().Count);
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalPetRenameCatalog(provider);Check.Equal(2,catalog.Prepare([63022,100330837]));
        Check.True(catalog.GetCard(25) is not null);Check.Equal(10000u,catalog.GetCard(25)!.CooldownMilliseconds);
        var resources=new CommerceResourceTexts(provider);string path=resources.Resolve("stackable",25);
        var acquisition=LocalPvfGiftItemTemplates.Parse(25,false,resources.Text(path),resources.Hash(path));
        Check.True(LocalItemRules.SameBoxSourceTemplate(acquisition,catalog.GetCard(25)!.Source));
        Check.Equal("波比",catalog.GetPet(63023)!.DefaultName);Check.Equal("黄金波比",catalog.GetPet(100330838)!.DefaultName);
        var names=new LocalPetNameCatalog(provider);
        Check.Equal("波比",names.DefaultName(63023,catalog.GetPet(63023)!.ResourceHash)!);
        Check.Equal("黄金波比",names.DefaultName(100330838,catalog.GetPet(100330838)!.ResourceHash)!);
        Check.True(names.DefaultName(63023,new string('0',64)) is null);
        Check.True(catalog.GetPet(63022) is null);return Task.CompletedTask;
    }
}
