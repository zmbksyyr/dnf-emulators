using System.Buffers.Binary;
using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class ExpertJobTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Expert job requests and native replies keep their field layouts",Packets);
        yield return ("Expert job tables, recipes, tools and route quests load from the matched PVF",Catalog);
        yield return ("Expert job learning, crafting, machines, enchanting and giving up persist and reopen",Flow);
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
        Check.Bytes([0,1,1,9,0,0,0,0,3,0,0,0,44,1,0,0],LocalExpertJobPackets.Details(new(0,1,[9],3,300)));
        Check.Bytes([0,2,1,9,0,0,0],LocalExpertJobPackets.Details(new(0,2,[9],3,300)));
        Check.Bytes([0,3,3,0,0,0,44,1,0,0],LocalExpertJobPackets.Details(new(0,3,[9],3,300)));
        Check.Equal(19,LocalExpertJobPackets.Enchanted(true,5,299).Length);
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
        Check.True(catalog.Table(3).Disassembly.Count>10&&catalog.Table(3).RepairKit is {Level:80,Item:2610045,Count:1});
        // 附加产物按组号取：传说用第 7 组（无尽的永恒/金色小晶块），不是第 6 组。
        var machine=catalog.Table(3);
        Check.True(machine.Disassembly.Where(x=>x.Key.Rarity==6).All(x=>x.Value is {BonusGroup:7,BigWinGroup:6}));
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
            try{craft.PrepareUse(sword,x.Value);return craft.FindEnchant(x.Value) is {} bead&&bead.CardTemplateId==x.Key&&bead.EquipmentTypes.Contains(type,StringComparer.OrdinalIgnoreCase);}
            catch(InvalidDataException){return false;}
        }).Key;
        var potion=catalog.Formula(2600149)!;
        var supplies=new Dictionary<uint,uint>{[3037]=500,[3227]=100,[3166]=300,[card]=3};
        foreach(var input in potion.Inputs)supplies[input.Template]=Math.Max(200,supplies.GetValueOrDefault(input.Template));

        var old=await LocalGmGameTests.New("expert",weight:1000000);
        var path=Path.Combine(Program.Work,"expert-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,old.Path,null,default);
        var store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!);
        await store.InitializeLocalEntryAsync(default);
        ICommandExecutor executor=new LocalQuestsExecutor(store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),Template,new FoundationExecutor());
        executor=new LocalExpertJobExecutor(store,catalog,craft,Template,(_,_)=>{},executor);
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
        ushort target=Slot(sword);
        long cards=Count(card),powder=Count(3227);
        await Run(593,new PacketWriter().U16(1).U32(10015129).U8(2).U8(0).U16(target).U8(0).U16(Slot(card)).Bytes());
        var enchanted=LocalItemRules.All(Assets()).Single(x=>x.Location==0&&x.Slot==target);
        Check.True(enchanted.Attributes.Enchantment==card&&Count(card)==cards-1&&Count(3227)==powder-5&&State().Endurance==299);
        await Run(236,[]);
        Check.Equal(300,State().Endurance);
        await Refuse(236,[]);
        await Refuse(240,[]);
        await Run(239,[]);

        // 分解师：自己的机器计入实践，升级需要副职业等级。
        await Learn(3);
        await Refuse(240,[]);
        ushort spare=LocalItemRules.All(Assets()).First(x=>x.Location==0&&x.Template.TemplateId==sword&&x.Slot!=target).Slot;
        await Run(235,new PacketWriter().U16(1).U8(0).U8(1).U16(spare).Bytes());
        Check.True(LocalItemRules.All(Assets()).All(x=>x.Location!=0||x.Slot!=spare)&&State().Endurance==299);
        // 外网实报：分解师用自己的分解机分解史诗只出无色。史诗必出史诗灵魂，与 NPC 分解一致。
        long cubes=Count(3037),souls=Count(10158124),lights=Count(490023249);
        var batch=LocalItemRules.All(Assets()).Where(x=>x.Location==0&&x.Template.TemplateId is epic or mythic).ToArray();
        Check.True(batch.Length==9&&batch.Any(x=>x.Attributes is {Reinforcement:12,AmplificationValue:126}));
        var request=new PacketWriter().U16(1).U8(0).U8(9);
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
}
