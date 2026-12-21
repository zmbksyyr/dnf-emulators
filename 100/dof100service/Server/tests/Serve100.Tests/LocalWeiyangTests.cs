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

internal static class LocalWeiyangTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Weiyang 1782 compass selection and entry vectors from 042118",Wire);
        yield return ("Weiyang ordinary compass transfers once, preserves identity and rolls back both lists",Import);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return ("Actual Weiyang C160 account compass boxes commit directly to list 48 and replay safely",Gift);
        yield return ("Actual Weiyang 1782 consumes one owned compass and enters floor one after durable commit",Entry);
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

    private sealed record Seed(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):SessionCommand,IModuleOutcome
    {
        public string Status=>"Test";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,LocalDungeonState.Empty];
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
        await using var session=new GameSession(4,new Bootstrap(new LocalWeiyangExecutor(store,null,new FoundationExecutor())));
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
        var old=await LocalGmGameTests.New("compass-gift");
        var path=Path.Combine(Program.Work,"compass-gift-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,old.Path,null,default);
        var store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!);
        await store.InitializeLocalEntryAsync(default);
        var executor=new LocalCommerceExecutor(store,catalog,items,new LocalWeiyangExecutor(store,null,new FoundationExecutor()));
        await using var session=new GameSession(4,new Bootstrap(executor));
        LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(session.Id,default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with
            {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
        {select.Commit();account=select.Proposed;}
        var before=await store.ReadAssetsAsync(account,default);
        var next=LocalAssetsRules.PlanGrant(account,before,sources.Select(g=>LocalGiftBoxRules.Grant(g.Template,10,DateTimeOffset.UtcNow)).ToArray());
        using(var save=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default))
        {save.Commit();account=save.ProposedAccount;before=save.ProposedAssets;}
        await session.SubmitAsync(new Seed(account,before));
        var frames=new List<WirePacket>();
        var context=new RouteContext(session,(raw,_)=>
        {
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        var handler=LocalCommerceModule.Routes().Single(x=>x.Key.Opcode==160).Value;
        async Task Send(uint id,ushort seq,uint count,string expected)
        {
            frames.Clear();
            var body=Convert.FromHexString("5C00010000000000");
            BinaryPrimitives.WriteUInt16LittleEndian(body,before.Items.Single(i=>i.Template.TemplateId==id).Slot);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2),count);
            var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,160,seq,body);
            var result=await handler.HandleAsync(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer),context,default);
            Check.True(result.Outcome==expected,result.Outcome+" "+result.Detail);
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
        Check.True(frames[0] is {Opcode:160,Body:[1,..]}&&frames.Last() is {Opcode:13,Body:[48,1,0,..]});
        var first=frames.Last().Body;
        await Send(boxes[0],734,1,"LocalCommerceReplayed");
        Check.Bytes(first,frames.Last().Body);
        for(int i=1;i<boxes.Length;i++)await Send(boxes[i],(ushort)(734+i),2,"LocalCommercePackageOpened");
        account=session.Snapshot.Get<LocalAccountSnapshot>()!;
        var saved=await store.ReadWeiyangAsync(account,true,default);
        Check.True(saved.Tickets.Length==7&&saved.Tickets.All(c=>c.Usable&&LocalWeiyangCompass.IsBoundFirstFloor(c.Template)&&c.Core[10]==0));
        Check.True(saved.Assets!.Items.All(x=>!LocalWeiyangCompass.IsBoundFirstFloor(x.Template.TemplateId)));
        Check.True(saved.Assets.Items.Single(x=>x.Template.TemplateId==boxes[0]).Count==9);
        Sql("""
            WITH RECURSIVE slots(i) AS (VALUES(7) UNION ALL SELECT i+1 FROM slots WHERE i<99)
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
        Check.Equal(5,rules.Mazes.Length);
        var towns=new LocalTownRoutes(resources);
        await Enter(resources,rules,towns,490015175,400000187,400000865,400000731);
        await Enter(resources,rules,towns,490015177,400000189,400000865,400000731);
        await Enter(resources,rules,towns,490015182,400000194,400000866,400000747);
        await Enter(resources,rules,towns,490015187,400000199,400000867,400000771);
        await Enter(resources,rules,towns,490015192,400000204,400000868,400000780);
    }
    private static async Task Enter(PvfResourceProvider resources,LocalWeiyangRules rules,LocalTownRoutes towns,
        uint template,uint dungeon,uint start,uint firstMap)
    {
        var ticket=Ticket();
        BinaryPrimitives.WriteUInt32LittleEndian(ticket.AsSpan(2),template);
        if(template!=490015175)ticket[10]=0;
        var old=await LocalGmGameTests.New("weiyang");
        var path=Path.Combine(Program.Work,"weiyang-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,old.Path,null,default);
        var store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!);
        await store.InitializeLocalEntryAsync(default);
        var executor=new LocalWeiyangExecutor(store,rules,new LocalDungeonExecutor(store,towns,
            new LocalDungeonCatalog(resources),new FoundationExecutor(),store,new LocalGameplayRulesTests.QuestCatalog(),true),towns);
        await using var session=new GameSession(4,new Bootstrap(executor));
        LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(session.Id,default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with
            {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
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
              SELECT native_id,48,0,{template},X'{Convert.ToHexString(ticket)}','test','GM',0,0,0 FROM s9a1_roster;
            INSERT INTO native_weiyang_compass(character_id,slot,template,special,origin,created_utc)
              SELECT native_id,0,{template},X'056B0000000000000000000000000000','GM','20261218' FROM s9a1_roster;
            """);
        await session.SubmitAsync(new Seed(account,before));
        var routes=LocalWeiyangModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,120),new Ready())])
            .ToDictionary(p=>p.Key.Opcode,p=>p.Value);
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
        using var disabled=new LocalGmOperatorService(Program.Work,new([]),log,route:_=>context);
        using var gm=new LocalGmOperatorService(Program.Work,new(["local"]),log,route:_=>context);
        disabled.Register(session);gm.Register(session);
        Check.Equal("Rejected",(await gm.WeiyangLobbyAsync(c.Id,default)).Status);
        Check.True(session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Town!=126);
        await Send(1782,new byte[32],"LocalWeiyangRejected",1782);
        context=context with {ChannelId=LocalChannelCatalog.WeiyangId,NativeChannelInformation=true};
        await Send(120,[],"LocalEntryTownReady",13,23,24);
        Check.True(session.Snapshot.Get<LocalAccountSnapshot>()!.Selected is {Town:126,Area:2,X:356,Y:335});
        frames.Clear();
        Check.Equal("Rejected",(await disabled.WeiyangLobbyAsync(c.Id,default)).Status);
        var stale=new LocalGmSelection(session.Id,account.Account,c.Id,account.Epoch-1,null);
        Check.True((await session.SubmitAsync(new LocalWeiyangLobbyCommand(stale))).Outcome is LocalWeiyangOutcome {Status:"Lobby"});
        Check.True(frames.Count==0);
        Check.Equal("Moved",(await gm.WeiyangLobbyAsync(c.Id,default)).Status);
        Check.True(frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{23,24}));
        account=session.Snapshot.Get<LocalAccountSnapshot>()!;
        Check.True(account.Selected is {Town:126,Area:2,X:356,Y:335,Direction:5});
        var saved=await store.ReadLocalEntryAsync(session.Id,account.Epoch,default);
        Check.True(saved.Selected is {Town:126,Area:2,X:356,Y:335,Direction:5});
        Check.Equal("Moved",(await gm.WeiyangLobbyAsync(c.Id,default)).Status);
        Check.Equal(saved.Selected!.Revision,session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
        await Send(1782,Confirm(),"LocalWeiyangRejected",1782);
        await Send(1782,new byte[32],"LocalWeiyangSelected",1927,1926,1782);
        Sql("UPDATE native_weiyang_instance SET identity='replacement'");
        await Send(1782,Confirm(),"LocalWeiyangRejected",1782);
        await Send(1782,new byte[32],"LocalWeiyangSelected",1927,1926,1782);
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
        Check.Equal("Rejected",(await gm.WeiyangLobbyAsync(c.Id,default)).Status);
        Check.True(run.Phase==LocalDungeonPhase.Loading&&run.Definition!.Rooms.Sum(r=>r.Monsters.Count(m=>m.NativeSpawnIndex!=null))==21);
        Check.True(Sql("SELECT (SELECT count(*) FROM native_weiyang_instance)+(SELECT count(*) FROM native_weiyang_compass)") is 0L);
        var current=session.Snapshot.Get<LocalAccountSnapshot>()!;
        var cold=await store.ReadWeiyangAsync(current,true,default);
        Check.True(cold.Tickets.IsEmpty&&cold.Assets!.Receipts.ContainsKey($"weiyang-entry:{run.RunId:N}"));
        await Send(1782,Confirm(),"LocalWeiyangRejected",1782);
        var loaded=await session.SubmitAsync(new LocalDungeonLoadedCommand());
        Check.True(loaded.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.Loaded});
        var moved=await session.SubmitAsync(new LocalDungeonMoveCommand(1,1));
        Check.True(moved.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.RoomStarted,
            Run.Room:{Monsters.Length:>=3 and <=6} room}&&room.MapId==firstMap);
    }
}
