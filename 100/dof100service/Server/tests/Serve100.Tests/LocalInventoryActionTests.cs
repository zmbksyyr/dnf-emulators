using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalInventoryActionTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Inventory action request lengths choices padding and equipment dispatch",Packets);
        yield return("Inventory action story books survive last character deletion and roll back with native players",StoryArchive);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Inventory action actual PVF pet bead patterns bright emblem stone and 53 story volumes SQLite reconnect",Actual);
        yield return("Inventory action epic catalog native account credit debit rollback and craft",Epic);
        yield return("Inventory action Revelation vouchers and Daybreak cooldown PVF SQLite",DungeonTickets);
    }
    private static async Task StoryArchive()
    {
        var seed=await LocalGmGameTests.New("story-archive");
        var profile=seed.Account.Selected!.Gameplay;
        var history=profile with {StoryVolumes=[2905,2906],Quests=profile.Quests with
            {Cleared=profile.Quests.Cleared.Add(2906,1).Add(3158,1)}};
        static void Sql(string file,string query,string payload="")
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file,Mode=SqliteOpenMode.ReadWrite,Pooling=false}.ToString());
            db.Open();
            using var statement=db.CreateCommand();
            statement.CommandText=query;
            if(payload.Length>0)statement.Parameters.AddWithValue("$payload",payload);
            statement.ExecuteNonQuery();
        }
        Sql(seed.Path,"UPDATE local_entry_characters SET gameplay_json=$payload",System.Text.Json.JsonSerializer.Serialize(history));
        string path=Path.Combine(Program.Work,"story-archive-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,seed.Path,null,default);
        Sql(path,"""
            INSERT INTO native_story_book(account_id,quest_id,item_id,opened_utc)
                SELECT native_id,3104,10149044,1 FROM s9a1_accounts;
            INSERT INTO native_account_quest(account_id,quest_id,character_id,completed_utc)
                SELECT native_id,3105,1,1 FROM s9a1_accounts;
            """);
        var store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!);
        await store.InitializeLocalEntryAsync(default);
        LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var list=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default))
        {list.Commit();account=list.Proposed;}
        var doomed=account.Characters.Single();
        Check.True(!account.AccountStoryBooks[3104]&&account.AccountStoryBooks[3105]);
        using(var pending=await store.PrepareDeleteAsync(account,doomed.Id,default))
            Check.True(pending.Proposed.Characters.IsEmpty&&pending.Proposed.AccountStoryBooks[2906]);
        var rolledBack=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        Check.True(rolledBack.Characters.Length==1&&!rolledBack.AccountStoryBooks.ContainsKey(2906));
        using(var deletion=await store.PrepareDeleteAsync(rolledBack,doomed.Id,default))deletion.Commit();
        await store.ReleaseOwnerAsync(account.OwnerGuid,default);
        var cold=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!);
        await cold.InitializeLocalEntryAsync(default);
        using(var login=await cold.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        Check.True(account.Characters.IsEmpty&&account.AccountStoryBooks.Count==4);
        Check.True(!account.AccountStoryBooks[2905]&&account.AccountStoryBooks[2906]);
        var reader=doomed with {Gameplay=profile};
        Check.True(LocalStoryBooks.Find(account,reader,2905) is {Completed:false});
        Check.True(LocalStoryBooks.Find(account,reader,2906) is {Completed:true});
        Check.True(LocalStoryBooks.Find(account,reader,3158) is null);
    }
    private static Task Packets()
    {
        static LocalInventoryActionCommand? Read(ushort opcode,byte[] body)=>LocalInventoryActionModule.Parse(opcode,77,body,id=>id==2682951);
        var pattern=new PacketWriter().U16(65).U16(66).U16(65).U32(0).U16(67).Bytes();
        Check.Equal(new LocalInventoryActionCommand(LocalInventoryAction.Pattern,77,67,Target:65,Material:66,Extra:65),Read(1902,pattern)!);
        Check.Equal(Read(1902,pattern)!,Read(1902,[..new byte[13],..pattern])!);
        pattern[6]=1;
        Check.Throws<ProtocolException>(()=>Read(1902,pattern));
        var upgrade=new PacketWriter().U32(10).U32(1).U32(290).U32(65).Bytes();
        Check.Equal(new LocalInventoryActionCommand(LocalInventoryAction.BrightUpgrade,77,65,Target:10,Material:290,Extra:1),
            Read(1788,[..new byte[13],..upgrade])!);
        Check.Throws<ProtocolException>(()=>Read(1788,upgrade));
        upgrade[4]=2;
        Check.Throws<ProtocolException>(()=>Read(1788,[..new byte[13],..upgrade]));
        Check.True(Read(549,[65,0,10,0,0,0,0,0,0]) is {Action:LocalInventoryAction.Transport,Source:65,Target:10});
        Check.Throws<ProtocolException>(()=>Read(549,[65,0,10,0,2,0,0,0,0]));
        Check.True(Read(272,[0,65,0,3,26,0,0,0,0,0]) is {Action:LocalInventoryAction.PetBead,List:3,Target:26});
        Check.True(Read(272,[0,65,0,0,10,0,0,0,0,0]) is null);
        Check.Throws<ProtocolException>(()=>Read(272,[0,65,0,7,0,0,1,0,0,0]));
        byte[] Use(uint template)=>new PacketWriter().U16(65).U8(0).U32(100).U32(template).U32(0).Bytes();
        Check.True(Read(44,Use(10149044)) is {Action:LocalInventoryAction.StoryBook});
        byte[] Book(uint chapter=2905,uint action=139,uint tail=0,byte list=0,uint reserved=0)
            =>new PacketWriter().U16(65).U8(list).U32(reserved).U32(action).U32(chapter).U32(tail).Bytes();
        Check.True(Read(507,Book()) is {Action:LocalInventoryAction.StoryBook,Source:65,Target:2905,Template:0});
        Check.True(Read(507,Book(action:137)) is null);
        foreach(var wrong in new[]{Book(0),Book(30000),Book(65536+2905),Book(tail:1),Book(list:1),Book(reserved:1),Book()[..18]})
            Check.Throws<ProtocolException>(()=>Read(507,wrong));
        Check.Bytes([1,65,0,0,139,0,0,0],LocalQuestTicketPackets.Accepted(LocalQuestTicketPackets.Read(Book())));
        foreach(uint id in new uint[]{10303196,10303197,10303198,490008331,490008332,490008333,490023497})
            Check.True(Read(44,Use(id)) is {Action:LocalInventoryAction.Open,Source:65});
        Check.True(LocalInventoryActionModule.Parse(44,77,Use(10306646),dungeonTicket:_=>LocalInventoryAction.DaybreakExtra)
            is {Action:LocalInventoryAction.DaybreakExtra});
        Check.True(Read(44,Use(490706394)) is {Action:LocalInventoryAction.Open});
        Check.True(Read(44,Use(2682951)) is {Action:LocalInventoryAction.Open});
        Check.True(Read(44,Use(24)) is null);
        Check.True(Read(780,new PacketWriter().U32(450004).Bytes()) is {Action:LocalInventoryAction.CraftEpic,Template:450004});
        Check.Throws<ProtocolException>(()=>Read(780,[1,2,3]));
        var title=new PacketWriter().I32(0).I32(-1).U32(26596).I32(4).I32(10).Bytes();
        Check.True(Read(405,title) is {Action:LocalInventoryAction.WithdrawTitle,Source:ushort.MaxValue,Target:4,Material:10});
        Check.Throws<ProtocolException>(()=>Read(404,title));
        return Task.CompletedTask;
    }
    private sealed class EpicCommerce(LocalEpicPieceCatalog pieces):ILocalCommerceCatalog
    {
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)=>new Dictionary<uint,uint>{{3037,1}};
        public (uint Piece,uint Count)? DisassemblyPieces(uint template,Random random)=>pieces.Roll(template,random);
        public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)=>throw new NotSupportedException();
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>throw new NotSupportedException();
        public uint SalePrice(uint template)=>0;
        public void RequireNpc(LocalCharacter character,uint npc){}
    }
    private static async Task Epic()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var pieces=new LocalEpicPieceCatalog(provider);
        const uint gear=450004,piece=10300000;
        Check.Equal(1370,pieces.Count);
        Check.Equal(new LocalEpicPieceRecipe(piece,1000,12,12),pieces.Recipe(gear)!);
        Check.True(pieces.Roll(1,new Random(1)) is null);
        var catalog=new LocalInventoryActionCatalog(provider,new LocalEmblemSocketCatalog(provider),new LocalQuestCatalog(provider));
        var output=catalog.EpicRecipe(gear).Template;
        var items=new LocalPvfItemTemplates(provider);items.Prepare([3037u,10099775u,10158124u]);
        var seed=await LocalGmGameTests.New("epic-pieces",weight:1000000);
        await seed.Store.ReleaseOwnerAsync(seed.Account.OwnerGuid,default);
        var path=Path.Combine(Program.Work,"epic-pieces-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,seed.Path,null,default);
        var store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!);
        await store.InitializeLocalEntryAsync(default);
        LocalAccountSnapshot acc;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();acc=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(acc,acc with {Phase=LocalEntryPhase.TownReady,Selected=acc.Characters[0]},false,default))
        {select.Commit();acc=select.Proposed;}
        var before=await store.ReadAssetsAsync(acc,default);
        void Commit(IPreparedLocalAssetsWrite write)
        {
            using(write){write.Commit();acc=write.ProposedAccount;before=write.ProposedAssets;}
        }
        var now=DateTimeOffset.UtcNow;
        var next=LocalAssetsRules.PlanGrant(acc,before,LocalGiftBoxRules.Grant(output,1,now,1234),
            new(items.Get(10099775)!,12,new(0,0)),new(items.Get(10158124)!,12,new(0,0)));
        Commit(await store.PrepareGameplayChangeAsync(acc,before,acc.Selected!,next,default));
        var row=LocalItemRules.All(before).Single(x=>x.Template.TemplateId==gear);
        var dis=LocalEquipmentDisassemblyRules.Plan(acc,before,new(1,0,ushort.MaxValue,1,[row.Slot]),new EpicCommerce(pieces),items,15);
        uint count=dis.EpicPieces[piece];
        Check.True(count is >=90 and <=110);
        Check.Throws<InvalidDataException>(()=>LocalEquipmentDisassemblyRules.ValidatePlan(acc,before,dis with {EpicPieces=dis.EpicPieces.Clear()}));
        using(await store.PrepareEquipmentDisassemblyAsync(acc,before,dis,default)){}
        Check.Equal(0,(await store.ReadEpicPiecesAsync(acc,default))!.Count);
        Commit(await store.PrepareEquipmentDisassemblyAsync(acc,before,dis,default));
        var wallet=(await store.ReadEpicPiecesAsync(acc,default))!;
        Check.Equal(count,wallet[piece]);
        Check.Bytes(new PacketWriter().U8(0).U32(1).U32(piece).U32(count).Bytes(),LocalInventoryActionModule.EpicList(wallet));
        var make=LocalInventoryActionRules.Plan(acc,before,new(LocalInventoryAction.CraftEpic,2,0,Template:gear),catalog,now.ToUnixTimeSeconds(),7890);
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var bad=await store.PrepareInventoryActionAsync(acc,before,make,default);});
        using(var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString()))
        {
            db.Open();using var sql=db.CreateCommand();
            sql.CommandText="UPDATE native_epic_piece SET amount=1000 WHERE template=10300000";
            Check.Equal(1,sql.ExecuteNonQuery());
        }
        using(await store.PrepareInventoryActionAsync(acc,before,make,default)){}
        Check.Equal(1000u,(await store.ReadEpicPiecesAsync(acc,default))![piece]);
        Commit(await store.PrepareInventoryActionAsync(acc,before,make,default));
        Check.Equal(0,(await store.ReadEpicPiecesAsync(acc,default))!.Count);
        var actual=LocalItemRules.All(await store.ReadAssetsAsync(acc,default));
        Check.True(actual.All(i=>i.Template.TemplateId is not (10099775 or 10158124)));
        Check.True(actual.Single(i=>i.Template.TemplateId==gear).InstanceId!=row.InstanceId);
    }

    private sealed class NoDaily:ILocalDungeonSpecialRewardCatalog
    {
        public byte GhentDailyLimit=>0;
        public LocalDungeonSpecialRewardPlan? Plan(LocalAccountSnapshot a,LocalAssetsSnapshot assets,LocalDungeonState run,DateTimeOffset now)=>null;
    }

    private static async Task DungeonTickets()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalInventoryActionCatalog(provider,new LocalEmblemSocketCatalog(provider),new LocalQuestCatalog(provider));
        var f=await QuestCinematicTests.Fixture.Create("dungeon-tickets");
        var actor=f.Account.Selected!;
        await f.Save(actor with {Level=100,Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with
            {Cleared=actor.Gameplay.Quests.Cleared.Add(12380,1)}}});
        await f.Position(38,1,100,100);
        var now=DateTimeOffset.UtcNow;
        var period=LocalOculusEntryRules.Periods(now);
        const uint entry=10319264,reward=10319319;
        Check.True(catalog.DungeonTicket(entry)==LocalInventoryAction.RevelationExtra&&catalog.DungeonTicket(reward)==LocalInventoryAction.RevelationRewardExtra);
        Check.True(catalog.DungeonTicket(10306646)==LocalInventoryAction.DaybreakExtra&&catalog.DungeonTicket(10306647)==null
            &&catalog.DungeonTicket(10306648)==null&&catalog.DungeonTicket(490704554)==null);
        LocalAssetGrant Grant(uint id)=>LocalGiftBoxRules.Grant(catalog.Item(id),1,now,123456);
        void Save(IPreparedLocalAssetsWrite write)
        {
            using(write){write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        }
        async Task Commit(LocalAssetsSnapshot assets)=>Save(await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,assets,default));
        await Commit(LocalAssetsRules.PlanGrant(f.Account,f.Assets,Grant(entry),Grant(reward),Grant(10306646),Grant(10306646)));
        LocalItemAsset Find(uint id)=>LocalItemRules.All(f.Assets).First(x=>x.Template.TemplateId==id);
        LocalInventoryActionCommand Use(uint id)
        {
            var slot=Find(id).Slot;
            var body=new PacketWriter().U16(slot).U8(0).U32(0).U32(77).U32(0).U32(0).Bytes();
            Check.True(LocalInventoryActionModule.Parse(507,1,body,bagTemplate:_=>10306647,dungeonTicket:catalog.DungeonTicket) is null);
            var cmd=LocalInventoryActionModule.Parse(507,1,body,bagTemplate:s=>s==slot?id:0,dungeonTicket:catalog.DungeonTicket)!;
            body[11]=1;
            Check.Throws<ProtocolException>(()=>LocalInventoryActionModule.Parse(507,1,body,bagTemplate:_=>id,dungeonTicket:catalog.DungeonTicket));
            return cmd;
        }
        LocalInventoryActionPlan Plan(LocalInventoryActionCommand use,DateTimeOffset stamp)=>
            LocalInventoryActionRules.Plan(f.Account,f.Assets,use,catalog,stamp.ToUnixTimeSeconds(),0,stamp.Millisecond);
        var first=Use(entry);var second=Use(reward);
        Check.Throws<InvalidDataException>(()=>Plan(first,now));
        async Task Record(LocalRewardReceipt receipt)=>await Commit(LocalAssetsRules.PlanChange(f.Account,f.Assets,[],[],new(),receipt));
        async Task Admit()
        {
            var h=await f.Store.ReadAbaddonHistoryAsync(f.Account,default);
            Check.Equal(LocalDungeonRejection.None,LocalCountedDungeon.Check(LocalCountedDungeon.Revelation,f.Assets,h,now,Guid.NewGuid(),out var receipt));
            await Record(receipt);
        }
        await Admit();
        var executor=new LocalInventoryActionExecutor(f.Store,catalog,new FoundationExecutor());
        var denied=await executor.ExecuteAsync(second,f.Context(),default);
        Check.True(denied is {Prepared:null,Outcome:LocalInventoryActionResult {Status:"Rejected"}});
        Check.Equal(second.Source,Find(reward).Slot);
        var entryPlan=Plan(first,now);
        using(await f.Store.PrepareInventoryActionAsync(f.Account,f.Assets,entryPlan,default)){}
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(first.Source,Find(entry).Slot);
        Save(await f.Store.PrepareInventoryActionAsync(f.Account,f.Assets,Plan(first,now),default));
        Check.Throws<InvalidDataException>(()=>Plan(first,now));
        Check.Equal(new LocalRevelationUsage(0,0,0),LocalRevelationUsage.Read(f.Assets.Receipts.Keys,period));
        await Admit();
        await Record(new(LocalRevelationUsage.Awards(period.Week)+Guid.NewGuid().ToString("N"),"test","delivered"));
        var before=f.Assets;
        // 共用入口从通信器注册，经任务券、背包动作和装扮预设逐层分流。用同一测试动作值验证以槽内脚本定券种。
        var projection=new LocalDungeonSpecialRewardCountExecutor(f.Store,new NoDaily(),executor);
        var review=new LocalTitleQuestExecutor(f.Store,projection,()=>[]);
        await using var owner=new GameSession(8,new EvildomWarTests.Seed(review));
        await f.Reconnect(owner.Id);
        foreach(var state in new IModuleState[]{f.Account,f.Assets,new LocalChannelState(LocalChannelKind.Town)})
            await owner.SubmitAsync(new EvildomWarTests.SeedCommand(state));
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>{
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        var routes=new LocalQuestTicketModule(f.Catalog).Routes(LocalCommunicatorModule.Routes([]));
        var titles=new LocalTitleQuestModule(()=>[]);
        var registry=new RouteRegistry(LocalAvatarPresetModule.Routes(titles.Observe(
            LocalInventoryActionModule.Routes(routes,f.Catalog,titles,f.Store,catalog))));
        var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,LocalQuestTicketPackets.UseOpcode);
        Check.True(registry.TryGet(key,out var handler));
        var body=new PacketWriter().U16(second.Source).U8(0).U32(0).U32(77).U32(0).U32(0).Bytes();
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,key.Opcode,8,body),
            TransportKind.Game,PacketDirection.ClientToServer);
        Check.True(BodyProbes.For(key.Opcode)!.Accepts(packet));
        Check.Equal("LocalInventoryActionUsed",(await handler.HandleAsync(packet,context,default)).Outcome);
        Check.Bytes(LocalQuestTicketPackets.Accepted(LocalQuestTicketPackets.Read(body)),frames[0].Body);
        Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{507,14,537,1734,707}));
        Check.Bytes(LocalEvildomWarPackets.Remaining(LocalCountedDungeon.Revelation,2,6),frames[2].Body);
        Check.Bytes(LocalDungeonSpecialRewardPackets.Remaining([(LocalCountedDungeon.Revelation,6)]),frames[3].Body);
        f.Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        await f.Reconnect(Guid.NewGuid());
        Check.True(before.Receipts.Keys.All(f.Assets.Receipts.ContainsKey));
        Check.Equal(new LocalRevelationUsage(0,0,0),LocalRevelationUsage.Read(f.Assets.Receipts.Keys,period));
        var peer=new LocalAbaddonHistory((ushort)(actor.Id+1),"Peer",before.Receipts);
        Check.Equal(new LocalRevelationUsage(0,1,1),LocalRevelationUsage.Read(f.Assets,[peer],period));
        Check.Equal(new LocalRevelationUsage(0,0,0),LocalRevelationUsage.Read(f.Assets,[peer],LocalOculusEntryRules.Periods(now.AddDays(7))));
        var panel=await f.Store.WeeklyPanelAsync(f.Account,new(782,[actor.Name],[]),[],default);
        Check.True(panel.Members.Single().Counts.Single(x=>x.Column==21) is {Day:0,Week:0});
        LocalInventoryActionCommand Dawn()=>new(LocalInventoryAction.DaybreakExtra,2,Find(10306646).Slot,Template:10306646);
        Save(await f.Store.PrepareInventoryActionAsync(f.Account,f.Assets,Plan(Dawn(),now),default));
        await f.Reconnect(Guid.NewGuid());
        Check.Throws<InvalidDataException>(()=>Plan(Dawn(),now.AddMilliseconds(9999)));
        var ready=Plan(Dawn(),now.AddSeconds(10));
        var daily=LocalHarlemDaily.Read(ready.Assets,now.AddSeconds(10));
        Check.Equal((byte)4,daily.Remaining().Single(r=>r.Dungeon==530).Left);
        Check.Equal((byte)2,LocalHarlemDaily.Read(ready.Assets,now.AddDays(1)).Remaining().Single(r=>r.Dungeon==530).Left);
        Check.Equal((byte)1,(daily with {Assault=3}).Remaining().Single(r=>r.Dungeon==7327).Left);
        Check.Equal((byte)0,(daily with {Assault=3,Hidden=1}).Remaining().Single(r=>r.Dungeon==7327).Left);
    }

    private static async Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var q=new LocalQuestCatalog(provider);
        var ids=provider.ReadIndex("quest",1048576).Entries.Where(p=>p.Value.StartsWith("n_quest/StoryBook/",StringComparison.OrdinalIgnoreCase))
            .Select(p=>(ushort)p.Key).ToArray();
        Check.Equal(53,q.Prepare(ids));Check.Equal(51,q.All.Count(x=>x.Kind==LocalQuestKind.StoryBook));
        Check.Equal(2,q.All.Count(x=>x.Kind==LocalQuestKind.MeetNpc));
        var sockets=new LocalEmblemSocketCatalog(provider);
        var catalog=new LocalInventoryActionCatalog(provider,sockets,q);
        var volumes=Enumerable.Range(10149044,45).Concat(Enumerable.Range(10160467,3)).Concat(Enumerable.Range(10162995,4)).Append(10317368);
        Check.True(ids.Order().SequenceEqual(volumes.Select(i=>catalog.StoryQuest((uint)i)).Order()));
        foreach(int id in volumes)Check.Equal((uint)id,LocalStoryBooks.BookFor(catalog.StoryQuest((uint)id)));
        foreach(uint id in new uint[]{10303196,10303197,10303198,490008331,490008332,490008333,490023497})
            Check.Equal((ushort)0,catalog.StoryQuest(id));
        Check.Equal(490706338u,catalog.BrightUpgrade(2500031));Check.Equal(0u,catalog.BrightUpgrade(490706338));
        Check.Equal(490703546u,catalog.PetBead(490705785)!.CardTemplateId);
        Check.Equal(200u,catalog.PetBead(10315583)!.Materials[10315557]);
        Check.True(catalog.PetBead(490703546) is null);

        var f=await QuestCinematicTests.Fixture.Create("item-actions",catalog:q);
        await f.Save(f.Account.Selected! with {Level=100});await f.Position(38,1,100,100);
        f.Sql("UPDATE local_entry_accounts SET cargo_capacity=1");
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        const uint ring=100322708,epic=400320498,device=490709680,petId=100330838,title=26596;
        var ordinary=new LocalPvfItemTemplates(provider);
        foreach(var id in new[]{ring,epic,device,title})ordinary.PrepareGm(id);
        var special=new LocalPvfSpecialTemplates(provider);special.Prepare([petId]);
        var now=DateTimeOffset.UtcNow;long time=now.ToUnixTimeSeconds();
        LocalAssetGrant Give(uint id,uint count=1)=>LocalGiftBoxRules.Grant(id is ring or epic or device or title?ordinary.GetGm(id)!:catalog.Item(id),count,now,123456);
        var grant=LocalGiftSpecialRewards.Pet(special.Get(petId)!,now,"Bobi");
        var profile=LocalSpecialAssetsRules.PlanGrant(f.Account.Selected!.Gameplay,[grant]);
        var assets=LocalAssetsRules.PlanGrant(f.Account,f.Assets,Give(490705785,2),Give(10315583),Give(10149044),Give(490023497),
            Give(490021213,2),Give(490021205,3),Give(490706394,2),Give(ring),Give(device),Give(2500031,3),
            Give(2500034),Give(490022661,2),Give(epic),Give(title),Give(10306646));
        void Save(IPreparedLocalAssetsWrite write)
        {
            using(write){write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        }
        Save(await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected! with {Gameplay=profile},assets,default));
        LocalItemAsset Item(uint id)=>LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==id);
        ushort Slot(uint id)=>Item(id).Slot;
        LocalSpecialAsset Pet()=>f.Account.Selected!.Gameplay.SpecialAssets.Items.Single();
        LocalInventoryActionPlan Plan(LocalInventoryActionCommand request)=>LocalInventoryActionRules.Plan(f.Account,f.Assets,request,catalog,time,2);
        async Task Apply(LocalInventoryActionCommand request)
        {
            var plan=Plan(request);
            Check.Throws<InvalidDataException>(()=>LocalInventoryActionRules.Validate(f.Account,f.Assets,plan with {Assets=f.Assets}));
            Save(await f.Store.PrepareInventoryActionAsync(f.Account,f.Assets,plan,default));
        }
        var openBook=new LocalInventoryActionCommand(LocalInventoryAction.Open,40,Slot(490023497),Template:490023497);
        Check.True(ReferenceEquals(f.Assets,Plan(openBook).Assets));
        var bookEffect=await new LocalInventoryActionExecutor(f.Store,catalog,new FoundationExecutor()).ExecuteAsync(openBook,f.Context(),default);
        Check.True(bookEffect is {Prepared:null,Outcome:LocalInventoryActionResult {Status:"Opened"}});
        Check.Throws<InvalidDataException>(()=>Plan(openBook with {Action=LocalInventoryAction.StoryBook,Target=3104,Template=0}));
        var extra=new LocalInventoryActionCommand(LocalInventoryAction.DaybreakExtra,42,Slot(10306646),Template:10306646);
        await Apply(extra);
        Check.Throws<InvalidDataException>(()=>Plan(extra));
        Check.Equal(1,LocalDungeonEntryMaterials.DaybreakExtra(await f.Store.ReadAssetsAsync(f.Account,default),now));
        Check.Equal(0,LocalDungeonEntryMaterials.DaybreakExtra(f.Assets,now.AddDays(1)));
        var pet=Pet();
        var bead=new LocalInventoryActionCommand(LocalInventoryAction.PetBead,1,Slot(490705785),7,pet.Slot);
        Check.Throws<InvalidDataException>(()=>Plan(bead with {Source=Slot(10315583)}));
        Check.Equal(490703546u,Plan(bead).Character.Gameplay.SpecialAssets.Items.Single().Attributes.Enchantment);
        var actor=f.Account.Selected!;
        await f.Save(actor with {Gameplay=actor.Gameplay with {SpecialAssets=new([pet with {Location=3,Slot=26}])}});
        var worn=bead with {List=3,Target=26};
        await Apply(worn);Check.Throws<InvalidDataException>(()=>Plan(worn));
        Check.Equal(1u,Item(490705785).Count);
        var pattern=new LocalInventoryActionCommand(LocalInventoryAction.Pattern,2,Slot(490021213),
            Target:Slot(490021205),Material:Slot(490021205),Extra:Slot(490021205));
        await Apply(pattern);Check.Equal(1u,Item(490021207).Count);Check.Equal(1u,Item(490021213).Count);
        Check.Throws<InvalidDataException>(()=>Plan(pattern));
        var target=Item(ring);
        Save(await f.Store.PrepareEquipmentSocketAsync(f.Account,f.Assets,
            LocalEquipmentSocketRules.Plan(f.Account,f.Assets,new(3,target.Slot,13,Slot(device)),sockets,time),default));
        Save(await f.Store.PrepareEquipmentEmblemAsync(f.Account,f.Assets,
            LocalEquipmentEmblemRules.Plan(f.Account,f.Assets,new(4,target.Slot,13,[new(Slot(2500031),14,0)]),sockets,time),default));
        var upgrade=new LocalInventoryActionCommand(LocalInventoryAction.BrightUpgrade,5,Slot(490706394),Target:target.Slot,Material:Slot(2500031));
        Check.Throws<InvalidDataException>(()=>Plan(upgrade with {Material=Slot(2500034)}));
        Check.Throws<InvalidDataException>(()=>Plan(upgrade with {Extra=1}));
        await Apply(upgrade);Check.Throws<InvalidDataException>(()=>Plan(upgrade));
        Check.Equal(1u,Item(490706394).Count);Check.Equal(1u,Item(2500031).Count);
        var gear=Item(epic);
        var transfer=new LocalInventoryActionCommand(LocalInventoryAction.Transport,6,Slot(490022661),Target:gear.Slot);
        Check.Throws<InvalidDataException>(()=>Plan(transfer with {Target=target.Slot}));
        Check.Throws<InvalidDataException>(()=>LocalInventoryActionRules.Plan(f.Account,f.Assets with {AccountCargoCapacity=0},transfer,catalog,time,0));
        // 防具、首饰规则只收各自部位，神话规则不收普通史诗。
        Check.True(catalog.Transportable(490707227,gear.Template)&&catalog.Transportable(490017289,gear.Template));
        Check.True(catalog.Transportable(490707894,gear.Template)!=catalog.Transportable(490707895,gear.Template)
            ||catalog.Transportable(490019419,gear.Template));
        Check.True(!catalog.Transportable(490708031,gear.Template)&&!catalog.Transportable(490709688,gear.Template));
        ordinary.PrepareGm(100050897);var myth=ordinary.GetGm(100050897)!;
        Check.True(catalog.Transportable(490708031,myth)&&!catalog.Transportable(490022661,myth));
        Check.True(catalog.StoneType(490706394) is null&&catalog.StoneType(uint.MaxValue) is null);
        // 所有带标签的石头都要能读出规则并完成一次判断。
        var texts=provider.ReadCommerceIndex("stackable").Entries.Where(p=>p.Key is >=2682949 and <=2682952 or 2683802 or 2683828 or 10000705 or 10004534
            or 10147922 or 10151412 or 10157997 or 10162260 or 10307370 or 10315793 or 10316238 or 10317332 or 10317874 or 10317893 or 10320638 or 10321496
            or 490013724 or 490014151 or 490016799 or 490017289 or 490019418 or 490019419 or 490022661 or 490705481 or 490707227 or 490707228
            or 490707894 or 490707895 or 490707962 or 490707964 or 490708031 or 490708658 or 490709224 or 490709234 or 490709353 or 490709413
            or 490709589 or 490709665 or 490709688).Select(p=>(uint)p.Key).ToArray();
        Check.Equal(43,texts.Length);
        foreach(uint id in texts){Check.True(catalog.StoneType(id) is not null);catalog.Transportable(id,gear.Template);}
        // 2682951：80 级及以下史诗武器、首饰，等级分多段。
        const uint oldWeapon=27098,oldStone=2682951;
        ordinary.PrepareGm(oldWeapon);var old=ordinary.GetGm(oldWeapon)!;
        Check.True(catalog.Transportable(oldStone,old)&&!catalog.Transportable(oldStone,gear.Template));
        Check.True(!catalog.Transportable(2682952,old)&&!catalog.Transportable(490022661,old)&&!catalog.Transportable(2682949,old));
        ordinary.PrepareGm(26087);Check.True(catalog.Transportable(490705481,ordinary.GetGm(26087)!)&&!catalog.Transportable(oldStone,ordinary.GetGm(26087)!));
        ordinary.PrepareGm(100322826);Check.True(catalog.Transportable(490709234,ordinary.GetGm(100322826)!));
        await Apply(transfer);Check.Equal(1u,Item(490022661).Count);
        f.Sql("UPDATE local_entry_accounts SET cargo_capacity=2");
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        ordinary.PrepareGm(oldStone);
        Save(await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,LocalAssetsRules.PlanGrant(f.Account,f.Assets,
            LocalGiftBoxRules.Grant(ordinary.GetGm(oldStone)!,1,now,1),LocalGiftBoxRules.Grant(old,1,now,1)),default));
        await Apply(new(LocalInventoryAction.Transport,66,Slot(oldStone),Target:Slot(oldWeapon)));
        Check.Equal((byte)12,Item(oldWeapon).Location);Check.True(!LocalItemRules.All(f.Assets).Any(x=>x.Template.TemplateId==oldStone));
        var story=q.Get(3104)!;
        Check.True(LocalQuestsRules.AcceptanceIssue(f.Account.Selected!,story,q) is not null);
        var read=new LocalInventoryActionCommand(LocalInventoryAction.StoryBook,7,Slot(10149044),Template:10149044);
        var request=new PacketWriter().U16(read.Source).U8(0).U32(0).U32(139).U32(3104).U32(0).Bytes();
        var via507=LocalInventoryActionModule.Parse(507,7,request)!;
        Check.True(Plan(read).Character.Gameplay.StoryVolumes.Contains(3104));
        Check.Throws<InvalidDataException>(()=>Plan(via507 with {Target=2905}));
        Check.Throws<InvalidDataException>(()=>Plan(via507 with {Source=Slot(title)}));
        Check.Throws<InvalidDataException>(()=>Plan(via507 with {Target=0}));
        var executor=new LocalInventoryActionExecutor(f.Store,catalog,new FoundationExecutor());
        var effect=await executor.ExecuteAsync(via507,f.Context(),default);
        using(var pending=effect.Prepared)
        {
            Check.True(pending is not null&&pending.Commit() is null);
            var result=(LocalInventoryActionResult)pending!.Success.Outcome!;
            f.Account=result.Account;f.Assets=result.Assets!;
            var current=f.Context();
            var replay=new CommandContext(f.Account.OwnerGuid,current.Snapshot with
                {Modules=current.Snapshot.Modules!.SetItem(typeof(LocalInventoryActionReplay),result.Replay!)});
            var repeated=await executor.ExecuteAsync(via507,replay,default);
            Check.True(repeated is {Prepared:null,Outcome:LocalInventoryActionResult {Status:"Replay"}});
        }
        var physical=Item(title);
        var deposit=new LocalInventoryActionCommand(LocalInventoryAction.DepositTitle,8,physical.Slot,0,4,10,Template:title);
        Check.Throws<InvalidDataException>(()=>Plan(deposit with {Material=9}));
        var locked=physical with {Attributes=physical.Attributes with {Locked=true}};
        Check.Throws<InvalidDataException>(()=>LocalInventoryActionRules.Plan(f.Account,
            f.Assets with {Items=f.Assets.Items.Replace(physical,locked)},deposit,catalog,time,0));
        await Apply(deposit);
        await f.Reconnect(Guid.NewGuid());
        var stored=f.Account.Selected!.Gameplay.StoredTitles[4*256+10];
        Check.True(LocalItemRules.Same(physical,stored with {Slot=physical.Slot}));
        var display=new LocalTitleQuestExecutor(f.Store,new FoundationExecutor());
        var owner=f.Account.Selected!;
        var show=await display.ExecuteAsync(new LocalCloneTitleCommand(owner.Id,owner.Revision,title,
            System.Collections.Immutable.ImmutableDictionary<int,uint>.Empty),f.Context(),default);
        using(var chosen=show.Prepared)
        {
            Check.True(chosen!=null&&chosen.Commit()==null);
            var outcome=(LocalTitleQuestOutcome)chosen!.Success.Outcome!;
            f.Account=outcome.Account;f.Assets=outcome.StateChanges.OfType<LocalAssetsSnapshot>().Single();
        }
        Check.True(f.Account.Selected!.Gameplay.CloneTitle?.Instance==physical.InstanceId);
        Check.Equal(title,LocalEntryModule.View(f.Account.Selected!).CloneTitle);
        var projected=LocalTitleQuestPackets.Physical(10,LocalAssetsModule.ItemView(stored),null);
        Check.Equal(34,projected.Length);Check.Equal(title,BinaryPrimitives.ReadUInt32LittleEndian(projected.AsSpan(2)));
        var onlyTitle=LocalTitleQuestPackets.Book(4,new(){[10]=projected});
        Check.Equal(45,onlyTitle.Length);Check.Bytes(projected,onlyTitle[11..]);
        var mixed=LocalTitleQuestPackets.Book(4,new(){[10]=projected,[11]=LocalTitleQuestPackets.Entry(11,26649),[12]=projected});
        Check.Equal(109,mixed.Length);
        Check.Equal(4u,BinaryPrimitives.ReadUInt32LittleEndian(mixed.AsSpan(11+22)));
        Check.Equal(26649u,BinaryPrimitives.ReadUInt32LittleEndian(mixed.AsSpan(45+2)));
        Check.Bytes(projected,mixed[75..]);
        var withdraw=deposit with {Action=LocalInventoryAction.WithdrawTitle,Source=ushort.MaxValue};
        await Apply(withdraw);Check.Throws<InvalidDataException>(()=>Plan(withdraw));
        Check.True(f.Account.Selected!.Gameplay.CloneTitle==null);
        Check.Equal(0u,LocalEntryModule.View(f.Account.Selected!).CloneTitle);
        Check.True(LocalItemRules.Same(physical,Item(title) with {Slot=physical.Slot}));
        Check.True(LocalQuestsRules.AcceptanceIssue(f.Account.Selected!,story,q) is null);
        Check.True(!f.Account.Selected!.Gameplay.Quests.Cleared.ContainsKey(3104));
        Check.True(!f.Account.Selected!.Gameplay.Quests.Active.ContainsKey(3104));
        Check.True(!LocalItemRules.All(f.Assets).Any(i=>i.Template.TemplateId==10149044));
        await f.Apply(new LocalQuestAcceptCommand(3104),LocalGameplayStatus.Accepted);
        Check.Equal(0u,LocalQuestsRules.Remaining(f.Account.Selected!,f.Assets,story,q));
        await f.Apply(new LocalQuestCompleteCommand(3104),LocalGameplayStatus.Completed);
        await f.Reconnect(Guid.NewGuid());
        Check.True(LocalStoryBooks.Read(f.Account,f.Account.Selected!,q.StoryBookIds) is [{Quest:3104,Completed:true}]);
        await f.Reject(new LocalQuestAcceptCommand(3104));
        string committed=f.Facts();
        await f.Apply(new LocalQuestCompleteCommand(3104),LocalGameplayStatus.Completed);
        Check.Equal(committed,f.Facts());
        Check.True(LocalItemRules.Same(gear with {Location=12,Slot=0},Item(epic)));
        var saved=Item(ring);Check.Equal(target.InstanceId,saved.InstanceId);
        Check.Equal(490706338u,BinaryPrimitives.ReadUInt32LittleEndian(saved.Raw119.AsSpan(61,4)));
        Check.Equal(-1,BinaryPrimitives.ReadInt32LittleEndian(saved.Raw119.AsSpan(65,4)));
        Check.Equal(pet.InstanceId,Pet().InstanceId);Check.Equal(pet.Pet!.NativeSerial,Pet().Pet!.NativeSerial);
        Check.Equal(490703546u,BinaryPrimitives.ReadUInt32LittleEndian(Pet().Core153.AsSpan(14,4)));
    }
}
