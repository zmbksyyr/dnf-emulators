using System.Buffers.Binary;
using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class ExpertJobTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("C408 Expert job single extraction, retained tools, weighted grants, rollback and replay",Extraction);
        yield return ("Expert job requests and native replies keep their field layouts",Packets);
        yield return ("Expert job tables, recipes, tools and route quests load from the matched PVF",Catalog);
        yield return ("Expert job learning, crafting, machines, enchanting and giving up persist and reopen",Flow);
        yield return ("Expert job stalls open, serve paying guests atomically and close",Stalls);
    }

    private static Task Packets()
    {
        var produce=LocalExpertJobPackets.ReadProduce([0x15,0xAC,0x27,0,3,0,0xFF,0xFF,0,0,0,0]);
        Check.True(produce is {Recipe:2599957,Count:3,Catalyst:ushort.MaxValue});
        Check.Throws<ProtocolException>(()=>LocalExpertJobPackets.ReadProduce([1,0,0,0,0,0,255,255]));
        Check.Throws<ProtocolException>(()=>LocalExpertJobPackets.ReadEmpty([0,1]));
        var self=LocalExpertJobPackets.ReadSelfDisassembly([7,0,0,2,9,0,10,0,0,0]);
        Check.True(self.Owner==7&&self.Slots.SequenceEqual(new ushort[]{9,10}));
        Check.Bytes([2,0],LocalExpertJobPackets.Details(new(2,0,[],0,0)));
        Check.Bytes([0,1,1,9,0,0,0,2,0,1,3,0,0,0,44,1,0,0],LocalExpertJobPackets.Details(new(0,1,[9],3,300){CardGrades=[0,1]}));
        Check.Bytes([0,2,1,9,0,0,0],LocalExpertJobPackets.Details(new(0,2,[9],3,300)));
        Check.Bytes([0,3,3,0,0,0,44,1,0,0],LocalExpertJobPackets.Details(new(0,3,[9],3,300)));
        Check.Bytes([1,1,5,0,0,0,0,43,1,0,0,2,0,0,0,1,0,0,0],LocalExpertJobPackets.Enchanted(true,5,299,2,1));
        byte[] stall=[0,1,0,0,0,4,0xF4,1,0,0,10,0,20,0,0,0];
        Check.True(LocalExpertJobPackets.ReadStall(stall) is {Kind:0,Fee:500,X:10,Y:20});
        Check.True(LocalExpertJobPackets.ReadStall([3,0,0,0,0,0xF4,1,0,0,10,0,20,0,0,0]) is {Kind:3,Fee:500,X:10,Y:20});
        Check.Throws<ProtocolException>(()=>LocalExpertJobPackets.ReadStall([1,..stall[1..]]));
        Check.Throws<ProtocolException>(()=>LocalExpertJobPackets.ReadStall(stall[..14]));
        LocalExpertStallView shown=new(3,7,4,38,1,10,20,500,[0,1]);
        Check.Bytes([3,7,0,1,0,0,0,4,38,0,0,0,1,0,0,0,10,0,20,0,0xF4,1,0,0,1,2,0,1],LocalExpertJobPackets.StallShown(shown));
        Check.Equal(25,LocalExpertJobPackets.StallShown(shown with {Kind=0}).Length);
        Check.Bytes([1,3,7,0,44,1,0,0],LocalExpertJobPackets.StallVisited(shown,false,300));
        Check.Bytes([1,0,4,0xF4,1,0,0,44,1,0,0],LocalExpertJobPackets.StallVisited(shown with {Kind=0},false,300));
        Check.Bytes([7,0],LocalExpertJobPackets.StallRemoved(7));
        return Task.CompletedTask;
    }

    private static PvfResourceProvider Pvf()=>new(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));

    private static Task Catalog()
    {
        using var resources=Pvf();
        var catalog=new LocalExpertJobCatalog(resources);
        foreach(byte job in new byte[]{1,2,3,4})Check.True(catalog.Table(job) is {Thresholds:[20,..],GiveUpCosts:[1000,..]},"Job table "+job);
        var enchanter=catalog.Table(1);
        Check.True(enchanter.CardRecipes.Length==6&&enchanter.CardRates[1].Rates[0]==100&&enchanter.Machines.Length==11&&enchanter.CardBeads.Count>500);
        Check.True(catalog.Table(3).Disassembly.Count>10&&catalog.Table(3).SelfServicePart is {Rate:80,Item:2610045,Count:1});
        // 附加产物按组号取：传说用第 7 组（无尽的永恒/金色小晶块），不是第 6 组。
        var machine=catalog.Table(3);
        Check.True(machine.Disassembly.Where(x=>x.Key.Rarity==6).All(x=>x.Value is {BonusGroup:7,BigWinGroup:6}));
        Check.True(machine.Disassembly.Where(x=>x.Key.Rarity==6).All(x=>x.Value.BigWinRate>0)&&machine.StallCharge==10000);
        Check.True(LocalExpertJobRules.RepairPrice(300,299,300)==1&&LocalExpertJobRules.RepairPrice(300,0,300)==300);
        Check.True(machine.Bonuses.Where(x=>x.Group==7).Select(x=>x.Item).Order().SequenceEqual(new uint[]{3262,3332}));
        Check.True(machine.Disassembly.Where(x=>x.Key.Rarity==4).All(x=>x.Value is {BonusGroup:0,BigWinGroup:0}));
        Check.True(catalog.Formula(10015129) is {Job:1,Rank:1,Enchant:true,Inputs.Length:2});
        Check.True(catalog.Formula(2600149) is {Job:2,Product:>0} potion&&!potion.Inputs.IsEmpty);
        Check.True(catalog.Formula(10002594) is {Job:1,Product:10002600});
        Check.True(catalog.Formula(3037) is null);
        foreach(uint tool in Enumerable.Range(1,4).SelectMany(x=>catalog.Table((byte)x).ToolExperience.Keys))
            Check.True(catalog.Tool(tool) is {Level:>0},"Tool "+tool);
        var quests=new LocalQuestCatalog(resources);
        var ids=LocalExpertJobRules.Routes.SelectMany(x=>x.Quests).ToArray();
        quests.Prepare(ids);
        foreach(ushort id in ids)Check.True(quests.Get(id) is {UnsupportedReason:null},$"Quest {id}: {quests.Get(id)?.UnsupportedReason??"absent"}");
        foreach(var route in LocalExpertJobRules.Routes)Check.True(quests.Get(route.Final)!.Kind==LocalQuestKind.ExpertPractice);
        // 任务券和补领都不能跳过副职业的选择与实践。
        foreach(ushort id in ids)Check.True(quests.TicketQuests.SingleOrDefault(q=>q.Id==id) is null or {UnsupportedReason:not null},"Ticket quest "+id);
        return Task.CompletedTask;
    }

    private sealed record Seed(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):SessionCommand,IModuleOutcome
    {
        public string Status=>"Seed";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,LocalDungeonState.Empty];
    }
    private sealed class Bootstrap(ICommandExecutor executor):ICommandExecutor,IFrameHandler
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Seed seed?ValueTask.FromResult(new CommandEffect("Seed",seed)):executor.ExecuteAsync(command,context,token);
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult(packet.Opcode==143?"LocalEntryTownReady":"Ordinary"));
    }

    private static async Task Flow()
    {
        using var resources=Pvf();
        var items=new LocalPvfItemTemplates(resources);
        var catalog=items.ExpertJobs;
        var craft=new LocalEquipmentCraftCatalog(resources);craft.Prepare([]);
        var quests=new LocalQuestCatalog(resources);quests.Prepare(LocalExpertJobRules.Routes.SelectMany(x=>x.Quests));
        LocalItemTemplate Template(uint id){items.PrepareGm(id);return items.GetGm(id)??throw new InvalidOperationException("Missing template "+id);}
        const uint sword=401040091,epic=100050921,mythic=100090536;
        var enchanter=catalog.Table(1);
        craft.PrepareUse(sword,enchanter.CardBeads.First().Value);
        string type=craft.FindEquipment(sword)!.EquipmentType;
        var card=enchanter.CardBeads.Where(x=>catalog.CardRarity(x.Key)==0).First(x=>
        {
            try{craft.PrepareUse(sword,x.Value);return craft.FindEnchant(x.Value) is {} bead&&bead.CardTemplateId==x.Key
                &&bead.UpgradeLevels.Contains((byte)1)&&bead.EquipmentTypes.Contains(type,StringComparer.OrdinalIgnoreCase);}
            catch(InvalidDataException){return false;}
        }).Key;
        var potion=catalog.Formula(2600149)!;
        var supplies=new Dictionary<uint,uint>{[3037]=500,[3227]=100,[3166]=300,[card]=6,[2610039]=6};
        foreach(var input in potion.Inputs)supplies[input.Template]=Math.Max(200,supplies.GetValueOrDefault(input.Template));

        var old=await LocalGmGameTests.New("expert",weight:1000000);
        var path=Path.Combine(Program.Work,"expert-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,old.Path,null,default);
        var store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!);
        await store.InitializeLocalEntryAsync(default);
        ICommandExecutor executor=new LocalQuestsExecutor(store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),Template,new FoundationExecutor());
        executor=new LocalExpertJobExecutor(store,catalog,craft,Template,(_,_)=>{},executor);
        executor=new LocalMonsterCardExecutor(store,new LocalMonsterCardCatalog(resources),executor);
        var bootstrap=new Bootstrap(executor);
        await using var session=new GameSession(4,bootstrap);
        LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(session.Id,default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with
            {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
        {select.Commit();account=select.Proposed;}
        var before=await store.ReadAssetsAsync(account,default);
        var amplified=LocalGiftBoxRules.Grant(Template(epic),1,DateTimeOffset.UtcNow,1005);
        amplified=amplified with {Attributes=amplified.Attributes with {Reinforcement=12,InitialAmplification=true,AmplificationType=1,AmplificationValue=126},
            Raw119=amplified.Raw119.SetItem(10,12).SetItem(19,1).SetItem(20,126)};
        var grants=supplies.Select(x=>new LocalAssetGrant(Template(x.Key),x.Value,new(0,0)))
            .Concat(Enumerable.Range(1,4).Select(i=>LocalGiftBoxRules.Grant(Template(sword),1,DateTimeOffset.UtcNow,(uint)(1000+i))))
            .Append(amplified)
            .Concat(Enumerable.Range(1,7).Select(i=>LocalGiftBoxRules.Grant(Template(epic),1,DateTimeOffset.UtcNow,(uint)(1005+i))))
            .Append(LocalGiftBoxRules.Grant(Template(mythic),1,DateTimeOffset.UtcNow,1013)).ToImmutableArray();
        var next=LocalAssetMutations.PlanChange(account,before,[],grants,new(Gold:5_000_000));
        var selected=account.Selected!;
        using(var save=await store.PrepareGameplayChangeAsync(account,before,selected with {Level=100,
            Gameplay=selected.Gameplay with {Progression=selected.Gameplay.Progression with {GrowType=1}}},next,default))
        {save.Commit();account=save.ProposedAccount;}
        await session.SubmitAsync(new Seed(account,await store.ReadAssetsAsync(account,default)));

        void Sql(string sql)
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=SqliteOpenMode.ReadWrite,Pooling=false,ForeignKeys=true}.ToString());
            db.Open();using var cmd=db.CreateCommand();cmd.CommandText=sql;cmd.ExecuteNonQuery();
        }
        string Doc()
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());
            db.Open();using var cmd=db.CreateCommand();cmd.CommandText="SELECT payload FROM native_character_doc WHERE domain='subjob'";return cmd.ExecuteScalar() as string??"";
        }
        var routes=LocalExpertJobModule.Routes(new ushort[]{26,34,44,143}.Select(op=>new KeyValuePair<RouteKey,IFrameHandler>(
            new(TransportKind.Game,PacketDirection.ClientToServer,1,op),bootstrap)),catalog,quests).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        var frames=new List<WirePacket>();
        var context=new RouteContext(session,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
            (_,_)=>ValueTask.CompletedTask){ChannelId=LocalChannelCatalog.WeiyangId};
        ushort seq=0;
        async Task<RouteResult> Send(ushort op,byte[] body)
        {
            frames.Clear();
            var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,++seq,body);
            return await routes[op].HandleAsync(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer),context,default);
        }
        LocalCharacter Me()=>session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        LocalAssetsSnapshot Assets()=>session.Snapshot.Get<LocalAssetsSnapshot>()!;
        LocalExpertJobState State()=>LocalExpertJobRules.State(Me().Gameplay);
        long Count(uint id)=>Assets().Items.Where(x=>x.Location==0&&x.Template.TemplateId==id).Sum(x=>(long)x.Count);
        ushort Slot(uint id)=>LocalItemRules.All(Assets()).First(x=>x.Location==0&&x.Template.TemplateId==id).Slot;
        async Task Run(ushort op,byte[] body)
        {
            var result=await Send(op,body);
            Check.True(result.Outcome=="LocalExpertJobApplied"&&frames.Single(f=>f.Class==1) is {Body:[1,..]} ack&&ack.Opcode==op,$"C{op}: {result.Outcome} {result.Detail}");
            var saved=await store.ReadAssetsAsync(session.Snapshot.Get<LocalAccountSnapshot>()!,default);
            Check.True(LocalItemRules.SameAssets(Assets(),saved),$"C{op} left a stale session inventory");
        }
        async Task Refuse(ushort op,byte[] body)
        {
            var assets=Assets();var state=State();
            Check.Equal("LocalExpertJobRejected",(await Send(op,body)).Outcome);
            Check.True(LocalItemRules.SameAssets(assets,Assets())&&state==State()&&frames.Any(f=>f.Opcode==LocalServerNoticePackets.Opcode));
        }
        async Task Quest(ushort id,bool complete=true)
        {
            var accepted=(await session.SubmitAsync(new LocalQuestAcceptCommand(id))).Outcome as LocalGameplayOutcome;
            Check.True(accepted?.Result==LocalGameplayStatus.Accepted,$"Accept {id}: {accepted?.Result} {accepted?.Reason}");
            if(!complete)return;
            var done=(await session.SubmitAsync(new LocalQuestCompleteCommand(id))).Outcome as LocalGameplayOutcome;
            Check.True(done?.Result==LocalGameplayStatus.Completed,$"Complete {id}: {done?.Result} {done?.Reason}");
        }
        async Task Learn(byte job)
        {
            var route=LocalExpertJobRules.Routes[job-1];
            long glue=Count(3037);
            await Quest(route.Start);
            Check.True(State().Job==job&&Count(3037)==glue-100,"Learned job "+job);
        }
        byte[] Produce(uint recipe,ushort count)=>new PacketWriter().U32(recipe).U16(count).U16(ushort.MaxValue).Bytes();

        Check.Equal("LocalEntryTownReady",(await Send(143,[0])).Outcome);
        Check.True(frames.Single() is {Class:0,Opcode:205} empty&&empty.Body.SequenceEqual(new byte[]{0,0}));
        await Refuse(236,[]);

        // 炼金术师：制作扣料、经验上限、最后一个任务由实际制作推进。
        await Learn(2);
        Check.True(LocalExpertJobRules.AcceptanceIssue(Me(),2702) is not null&&LocalExpertJobRules.AcceptanceIssue(Me(),11007) is not null
            &&LocalExpertJobRules.AcceptanceIssue(Me(),11013) is null);
        Check.True(System.Text.Encoding.UTF8.GetByteCount(Doc())>0&&Doc().Contains("\"Job\":2",StringComparison.Ordinal));
        var skills=LocalSkillsModule.ExpertPages(Me());
        Check.True(skills.First.Count(x=>x.Id==193)==1&&skills.Second.Count(x=>x.Id==193)==1);
        var materials=potion.Inputs.ToDictionary(x=>x.Template,x=>Count(x.Template));
        // 事务中途失败时，材料与经验都不变。
        Sql("CREATE TRIGGER abort_expert BEFORE UPDATE ON native_character_doc BEGIN SELECT RAISE(ABORT,'rollback'); END");
        await Send(238,Produce(2600149,1));
        Sql("DROP TRIGGER abort_expert");
        Check.True(potion.Inputs.All(x=>Count(x.Template)==materials[x.Template]));
        await Run(238,Produce(2600149,2));
        Check.True(potion.Inputs.All(x=>Count(x.Template)==materials[x.Template]-2*x.Count)&&Count(potion.Product)==2*potion.Count&&State().Experience>=0);
        await Refuse(238,Produce(2600149,999));
        await Refuse(238,Produce(10015129,1));

        // 放弃后重新选择；同一路线再次学习不受旧完成记录影响。
        long gold=Assets().Gold;
        await Run(239,[]);
        Check.True(State() is {Job:0,Abandoned:1}&&Assets().Gold==gold-1000&&frames.Any(f=>f.Opcode==19)
            &&LocalSkillsModule.ExpertPages(Me()).First.All(x=>!LocalExpertJobRules.IsSkill(x.Id)));
        await Learn(2);
        await Run(239,[]);
        Check.True(State().Abandoned==2);

        // 附魔师：普通卡片附到武器，机器耐久与材料同时扣除。
        await Learn(1);
        Check.True(State() is {Grade:1,Endurance:300});
        // C238 制作宝珠：第三个 U16 是选中的卡片槽，不消耗附魔机耐久；成品按背包页优先落格，回包固定 32B。
        ushort produceCard=Slot(card);
        int beadsBefore=(int)Count(enchanter.CardBeads[card]);
        await Run(238,new PacketWriter().U32(10015129).U16(1).U16(produceCard).Bytes());
        var produceAck=frames.Single(f=>f.Class==1);
        Check.True(Count(card)==5&&Count(2610039)==3&&Count(enchanter.CardBeads[card])==beadsBefore+1&&State().Endurance==300&&State().Experience>0);
        Check.True(produceAck.Opcode==238&&produceAck.Body.Length==32&&produceAck.Body[18]==0,"C238 ACK "+produceAck.Body.Length);
        ushort target=Slot(sword);
        long cards=Count(card),powder=Count(3227);
        await Run(593,new PacketWriter().U16(Me().Id).U32(10015129).U8(2).U8(0).U16(target).U8(0).U16(Slot(card)).Bytes());
        var enchanted=LocalItemRules.All(Assets()).Single(x=>x.Location==0&&x.Slot==target);
        Check.True(enchanted.Attributes.Enchantment==card&&Count(card)==cards-1&&Count(3227)==powder-5&&State().Endurance==299);
        // 同一栈取两张普通卡升级，先直接附魔，再制成同级宝珠。
        async Task Ranked(ushort destination)
        {
            ushort source=Slot(card);
            var effect=await session.SubmitAsync(new LocalMonsterCardCommand(++seq,source,[source]));
            Check.True(effect.Outcome is LocalMonsterCardOutcome {Plan:{Success:true,Stage:1}},effect.Outcome?.ToString()??"No card result");
            var picked=Assets().Items.Single(x=>x.Template.TemplateId==card&&x.Attributes.EnchantUpgradeCount==1);
            await Run(593,new PacketWriter().U16(Me().Id).U32(10015129).U8(2).U8(0).U16(destination).U8(0).U16(picked.Slot).Bytes());
        }
        await Ranked(target);
        var ranked=LocalItemRules.All(Assets()).Single(x=>x.Location==0&&x.Slot==target);
        Check.True(ranked.Attributes.Enchantment==card&&ranked.Attributes.EnchantUpgradeCount==1&&ranked.Raw119[18]==1);
        await Ranked(Slot(2610039));
        var product=Assets().Items.Single(x=>x.Template.TemplateId==enchanter.CardBeads[card]&&x.Attributes.EnchantUpgradeCount==1);
        Check.True(product.Attributes.EnchantUpgradeCount==1&&product.Raw119[18]==1&&Count(card)==0&&Count(2610039)==0);
        await Refuse(236,[]);
        await Run(603,[]);
        Check.Equal(300,State().Endurance);
        await Refuse(603,[]);
        await Refuse(240,[]);
        await Run(239,[]);

        // 分解师：自己的机器计入实践，升级需要副职业等级。
        await Learn(3);
        await Refuse(240,[]);
        ushort spare=LocalItemRules.All(Assets()).First(x=>x.Location==0&&x.Template.TemplateId==sword&&x.Slot!=target).Slot;
        await Run(235,new PacketWriter().U16(Me().Id).U8(0).U8(1).U16(spare).Bytes());
        Check.True(LocalItemRules.All(Assets()).All(x=>x.Location!=0||x.Slot!=spare)&&State().Endurance==299);
        // 外网实报：分解师用自己的分解机分解史诗只出无色。史诗必出史诗灵魂，与 NPC 分解一致。
        long cubes=Count(3037),souls=Count(10158124),lights=Count(490023249);
        var batch=LocalItemRules.All(Assets()).Where(x=>x.Location==0&&x.Template.TemplateId is epic or mythic).ToArray();
        Check.True(batch.Length==9&&batch.Any(x=>x.Attributes is {Reinforcement:12,AmplificationValue:126}));
        var request=new PacketWriter().U16(Me().Id).U8(0).U8(9);
        foreach(var row in batch)request.U16(row.Slot);
        await Run(235,request.Bytes());
        Check.True(Count(3037)>cubes&&Count(10158124)>=souls+8&&Count(490023249)>lights&&State().Endurance==290);
        Check.True(!LocalItemRules.All(Assets()).Any(x=>batch.Any(gear=>gear.InstanceId==x.InstanceId)));
        Check.Equal("Ordinary",(await Send(26,new PacketWriter().U8(0).U16(ushort.MaxValue).U32(0).U8(1).U16(target).Bytes())).Outcome);

        // 重新打开存档后副职业仍在，外部改动通过监视表并入。
        var expected=State();
        Sql("UPDATE native_character_doc SET payload=json_set(payload,'$.Experience',500,'$.Custom',7) WHERE domain='subjob'");
        var reopened=SqliteStateStore.OpenPlayers(path,Program.Root);
        await reopened.InitializeLocalEntryAsync(default);
        using var relogin=await reopened.PrepareLoginAsync(Guid.NewGuid(),default);
        var loaded=relogin.Proposed.Characters.Single().Gameplay.ExpertJob!;
        Check.True(loaded.Job==3&&loaded.Experience==500&&loaded.Endurance==expected.Endurance&&loaded.Abandoned==3,"Reopened "+loaded);
        var view=LocalEntryModule.View(relogin.Proposed.Characters.Single());
        Check.True(view is {ExpertJob:3,ExpertJobExperience:500});
    }

    private static async Task Stalls()
    {
        using var resources=Pvf();
        var items=new LocalPvfItemTemplates(resources);var catalog=items.ExpertJobs;
        var craft=new LocalEquipmentCraftCatalog(resources);craft.Prepare([]);
        var quests=new LocalQuestCatalog(resources);
        LocalItemTemplate Template(uint id){items.PrepareGm(id);return items.GetGm(id)??throw new InvalidOperationException("Missing template "+id);}
        const uint sword=401040091;
        craft.PrepareUse(sword,catalog.Table(1).CardBeads.First().Value);
        string type=craft.FindEquipment(sword)!.EquipmentType;
        uint card=catalog.Table(1).CardBeads.Where(x=>catalog.CardRarity(x.Key)==0).First(x=>
        {
            try{craft.PrepareUse(sword,x.Value);return craft.FindEnchant(x.Value) is {} bead&&bead.CardTemplateId==x.Key&&bead.EquipmentTypes.Contains(type,StringComparer.OrdinalIgnoreCase);}
            catch(InvalidDataException){return false;}
        }).Key;
        string root=Path.Combine(Program.Work,"stall-"+Guid.NewGuid().ToString("N")),path=Path.Combine(root,"players.sqlite3");
        var store=SqliteStateStore.OpenPlayers(path,root);
        await store.InitializeLocalEntryAsync(default);
        await LocalTradeTests.Seed(store,"stallone",false);await LocalTradeTests.Seed(store,"stalltwo",false);
        GameSession Open(string name)=>new(8,new Bootstrap(new LocalTradeExecutor(store,new LocalExpertJobExecutor(store,catalog,craft,Template,(_,_)=>{},
            new LocalAssetsExecutor(store,new LocalEntryExecutor(store,new LocalEntryTests.SyntheticTemplates())))))){Account=name};
        await using var one=Open("stallone");await using var two=Open("stalltwo");
        LocalCharacter Who(GameSession s)=>s.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        LocalAssetsSnapshot Bag(GameSession s)=>s.Snapshot.Get<LocalAssetsSnapshot>()!;
        LocalExpertJobState Job(GameSession s)=>LocalExpertJobRules.State(Who(s).Gameplay);
        async Task Give(GameSession session,byte job)
        {
            await LocalTradeTests.Login(session);
            using var scope=LocalAccountContext.Use(session.Account);
            var account=session.Snapshot.Get<LocalAccountSnapshot>()!;var before=Bag(session);
            var grants=Enumerable.Range(1,3).Select(i=>LocalGiftBoxRules.Grant(Template(sword),1,DateTimeOffset.UtcNow,(uint)(1000+i)))
                .Concat(catalog.Formula(10015129)!.Inputs.Select(x=>new LocalAssetGrant(Template(x.Template),50,new(0,0)))).Append(new(Template(card),2,new(0,0))).ToImmutableArray();
            var stats=new[]{"hp_max","mp_max","strength","vitality","intelligence","spirit","fire_resistance","water_resistance","dark_resistance",
                "light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"}
                .ToImmutableDictionary(k=>k,k=>k=="inventory_limit"?10000L:100L);
            var character=account.Selected! with {Level=100,Stats=new(stats)};
            character=character with {Gameplay=character.Gameplay with {ExpertJob=LocalExpertJobState.Empty with {Job=job,Grade=1,Endurance=3}}};
            using var save=await store.PrepareGameplayChangeAsync(account,before,character,LocalAssetMutations.PlanChange(account,before,[],grants,new(Gold:9000)),default);
            save.Commit();
            await session.SubmitAsync(new Seed(save.ProposedAccount,save.ProposedAssets));
        }
        await Give(one,3);await Give(two,1);
        ushort a=Who(one).Id,b=Who(two).Id;
        await using var world=new LocalPartyWorld(new LocalPartyOptions{EnableUdp=false},new ServerOptions(),Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
            LocalChannelCatalog.Read(Path.Combine(Program.Root,"Data","channel_info.etc"),publishAll:true))
            {ExpertServices=new(new(catalog,craft,Template,(_,_)=>{}),store)};
        var routes=LocalExpertJobModule.Routes([],catalog,quests,world).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        var frames=new List<(GameSession Target,WirePacket Packet)>();
        RouteContext Context(GameSession target)=>new(target,(raw,_)=>
        {
            frames.Add((target,PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient)));return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask){ChannelId=34};
        async Task Enter(GameSession session,byte area)
        {
            var c=Who(session);
            var view=new LocalCharacterView(c.Id,c.Name,c.Job,c.Level,0,1,new byte[92],true,38,area,450,234,5,3){Channel=34};
            await world.EnterTownAsync(session,view,LocalEntryPackets.Mode0(view),default);
        }
        foreach(var s in new[]{one,two})
        {
            await world.RegisterAsync(s,Context(s).SendAsync,null,34,s.Account,Who(s).Id,default,Context(s));
            await Enter(s,0);
        }
        ushort sequence=0;
        async Task<string> Send(GameSession who,ushort op,byte[] body,IFrameHandler? handler=null)
        {
            frames.Clear();
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,++sequence,body),TransportKind.Game,PacketDirection.ClientToServer);
            if(BodyProbes.For(op) is {} probe)Check.True(probe.Accepts(packet));
            var result=await (handler??routes[op]).HandleAsync(packet,Context(who),default);
            return result.Outcome+" "+result.Detail;
        }
        bool Got(GameSession who,byte cls,ushort op,byte[]? body=null)=>frames.Any(f=>f.Target==who&&f.Packet.Class==cls&&f.Packet.Opcode==op
            &&(body is null||f.Packet.Body.AsSpan().StartsWith(body)));
        byte[] Stall(byte kind,uint fee)=>new PacketWriter().U8(kind).U32(1).U8(1).U32(fee).U16(450).U16(234).U16(0).Bytes();
        byte[] Break(ushort owner,params ushort[] slots)
        {
            var w=new PacketWriter().U16(owner).U8(0).U8((byte)slots.Length);foreach(ushort s in slots)w.U16(s);return w.Bytes();
        }
        byte[] Target(ushort id)=>new PacketWriter().U16(id).Bytes();
        ushort[] Swords(GameSession s)=>LocalItemRules.All(Bag(s)).Where(x=>x.Location==0&&x.Template.TemplateId==sword).Select(x=>x.Slot).ToArray();
        async Task Stored(params GameSession[] sessions)
        {
            foreach(var s in sessions)
            {
                using var scope=LocalAccountContext.Use(s.Account);
                Check.True(LocalItemRules.SameAssets(Bag(s),await store.ReadAssetsAsync(s.Snapshot.Get<LocalAccountSnapshot>()!,default)),"Stale "+s.Account);
            }
        }
        // 任何拒绝都要回包，否则客户端界面会一直锁住。
        var offline=LocalExpertJobModule.Routes([],catalog,quests).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        await Send(one,590,Stall(0,500),offline[590]);Check.True(Got(one,1,590,[0,7]));
        await Send(one,590,Stall(3,500));Check.True(Got(one,1,590,[0,7]));
        await Send(one,590,Stall(0,10001));Check.True(Got(one,1,590,[0,7])&&!Got(two,0,525));
        await Send(two,591,Target(a));Check.True(Got(two,1,591,[0,18]));

        string opened=await Send(one,590,Stall(0,500));
        Check.True(Got(one,1,590,[1])&&Got(one,0,525)&&Got(two,0,525,[0,(byte)a,(byte)(a>>8)]),opened);
        await Send(one,590,Stall(0,500));Check.True(Got(one,1,590,[0,7]));
        frames.Clear();await Enter(two,1);await Enter(two,0);Check.True(Got(two,0,525),"Arriving player must see the stall");
        // 没有先访问摊位不能使用。
        long paid=Bag(two).Gold;
        await Send(two,235,Break(a,Swords(two)[0]));Check.True(Got(two,1,235,[0])&&Bag(two).Gold==paid);
        await Send(two,591,Target(a));Check.True(Got(two,1,591,[1,0,1,0xF4,1,0,0,3,0,0,0]));
        long earned=Bag(one).Gold;var used=Swords(two)[..2];
        // 走路后背包快照落后于角色修订号，摊位结算仍要成功。
        await one.SubmitAsync(new LocalPositionCommand(451,234,5));await two.SubmitAsync(new LocalPositionCommand(452,234,5));
        string served=await Send(two,235,Break(a,used));
        Check.True(Got(two,1,235,[1])&&Got(two,0,13)&&Got(one,0,13)&&Got(one,0,205)&&Got(one,0,2),served);
        Check.True(Bag(two).Gold==paid-1000&&Bag(one).Gold==earned+1000&&Job(one).Endurance==1&&Job(two)==LocalExpertJobState.Empty with {Job=1,Grade=1,Endurance=3});
        Check.Equal(1,Swords(two).Length);await Stored(one,two);
        // 剩余耐久不够整批时不收费；耐久用完自动收摊。
        await Send(two,235,Break(a,Swords(two)[0],9));Check.True(Got(two,1,235,[0])&&Bag(two).Gold==paid-1000);
        await Send(one,235,Break(a,Swords(one)[0]));
        Check.True(Job(one).Endurance==0&&Got(one,0,526)&&Got(two,0,526,Target(a)));
        await Send(two,591,Target(a));Check.True(Got(two,1,591,[0,18]));

        // 附魔摊：卡片和材料由客人出，成败与费用同时落库。
        await Send(two,590,Stall(3,700));Check.True(Got(two,1,590,[1])&&Got(one,0,525,[3]));
        await Send(one,591,Target(b));Check.True(Got(one,1,591,new PacketWriter().U8(1).U8(3).U16(b).U32(3).Bytes()));
        earned=Bag(two).Gold;paid=Bag(one).Gold;ushort gear=Swords(one)[0];
        ushort cardSlot=LocalItemRules.All(Bag(one)).Single(x=>x.Location==0&&x.Template.TemplateId==card).Slot;
        served=await Send(one,593,new PacketWriter().U16(b).U32(10015129).U8(2).U8(0).U16(gear).U8(0).U16(cardSlot).Bytes());
        Check.True(Got(one,1,593,[1,1])&&Got(two,0,205),served);
        Check.True(Bag(one).Gold==paid-700&&Bag(two).Gold==earned+700&&Job(two).Endurance==2
            &&LocalItemRules.All(Bag(one)).Single(x=>x.Location==0&&x.Slot==gear).Attributes.Enchantment==card);
        await Stored(one,two);
        await Send(two,592,[]);Check.True(Got(one,0,526,Target(b))&&Got(two,0,526));
        // 换区自动收摊。
        await Send(two,590,Stall(3,700));frames.Clear();await Enter(two,1);
        Check.True(Got(two,0,526));
        await Send(one,591,Target(b));Check.True(Got(one,1,591,[0,18]));
    }
}
