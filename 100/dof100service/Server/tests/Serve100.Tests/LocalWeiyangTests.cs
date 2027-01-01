using System.Buffers.Binary;
using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class LocalWeiyangTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Weiyang 1782 compass selection and entry vectors from 042118",Wire);
        yield return ("Weiyang ordinary compass transfers once, preserves identity and rolls back both lists",Import);
        yield return ("GM web Weiyang advertises only issuable compasses without PVF",GmCompass);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return ("Actual Weiyang party C1782 shares actors and boss, awards personal loot and fragments once",PartyPair);
        yield return ("Actual Weiyang party follower checks leader ticket, fatigue, option 145 and no ticket refund",PartyFollow);
        yield return ("Actual Weiyang C160 account compass boxes commit directly to list 48 and replay safely",Gift);
        yield return ("Actual Weiyang 1782 consumes one owned compass and enters floor one after durable commit",Entry);
    }
    private static Task GmCompass()
    {
        VerifyGmCompasses(null,4);
        return Task.CompletedTask;
    }
    private static void VerifyGmCompasses(LocalWeiyangData? data,int expected)
    {
        var grants=new GmCompassCatalog(data);
        var catalog=grants.Catalog;
        Check.True(catalog.GetProperty("directOnly").GetBoolean());
        Check.Equal(0,catalog.GetProperty("odds").GetArrayLength());
        var ids=catalog.GetProperty("compasses").EnumerateArray().Select(row=>row.GetProperty("item").GetUInt32()).ToArray();
        Check.Equal(expected,ids.Distinct().Count());
        foreach(uint id in ids)
        {
            var ticket=grants.Create(id,99);
            Check.True(ticket.Template==id&&ticket.Usable&&ticket.Slot==99);
        }
        Check.Throws<InvalidDataException>(()=>grants.Create(1,0));
        if(data==null)Check.Throws<InvalidDataException>(()=>grants.Create(LocalWeiyangTicket.FirstTrial,0));
    }
    private static byte[] Ticket()
    {
        var core=new byte[153];BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),490015175);
        core[6]=1;core[10]=32;core[128]=5;core[129]=107;return core;
    }
    private static byte[] Confirm()=>Convert.FromHexString("28E314000000000088E314000002000000000000000000000000000000000000");
    private static Task Wire()
    {
        var report=Convert.FromHexString("000000010100000000003232000000000000000000000000D479000041360000D4790000413600000900000000000000004D695C");
        var play=LocalDungeonSettlementPackets.ReadPlayResult(report,true);
        Check.Equal((byte)50,play.RankPoint);
        Check.Bytes(report,play.CompleteBody.ToArray());
        Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.ReadPlayResult(report));
        Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.ReadPlayResult(report[..51],true));
        Check.Equal((byte)3,LocalDungeonSettlementPackets.ReadExit([1,3,1,0,0,0,0,0],true).Option);
        Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.ReadExit([1,3,1,0,0,0,0,1],true));
        var ticket=Ticket();
        Check.True(LocalWeiyangPackets.Read(new byte[32])==(0,0));
        Check.True(LocalWeiyangPackets.Read(Confirm())==(2,0));
        var slot=Confirm();slot[14]=99;
        Check.True(LocalWeiyangPackets.Read(slot)==(2,99));
        slot[14]=100;Check.Throws<ProtocolException>(()=>LocalWeiyangPackets.Read(slot));
        slot[14]=0;slot[18]=1;Check.Throws<ProtocolException>(()=>LocalWeiyangPackets.Read(slot));
        Check.Throws<ProtocolException>(()=>LocalWeiyangPackets.Read(new byte[16]));
        Check.Bytes([48,1,0,..ticket],LocalWeiyangPackets.Inventory([ticket]));
        Check.Bytes([0,..ticket,..new byte[6]],LocalWeiyangPackets.Selection(ticket));
        Check.Bytes(Convert.FromHexString("056B00000000000015000100000000000000000000000000"),LocalWeiyangPackets.RunState(ticket,21));
        Check.Bytes([48,1,0,0,0,255,255,255,255,..new byte[147]],LocalWeiyangPackets.Deleted(0));
        Check.Bytes(Convert.FromHexString("01000000000200000000000000000000"),LocalWeiyangPackets.Reply(2,0));
        return Task.CompletedTask;
    }

    private sealed record Seed(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalDungeonState? Run=null):SessionCommand,IModuleOutcome
    {
        public string Status=>"Test";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,Run??LocalDungeonState.Empty];
    }
    private sealed class NoExperience:ILocalDungeonExperienceCatalog
    {
        public string Hash=>new('A',64);
        public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>0;
    }
    private sealed class Bootstrap(ICommandExecutor executor):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Seed seed?ValueTask.FromResult(new CommandEffect("Seed",seed)):executor.ExecuteAsync(command,context,token);
    }
    private sealed class Ready:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult("LocalEntryTownReady"));
    }
    private static async Task Import()
    {
        var old=await LocalGmGameTests.New("compass-import");
        var path=Path.Combine(Program.Work,"compass-import-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,old.Path,null,default);
        var store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!);
        await store.InitializeLocalEntryAsync(default);
        await using var session=new GameSession(4,new Bootstrap(new LocalWeiyangCraftExecutor(store,null!,new LocalWeiyangExecutor(store,null,new FoundationExecutor()))));
        LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(session.Id,default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with
            {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
        {select.Commit();account=select.Proposed;}
        var before=await store.ReadAssetsAsync(account,default);
        var template=new LocalItemTemplate(490015175,LocalItemKind.Stackable,65,120,ushort.MaxValue,1,0,1,ushort.MaxValue,new string('B',64))
            {PvfGiftItem=true,WeaponQualification=LocalWeaponQualification.None};
        var next=LocalAssetsRules.PlanGrant(account,before,new LocalAssetGrant(template,1,new(0,0)),
            new LocalAssetGrant(template with {TemplateId=490015177},1,new(0,0)));
        using(var save=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default))
        {save.Commit();account=save.ProposedAccount;before=save.ProposedAssets;}
        var source=before.Items.Single(LocalWeiyangCompass.IsBagTicket);
        Check.True(!LocalWeiyangCompass.IsBagTicket(source with {Attributes=source.Attributes with {Locked=true}}));
        Check.True(!LocalWeiyangCompass.IsBagTicket(source with {Attributes=source.Attributes with {ExpiresAt=1800000000}}));
        Check.True(!LocalWeiyangCompass.IsBagTicket(source with {Location=2}));
        object? Sql(string command)
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=SqliteOpenMode.ReadWrite,
                Pooling=false,ForeignKeys=true}.ToString());db.Open();
            using var sql=db.CreateCommand();sql.CommandText=command;return sql.ExecuteScalar();
        }
        await session.SubmitAsync(new Seed(account,before));
        Sql("CREATE TRIGGER reject_import BEFORE INSERT ON native_weiyang_instance BEGIN SELECT RAISE(ABORT,'rollback'); END");
        Check.True((await session.SubmitAsync(new LocalWeiyangInventoryCommand())).Outcome is LocalWeiyangOutcome {Status:"Persistence"});
        Check.True(Sql("SELECT count(*) FROM native_weiyang_compass") is 0L);
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
        Sql("DROP TRIGGER reject_import");
        var frames=new List<WirePacket>();
        var ctx=new RouteContext(session,(raw,_)=>
        {
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        var loginHandler=LocalWeiyangModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,120),new Ready())]).First().Value;
        var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,120,1,[]),TransportKind.Game,PacketDirection.ClientToServer);
        await loginHandler.HandleAsync(request,ctx,default);
        Check.True(frames.Select(x=>(x.Opcode,x.Body[0])).SequenceEqual(new (ushort,byte)[]{(13,0),(13,48)}));
        var current=session.Snapshot.Get<LocalAccountSnapshot>()!;
        var cold=await store.ReadWeiyangAsync(current,true,default);
        var ticket=cold.Tickets.Single();
        Check.True(ticket.Usable&&ticket.Identity==source.InstanceId.ToString("N"));
        Check.True(cold.Assets!.Items.All(x=>x.InstanceId!=source.InstanceId));
        Check.True(cold.Assets.Items.Any(x=>x.Template.TemplateId==490015177));
        Check.True(LocalItemRules.SameAssets(cold.Assets,session.Snapshot.Get<LocalAssetsSnapshot>()!));
        frames.Clear();
        await loginHandler.HandleAsync(request,ctx,default);
        Check.Bytes(LocalWeiyangPackets.Inventory([ticket.Core.ToArray()]),frames.Single().Body);
        Check.Equal(current.Selected!.Revision,session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
    }
    private static async Task Gift()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var catalog=new LocalCommerceCatalog(resources);
        var items=new LocalPvfItemTemplates(resources);
        uint[] boxes=[490015913,490015917,490015922,490016662];
        var sources=boxes.Select(id=>catalog.EnsureGiftBox(id)??throw new InvalidDataException(
            $"Missing {id}: {catalog.GiftBoxUnavailableReasons.GetValueOrDefault(id)}")).ToArray();
        foreach(var source in sources)
        {
            var entries=source.RandomPools.Single().Entries;
            Check.True(entries.Select(x=>x.Reward.TemplateId).SequenceEqual(new uint[]{490015177,490015182,490015187,490015192}));
            Check.True(entries.All(x=>x is {Weight:25000,Reward:{Count:1,AttachType:5,UnavailableReason:null,Template:null}}));
        }
        // 礼盒奖池含 6~9 阶以及不同权重的司南时，同样直接进专用栏。
        var data=LocalWeiyangCatalog.Load(resources)!.Data;
        VerifyGmCompasses(data,656);
        foreach(var (id,lowest,highest) in new[]{(490017308u,490015177u,490015272u),(490022647u,490015277u,490015392u)})
        {
            var high=catalog.EnsureGiftBox(id)??throw new InvalidDataException($"Missing {id}: {catalog.GiftBoxUnavailableReasons.GetValueOrDefault(id)}");
            Check.True(LocalWeiyangCompass.IsGiftBox(high));
            var rewards=high.RandomPools.SelectMany(p=>p.Entries).Select(e=>e.Reward.TemplateId).ToArray();
            Check.Equal(lowest,rewards.First());Check.Equal(highest,rewards.Last());
            foreach(uint reward in rewards)
                Check.Equal(reward,LocalWeiyangCompass.Create(reward,0,Guid.NewGuid(),data.CreateCompass(reward,Random.Shared)).Template);
        }
        // 反馈截图：单人司南神秘礼盒 (11~17阶)，30 天、限交易一次、不可堆叠。
        const uint highId=490708567;
        var highBox=catalog.EnsureGiftBox(highId)??throw new InvalidDataException("Missing 11~17 compass box");
        items.PrepareGm(highId);
        Check.True(LocalWeiyangCompass.IsGiftBox(highBox)&&highBox.Template==items.GetGm(highId)
            &&highBox.Template is {StackLimit:1,RelativeLifetimeSeconds:2592000,AccountAfterFirstTrade:true});
        var pool=highBox.RandomPools.Single().Entries;
        Check.True(pool.Select(x=>LocalWeiyangTicket.Find(x.Reward.TemplateId)!.Value.Floor).SequenceEqual(new byte[]{11,12,13,14,15,16,17}));
        var old=await LocalGmGameTests.New("compass-gift");
        var path=Path.Combine(Program.Work,"compass-gift-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,old.Path,null,default);
        var store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!);
        await store.InitializeLocalEntryAsync(default);
        var executor=new LocalCommerceExecutor(store,catalog,items,new LocalWeiyangExecutor(store,null,new FoundationExecutor())){WeiyangData=()=>data};
        await using var session=new GameSession(4,new Bootstrap(executor));
        LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(session.Id,default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with
            {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
        {select.Commit();account=select.Proposed;}
        var before=await store.ReadAssetsAsync(account,default);
        var next=LocalAssetsRules.PlanGrant(account,before,sources.Select(g=>LocalGiftBoxRules.Grant(g.Template,10,DateTimeOffset.UtcNow))
            .Append(LocalGiftBoxRules.Grant(highBox.Template,1,DateTimeOffset.UtcNow)).ToArray());
        using(var save=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default))
        {save.Commit();account=save.ProposedAccount;before=save.ProposedAssets;}
        await session.SubmitAsync(new Seed(account,before));
        var frames=new List<WirePacket>();
        var context=new RouteContext(session,(raw,_)=>
        {
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        var handler=LocalCommerceModule.Routes().Single(x=>x.Key.Opcode==160).Value;
        var projected=new List<LocalWeiyangCompass>();
        async Task Send(uint id,ushort seq,uint count,string expected)
        {
            frames.Clear();
            var body=Convert.FromHexString("5C00010000000000");
            var slot=before.Items.Single(i=>i.Template.TemplateId==id).Slot;
            BinaryPrimitives.WriteUInt16LittleEndian(body,slot);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2),count);
            var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,160,seq,body);
            var result=await handler.HandleAsync(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer),context,default);
            Check.True(result.Outcome==expected,result.Outcome+" "+result.Detail);
            if(expected is "LocalCommercePersistenceFailure" or "LocalCommerceRejected")
            {
                Check.True(frames[0] is {Class:1,Opcode:160,Body:[0,..]}&&frames.Skip(1).All(f=>f.Opcode==LocalServerNoticePackets.Opcode));
                return;
            }
            // 233256 #1144..1146: only new list-48 rows, ACK160 with zero flags, ordinary bag.
            Check.True(frames is [{Class:0,Opcode:14,Body:[48,..]},{Class:1,Opcode:160},{Class:0,Opcode:13,Body:[0,..]}]);
            var committed=session.Snapshot.Get<LocalCommerceReplay>()!.Result;
            var added=committed.CompassGrants;
            Check.Equal(count,(uint)added.Length);
            Check.True(committed.GiftRewards.All(r=>r.AttachType==5));
            if(expected=="LocalCommercePackageOpened")projected.AddRange(added);
            var delta=new PacketWriter().U8(48).U16((ushort)count);
            foreach(var ticket in added)delta.Raw(ticket.Core.AsSpan());
            Check.Bytes(delta.Bytes(),frames[0].Body);
            var rewards=added.GroupBy(t=>t.Template).ToArray();
            var ack=new PacketWriter().U8(1).U8(0).U32(id).U16(slot).U32(count).U32(0).U16((ushort)rewards.Length);
            foreach(var group in rewards)ack.U32(group.Key).U32((uint)group.Count()).U16(0);
            Check.Bytes(ack.Bytes(),frames[1].Body);
            Check.Bytes(LocalAssetsModule.BagPacket(committed.Assets!),frames[2].Body);
        }
        void Sql(string sql)
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=SqliteOpenMode.ReadWrite,
                Pooling=false,ForeignKeys=true}.ToString());db.Open();
            using var cmd=db.CreateCommand();cmd.CommandText=sql;cmd.ExecuteNonQuery();
        }
        Sql("CREATE TRIGGER reject_compass BEFORE INSERT ON native_weiyang_instance BEGIN SELECT RAISE(ABORT,'rollback'); END");
        await Send(boxes[0],733,1,"LocalCommercePersistenceFailure");
        Sql("DROP TRIGGER reject_compass");
        var rolledBack=await store.ReadWeiyangAsync(account,true,default);
        Check.True(rolledBack.FreeSlots.Length==100&&LocalItemRules.SameAssets(before,rolledBack.Assets!));
        await Send(boxes[0],734,1,"LocalCommercePackageOpened");
        var first=frames.ToArray();
        await Send(boxes[0],734,1,"LocalCommerceReplayed");
        for(int i=0;i<first.Length;i++)Check.Bytes(first[i].Raw,frames[i].Raw);
        for(int i=1;i<boxes.Length;i++)await Send(boxes[i],(ushort)(734+i),2,"LocalCommercePackageOpened");
        account=session.Snapshot.Get<LocalAccountSnapshot>()!;
        var saved=await store.ReadWeiyangAsync(account,true,default);
        Check.True(saved.Tickets.Length==7&&saved.Tickets.All(c=>c.Usable&&LocalWeiyangCompass.IsBoundFirstFloor(c.Template)&&c.Core[10]==0));
        Check.True(projected.Count==7&&saved.Tickets.All(c=>projected.Any(c.Matches)));
        Check.True(saved.Assets!.Items.All(x=>!LocalWeiyangCompass.IsBoundFirstFloor(x.Template.TemplateId)));
        Check.True(saved.Assets.Items.Single(x=>x.Template.TemplateId==boxes[0]).Count==9);
        await Send(highId,750,1,"LocalCommercePackageOpened");
        await Send(highId,750,1,"LocalCommerceReplayed");
        account=session.Snapshot.Get<LocalAccountSnapshot>()!;
        saved=await store.ReadWeiyangAsync(account,true,default);
        Check.True(saved.Tickets.Length==8&&saved.Tickets.Single(c=>c.Floor>1) is {Usable:true,Floor:>=11 and <=17,Info.Bound:true});
        Check.True(!saved.Assets!.Items.Any(x=>x.Template.TemplateId==highId));
        Sql("""
            WITH RECURSIVE slots(i) AS (VALUES(8) UNION ALL SELECT i+1 FROM slots WHERE i<99)
            INSERT INTO native_weiyang_compass(character_id,slot,template,special,origin,created_utc)
            SELECT native_id,i,490015175,zeroblob(16),'GM','20261218' FROM s9a1_roster CROSS JOIN slots;
            """);
        await Send(boxes[0],798,1,"LocalCommerceRejected");
        Check.True(LocalItemRules.SameAssets(saved.Assets,await store.ReadAssetsAsync(account,default)));
    }
    private static async Task Entry()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var rules=LocalWeiyangCatalog.Load(resources)??throw new InvalidDataException("Weiyang resources missing");
        Check.Equal(5,rules.Route(490015175).Mazes.Length);
        var towns=new LocalTownRoutes(resources);
        await Enter(resources,rules,towns,490015175,400000187,400000865,400000731);
        await Enter(resources,rules,towns,490015177,400000189,400000865,400000731);
        await Enter(resources,rules,towns,490015182,400000194,400000866,400000747);
        await Enter(resources,rules,towns,490015187,400000199,400000867,400000771);
        await Enter(resources,rules,towns,490015192,400000204,400000868,400000780);
        await Enter(resources,rules,towns,490015200,400000212,400000866,400000747);
        await Enter(resources,rules,towns,490015207,400000219,400000867,400000771);
    }
    private static async Task PartyFollow()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var rules=LocalWeiyangCatalog.Load(resources)??throw new InvalidDataException("Weiyang resources missing");
        await Enter(resources,rules,new LocalTownRoutes(resources),490015175,400000187,400000865,400000731,true);
    }
    private static async Task Enter(PvfResourceProvider resources,LocalWeiyangRules rules,LocalTownRoutes towns,
        uint template,uint dungeon,uint start,uint firstMap,bool follow=false,Func<PartyPlayer,Task>? pair=null,bool guest=false)
    {
        var ticket=Ticket();
        BinaryPrimitives.WriteUInt32LittleEndian(ticket.AsSpan(2),template);
        if(template!=490015175)ticket[10]=0;
        var old=await LocalGmGameTests.New("weiyang");
        if(guest)
        {
            var owner=old.Account;
            var original=owner.Selected!;
            using(var list=await old.Store.PrepareSaveAsync(owner,owner with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default))
            {list.Commit();owner=list.Proposed;}
            var character=new LocalEntryTests.SyntheticTemplates().Get(0)! with {Stats=original.Stats,Gameplay=original.Gameplay};
            using var create=await old.Store.PrepareCreateAsync(owner,"WeiGuest",character,2,default);
            create.Commit();
        }
        var path=Path.Combine(Program.Work,"weiyang-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,old.Path,null,default);
        var store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!);
        await store.InitializeLocalEntryAsync(default);
        var quests=new LocalGameplayRulesTests.QuestCatalog();
        var navigation=new LocalDungeonExecutor(store,towns,new LocalDungeonCatalog(resources),new FoundationExecutor(),store,quests,true);
        var combat=new LocalDungeonCombatExecutor(store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),new NoExperience(),navigation,true);
        var items=new LocalPvfItemTemplates(resources);
        if(pair!=null)foreach(uint item in LocalWeiyangReturn.Fragments)items.PrepareGm(item);
        var executor=new LocalDungeonSettlementExecutor(store,store,new LocalRevivalExecutor(store,
            new LocalWeiyangCraftExecutor(store,items,new LocalWeiyangExecutor(store,rules,new LocalDungeonPickupExecutor(store,combat),towns),()=>rules)));
        await using var session=new GameSession(4,new Bootstrap(executor));
        LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(session.Id,default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with
            {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single(c=>(c.Name=="WeiGuest")==guest)},false,default))
        {select.Commit();account=select.Proposed;}
        var before=await store.ReadAssetsAsync(account,default);
        var c=account.Selected! with {Level=100,Gameplay=account.Selected!.Gameplay with
            {Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(8721,1)}}};
        using(var save=await store.PrepareGameplayChangeAsync(account,before,c,before,default))
        {save.Commit();account=save.ProposedAccount;before=save.ProposedAssets;}
        object? Sql(string command)
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=SqliteOpenMode.ReadWrite,
                Pooling=false,ForeignKeys=true}.ToString());db.Open();
            using var sql=db.CreateCommand();sql.CommandText=command;return sql.ExecuteScalar();
        }
        Sql($"""
            INSERT INTO native_weiyang_instance(character_id,list,slot,template,core,identity,origin,locked,expires,trade_consumed)
              SELECT native_id,48,0,{template},X'{Convert.ToHexString(ticket)}','test','GM',0,0,0 FROM s9a1_roster WHERE native_id={c.Id};
            INSERT INTO native_weiyang_compass(character_id,slot,template,special,origin,created_utc)
              SELECT native_id,0,{template},X'056B0000000000000000000000000000','GM','20261218' FROM s9a1_roster WHERE native_id={c.Id};
            """);
        await session.SubmitAsync(new Seed(account,before));
        var routes=LocalWeiyangModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,120),new Ready())])
            .ToDictionary(p=>p.Key.Opcode,p=>p.Value);
        routes[72]=LocalDungeonSettlementModule.Routes([]).Single(p=>p.Key.Opcode==72).Value;
        var frames=new List<WirePacket>();
        var context=new RouteContext(session,(raw,_)=>
        {
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        ushort sequence=0;
        async Task Send(ushort op,byte[] bytes,string status,params ushort[] order)
        {
            frames.Clear();
            var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,++sequence,bytes);
            var request=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer);
            if(op==1782)request=NativeGameCodec.LengthCandidates(raw).Select(b=>PacketCodec.Decode(b,TransportKind.Game,
                PacketDirection.ClientToServer)).First(BodyProbes.For(op)!.Accepts);
            var result=await routes[op].HandleAsync(request,context,default);
            Check.True(result.Outcome==status,result.Outcome+" "+result.Detail);
            Check.True(frames.Select(frame=>frame.Opcode).SequenceEqual(order));
        }
        await Send(120,[],"LocalEntryTownReady",13);
        Check.Bytes([48,1,0,..ticket],frames.Single().Body);
        frames.Clear();
        var log=NullLogger<LocalGmOperatorService>.Instance;
        using var gm=new LocalGmOperatorService(Program.Work,new([]),log,route:_=>context);
        gm.Register(session);
        Check.Equal("Rejected",(await gm.WeiyangLobbyAsync(account.Account,c.Id,default)).Status);
        Check.True(session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Town!=126);
        await Send(1782,new byte[32],"LocalWeiyangRejected",1782);
        context=context with {ChannelId=LocalChannelCatalog.WeiyangId,NativeChannelInformation=true};
        await Send(120,[],"LocalEntryTownReady",13,23,24);
        Check.True(session.Snapshot.Get<LocalAccountSnapshot>()!.Selected is {Town:126,Area:2,X:356,Y:335});
        frames.Clear();
        var stale=new LocalGmSelection(session.Id,account.Account,c.Id,account.Epoch-1,null);
        Check.True((await session.SubmitAsync(new LocalWeiyangLobbyCommand(stale))).Outcome is LocalWeiyangOutcome {Status:"Lobby"});
        Check.True(frames.Count==0);
        Check.Equal("Rejected",(await gm.WeiyangLobbyAsync("other",c.Id,default)).Status);
        Check.Equal("Moved",(await gm.WeiyangLobbyAsync(account.Account,c.Id,default)).Status);
        Check.True(frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{23,24}));
        account=session.Snapshot.Get<LocalAccountSnapshot>()!;
        Check.True(account.Selected is {Town:126,Area:2,X:356,Y:335,Direction:5});
        var saved=await store.ReadLocalEntryAsync(session.Id,account.Epoch,default);
        Check.True(saved.Selected is {Town:126,Area:2,X:356,Y:335,Direction:5});
        if(pair!=null)
        {
            await pair(new(context,store));
            return;
        }
        if(follow)
        {
            var solo=new LocalWeiyangCompass(0,template,"test",ticket.ToImmutableArray());
            Check.Equal("PartyTicket",(await session.SubmitAsync(new LocalWeiyangFollowCommand(solo,null))).Status);
            Check.Equal("PartyTicket",(await session.SubmitAsync(new LocalWeiyangCommand(0,0){PartySize=2})).Status);
            var shared=LocalWeiyangCompass.Create(490015178,0,Guid.NewGuid(),0x0591);
            Check.Equal("Ready",(await session.SubmitAsync(new LocalWeiyangFollowCommand(shared,null))).Status);
            var map=rules.Freeze(83,shared);
            ushort captain=(ushort)(saved.Selected!.Id==1?2:1);
            var lead=new LocalDungeonState(Guid.NewGuid(),1,captain,LocalDungeonPhase.Loading,LocalWeiyangRules.Gate,[],map,83)
                {RunId=Guid.NewGuid(),Room=map.Start};
            var party=new LocalPartyEntry(lead,2,[captain,saved.Selected.Id]);
            var response=await session.SubmitAsync(new LocalWeiyangFollowCommand(shared,party));
            Check.True(response.Outcome is LocalWeiyangOutcome {Status:"Entered"},response.Status);
            var followerEntry=((LocalWeiyangOutcome)response.Outcome!).Entry!;
            Check.Equal(lead.RunId,followerEntry.Run.RunId);
            Check.True(followerEntry.Run.PartyMemberCount==2&&followerEntry.Run.PartyActors.SetEquals(party.Actors));
            Check.True(followerEntry.Run.Definition==map&&followerEntry.Run.Seed==83&&followerEntry.Run.ActorFirst==lead.ActorFirst);
            Check.True(LocalWeiyangRules.ConsumablesDisabled(followerEntry.Run));
            Check.True(!LocalWeiyangRules.ConsumablesDisabled(followerEntry.Run with {Definition=map with {WeiyangOptions=0x058F}}));
            var admission=LocalWeiyangReturn.Open(followerEntry.Assets!,saved.Selected.Id,Guid.Empty).Single();
            Check.True(admission.Follower&&LocalWeiyangReturn.Settle(followerEntry.Assets!,admission,0)==(false,null));
            var retained=await store.ReadWeiyangAsync(followerEntry.Account,true,default);
            Check.True(retained.Tickets.Single().Matches(solo));
            Check.True(retained.Assets!.Receipts.ContainsKey($"weiyang-entry:{lead.RunId:N}"));
            Check.Equal("Scene",(await session.SubmitAsync(new LocalWeiyangFollowCommand(shared,party))).Status);
            return;
        }
        Check.Equal("Moved",(await gm.WeiyangLobbyAsync(account.Account,c.Id,default)).Status);
        Check.Equal(saved.Selected!.Revision,session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
        await Send(1782,Confirm(),"LocalWeiyangRejected",1782);
        await Send(1782,new byte[32],"LocalWeiyangSelected",1927,1926,1782);
        Sql("UPDATE native_weiyang_instance SET identity='replacement'");
        await Send(1782,Confirm(),"LocalWeiyangRejected",1782);
        await Send(1782,new byte[32],"LocalWeiyangSelected",1927,1926,1782);
        bool second=LocalWeiyangTicket.Find(template)!.Value.Floor==2;
        if(second)
        {
            Check.True(frames[1].Body[8]==25&&frames[1].Body[10]==2);
            await Send(1782,Confirm(),"LocalWeiyangRejected",1782);
            var equipped=new byte[153];equipped[0]=207;
            BinaryPrimitives.WriteUInt32LittleEndian(equipped.AsSpan(2),400410182);
            BinaryPrimitives.WriteUInt32LittleEndian(equipped.AsSpan(6),50000);
            equipped[128]=72;equipped[132]=7;
            Sql($"""
                INSERT INTO native_weiyang_instance(character_id,list,slot,template,core,identity,origin,locked,expires,trade_consumed)
                  SELECT native_id,47,207,400410182,X'{Convert.ToHexString(equipped)}','green','test',0,0,0 FROM s9a1_roster;
                """);
        }
        Sql("CREATE TRIGGER reject_compass BEFORE DELETE ON native_weiyang_compass BEGIN SELECT RAISE(ABORT,'rollback'); END");
        await Send(1782,Confirm(),"LocalWeiyangRejected",1782);
        Sql("DROP TRIGGER reject_compass");
        Check.Equal(1,(await store.ReadWeiyangAsync(account,false,default)).Tickets.Length);
        Check.Equal(before.Revision,session.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
        await Send(1782,Confirm(),"LocalWeiyangEntered",27,14,1926,5,2,2,28,29,36,120,14,13,1782,1330);
        Check.Bytes(LocalWeiyangPackets.Deleted(0),frames[1].Body);
        Check.Equal(dungeon,BinaryPrimitives.ReadUInt32LittleEndian(frames[6].Body));
        Check.Equal(start,BinaryPrimitives.ReadUInt32LittleEndian(frames[7].Body.AsSpan(14)));
        var run=session.Snapshot.Get<LocalDungeonState>()!;
        Check.Equal("Rejected",(await gm.WeiyangLobbyAsync(account.Account,c.Id,default)).Status);
        Check.True(run.Phase==LocalDungeonPhase.Loading&&run.Definition!.Rooms.Sum(r=>r.Monsters.Count(m=>m.NativeSpawnIndex!=null))==(second?25:21));
        Check.True(Sql("SELECT (SELECT count(*) FROM native_weiyang_instance WHERE list=48)+(SELECT count(*) FROM native_weiyang_compass)") is 0L);
        var current=session.Snapshot.Get<LocalAccountSnapshot>()!;
        var cold=await store.ReadWeiyangAsync(current,true,default);
        Check.True(cold.Tickets.IsEmpty&&cold.Assets!.Receipts.ContainsKey($"weiyang-entry:{run.RunId:N}"));
        await Send(1782,Confirm(),"LocalWeiyangRejected",1782);
        var loaded=await session.SubmitAsync(new LocalDungeonLoadedCommand());
        Check.True(loaded.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.Loaded});
        var moved=await session.SubmitAsync(new LocalDungeonMoveCommand(1,1));
        Check.True(moved.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.RoomStarted,
            Run.Room:{Monsters.Length:>=3 and <=7} room}&&room.MapId==firstMap);
        if(template==490015175)await Ground(session,store,context,frames,Sql);
        if(template is 490015200 or 490015207)
        {
            // 中途回城：退回同阶损坏司南，只退一次，重登也不会再退。
            await session.SubmitAsync(new Seed(session.Snapshot.Get<LocalAccountSnapshot>()!,session.Snapshot.Get<LocalAssetsSnapshot>()!));
            var leave=LocalWeiyangModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,42),new Ready())])
                .Single(p=>p.Key.Opcode==42).Value;
            routes[42]=leave;
            await Send(42,[],"LocalEntryTownReady",14,488);
            var back=(await store.ReadWeiyangAsync(session.Snapshot.Get<LocalAccountSnapshot>()!,true,default)).Tickets.Single();
            Check.True(back is {Usable:true,Info:{Broken:true,Floor:2}}&&back.Template==LocalWeiyangTicket.Find(template)!.Value.Returned);
            Check.True(back.Core.AsSpan()[128..136].SequenceEqual(ticket.AsSpan(128,8))&&back.Population.Common==25);
            Check.Bytes([..new byte[]{48,1,0},..back.Core],frames[0].Body.Take(156).ToArray());
            await Send(42,[],"LocalEntryTownReady");
            await loginAgain();
            Check.True((await store.ReadWeiyangAsync(session.Snapshot.Get<LocalAccountSnapshot>()!,true,default)).Tickets.Single().Identity==back.Identity);
            // 损坏司南是最后一次机会。
            await Send(1782,new byte[32],"LocalWeiyangSelected",1927,1926,1782);
            await Send(1782,Confirm(),"LocalWeiyangEntered",27,14,1926,5,2,2,28,29,36,120,14,13,1782,1330);
            await session.SubmitAsync(new Seed(session.Snapshot.Get<LocalAccountSnapshot>()!,session.Snapshot.Get<LocalAssetsSnapshot>()!));
            await Send(42,[],"LocalEntryTownReady");
            Check.True((await store.ReadWeiyangAsync(session.Snapshot.Get<LocalAccountSnapshot>()!,true,default)).Tickets.IsEmpty);
            return;
            async Task loginAgain(){frames.Clear();await routes[120].HandleAsync(PacketCodec.Decode(PacketCodec.EncodeGame(
                PacketDirection.ClientToServer,1,120,++sequence,[]),TransportKind.Game,PacketDirection.ClientToServer),context,default);}
        }
        if(template!=490015177)return;

        // 233256 #1993..2019. Seed only the loaded boss room and a second ticket;
        // death, result, preview, town return and re-entry go through the real executors.
        var nextTicket=Ticket();
        nextTicket[0]=1;nextTicket[10]=0;nextTicket[128]=0x3B;nextTicket[129]=1;
        BinaryPrimitives.WriteUInt32LittleEndian(nextTicket.AsSpan(2),490015192);
        Sql($"""
            INSERT INTO native_weiyang_instance(character_id,list,slot,template,core,identity,origin,locked,expires,trade_consumed)
              SELECT native_id,48,1,490015192,X'{Convert.ToHexString(nextTicket)}','next','GM',0,0,0 FROM s9a1_roster;
            INSERT INTO native_weiyang_compass(character_id,slot,template,special,origin,created_utc)
              SELECT native_id,1,490015192,X'3B010000000000000000000000000000','GM','20261221' FROM s9a1_roster;
            """);
        var preview=Convert.FromHexString("00000000000000000019F8860000010000000000000000000000000000000000");
        var confirm=Convert.FromHexString("2D8EA23E345B000059990C000002010000000000000000000000000000000000");
        // Load/move can advance the durable character revision after our initial cold read.
        run=session.Snapshot.Get<LocalDungeonState>()!;
        var definition=run.Definition!;
        var boss=definition.Rooms.Single(r=>r.X==definition.BossX&&r.Y==definition.BossY);
        var cell=(boss.X,boss.Y);
        run=run with {Phase=LocalDungeonPhase.Ready,Room=boss,Visited=run.Visited.Add(cell),InitializedRooms=run.InitializedRooms.Add(cell)};
        await session.SubmitAsync(new Seed(session.Snapshot.Get<LocalAccountSnapshot>()!,
            session.Snapshot.Get<LocalAssetsSnapshot>()!,run));
        await Send(1782,preview,"LocalWeiyangRejected",1782);
        ushort actor=LocalDungeonNavigation.ActorBase(run);
        var death=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(death,actor);
        BinaryPrimitives.WriteUInt16LittleEndian(death.AsSpan(4),c.Id);
        var killed=await session.SubmitAsync(new LocalDungeonDeathCommand(actor,c.Id,death.ToImmutableArray()));
        Check.True(killed.Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Accepted,Run.DungeonCleared:true},
            (killed.Outcome as LocalDungeonCombatOutcome)?.Reason??"Boss was not cleared");
        var report=new byte[39];BinaryPrimitives.WriteUInt16LittleEndian(report,c.Id);
        BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(2),actor);
        var entered=await session.SubmitAsync(new LocalDungeonBossConfirmationCommand(actor,c.Id,report.ToImmutableArray()));
        Check.True(entered.Outcome is LocalDungeonSettlementOutcome {Result:LocalDungeonSettlementStatus.Entered},
            (entered.Outcome as LocalDungeonSettlementOutcome)?.Reason??"Missing settlement");
        await Send(1782,preview,"LocalWeiyangRejected",1782);
        var play=new byte[52];play[10]=50;
        var finished=await session.SubmitAsync(new LocalDungeonPlayResultCommand(50,play.ToImmutableArray()));
        Check.True(finished.Outcome is LocalDungeonSettlementOutcome {Result:LocalDungeonSettlementStatus.Completed},
            (finished.Outcome as LocalDungeonSettlementOutcome)?.Reason??"Missing result");
        var cleared=session.Snapshot.Get<LocalDungeonState>()!;
        var settled=session.Snapshot.Get<LocalAccountSnapshot>()!;
        var paid=session.Snapshot.Get<LocalAssetsSnapshot>()!;
        await session.SubmitAsync(new Seed(settled,paid,cleared with {Definition=definition with {Id=LocalWeiyangStory.Dungeon}}));
        await Send(1782,preview,"LocalWeiyangRejected",1782);
        await session.SubmitAsync(new Seed(settled,paid,cleared with {RunId=Guid.NewGuid()}));
        await Send(1782,preview,"LocalWeiyangRejected",1782);
        await session.SubmitAsync(new Seed(settled,paid,cleared));
        await Send(1782,preview,"LocalWeiyangSelected",1927,1926,1782);
        var remove=preview.ToArray();remove[13]=1;
        await Send(1782,remove,"LocalWeiyangRemoved",1782);
        Check.True(session.Snapshot.Get<LocalWeiyangSelection>()!.Ticket is null);
        await Send(1782,preview,"LocalWeiyangSelected",1927,1926,1782);
        await Send(1782,confirm,"LocalWeiyangRejected",1782);
        Check.Equal(paid.Revision,session.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
        await Send(72,[1,2,1],"LocalDungeonSettlementExited",72,2,23,24,2,19,376,14,120,36,1330);
        Check.True(session.Snapshot.Get<LocalTownRecovery>()==LocalTownRecovery.Empty);
        Check.Equal(run.RunId,session.Snapshot.Get<LocalWeiyangSelection>()!.PreselectedRun!.Value);
        Check.True(Sql("SELECT count(*) FROM native_weiyang_instance WHERE list=48 AND slot=1") is 1L);
        Sql("UPDATE native_weiyang_instance SET identity='stale' WHERE list=48 AND slot=1");
        await Send(1782,confirm,"LocalWeiyangRejected",1782);
        Sql("UPDATE native_weiyang_instance SET identity='next' WHERE list=48 AND slot=1");
        await Send(1782,confirm,"LocalWeiyangEntered",27,14,1926,5,2,2,28,29,36,120,14,13,1782,1330);
        Check.Bytes(LocalWeiyangPackets.Deleted(1),frames[1].Body);
        Check.Equal(400000204U,session.Snapshot.Get<LocalDungeonState>()!.Definition!.Id);
        Check.True(Sql("SELECT count(*) FROM native_weiyang_instance WHERE list=48 AND slot=1") is 0L);
        await Send(1782,confirm,"LocalWeiyangRejected",1782);
    }
}
