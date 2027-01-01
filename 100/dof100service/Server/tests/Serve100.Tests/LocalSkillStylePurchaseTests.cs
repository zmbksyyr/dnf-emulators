using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

// Isolated synthetic balances prove the user-confirmed equal-budget contract;
// actual PVF verifies the service identity, not the synthetic point values.
internal static class LocalSkillStylePurchaseTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("SkillStyle821 purchase preserves first page and grants equal independent SP TP budgets",GrantBudget);
        yield return("SkillStyle821 full consumable bag purchase grants service without item and refuses invalid cart",FullBag);
        yield return("SkillStyle821 mixed purchase rollback forged plan replay owner reconnect and switch",()=>Storage(false));
        yield return("SkillStyle821 and premium mixed cart keep both entitlements atomic through rollback replay and reconnect",()=>Storage(true));
        yield return("SkillStyle821 Host purchase unlock Mode0 and N19 then duplicate C64 error20 retains live switching",HostPurchase);
    }
    internal static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual100 skill style100494 service and all job advancement free baselines preserve equal budgets",Actual);
        yield return("Actual100 skill style100494 native players purchase charges 5800 persists switch and rejects duplicate",NativePurchase);
    }
    private sealed class Skills:ILocalSkillCatalog
    {
        public LocalSkillDefinition? Get(byte job,ushort id)=>job==0&&id is 10 or 20 or 30 or 40
            ?new LocalSkillDefinition(id,true,1,0,[10],[],[],[],[],id==10?[10,20,30]:id==30?[0]:[50],[],id==10?(byte)1:(byte)0,"SYNTHETIC-STYLE",id!=30)
                {TpCosts=id==30?[2,3]:[],QuestDiscount=id==20?new(400,[5,10]):null}:null;
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[new(10,1,0)];
        public bool SupportsBranch(byte job,byte grow)=>job==0&&grow is 1 or 2;
        public ImmutableArray<LocalSkillRequirement> AdvancementGrants(byte job,byte level,byte growType)=>growType==0?[]:[new(40,1)];
    }
    private sealed class Items:ILocalItemTemplates
    {public LocalItemTemplate? Get(uint id)=>id==700010?new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,ushort.MaxValue,new string('A',64)):null;}
    private sealed class Shop:ILocalCommerceCatalog
    {
        public LocalCashOffer ResolveCash(LocalCharacter c,uint id)=>id switch
        {100494=>new(100494,821,1,5800){SkillStyle=new(LocalSkillStyles.SourceHash)},77=>new(77,700010,3,7),
            LocalPremiumRules.Commodity=>new(LocalPremiumRules.Commodity,LocalPremiumRules.TemplateId,1,0)
                {Gold=LocalPremiumRules.Gold,Premium=new(22,LocalPremiumRules.Duration,LocalPremiumRules.SourceHash)},
            _=>throw new InvalidDataException("Unknown style product")};
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint n,uint s,uint t)=>throw new InvalidDataException();
        public uint SalePrice(uint id)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint id,Random? random=null)=>throw new InvalidDataException();
        public void RequireNpc(LocalCharacter c,uint n)=>throw new InvalidDataException();
    }
    private sealed class Avatars:ILocalCashAvatarCatalog
    {public LocalCashAvatarOffer Resolve(LocalCharacter c,uint commodity,byte flag,byte ability,byte model)
        =>commodity==80&&flag==0&&ability==1&&model==3?new(80,new(701080,LocalSpecialItemKind.Avatar,0,1,1,ushort.MaxValue,new string('C',64)),0,1,3,13):throw new InvalidDataException();}
    private static LocalGameplayProfile Profile()=>new([new(10,3,9),new(20,2,1),new(30,2,2)],
        new(0,17,11,0,156,156,0,100,80),LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(400,1)},true);
    private static LocalCharacter Character()=>new(1,0,"style",0,22,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,""){Gameplay=Profile()};
    private static Task GrantBudget()
    {
        var skills=new Skills();var character=Character();
        var locks=Enumerable.Range(0,512).Select(i=>(byte)(i%2)).ToImmutableArray();
        var original=LocalGameplayRulesTests.CopyDuel(character.Gameplay with {CommandLocks=locks});
        character=character with {Gameplay=original};
        var granted=LocalSkillStyles.Grant(character,skills);
        Check.True(granted.Skills.SequenceEqual(original.Skills));Check.Equal(original.Progression,granted.Progression);
        Check.Equal(original.DuelSkills,granted.DuelSkills);Check.Bytes(locks.ToArray(),granted.CommandLocks!.Value.ToArray());
        Check.Equal((byte)0,granted.SkillStyles!.Active);Check.True(granted.SkillStyles.Other.CommandLocks is null);
        // Saved17 plus paid ranks of10 (20+30), discounted20 (45+40).
        // Saved11 TP plus paid ranks of30 (2+3). Do not count free rank10.
        Check.Equal((ushort)152,granted.SkillStyles.Other.Sp);Check.Equal((ushort)16,granted.SkillStyles.Other.Tp);
        Check.True(granted.SkillStyles.Other.Skills.SequenceEqual(new LocalLearnedSkill[]{new(10,1,0)}));
        var page1=LocalSkillStyles.Switch(granted,0);
        var learned=LocalSkillsRules.Train(0,22,page1,new(1,0,[new(20,1,false),new(30,1,false)]),skills);
        var changed=page1 with {Skills=learned.Skills,Progression=page1.Progression with {Sp=learned.Sp,Tp=learned.Tp}};
        Check.Equal((ushort)107,changed.Progression.Sp);Check.Equal((ushort)14,changed.Progression.Tp);
        var restored=LocalSkillStyles.Switch(changed,1);
        Check.True(restored.Skills.SequenceEqual(original.Skills));Check.Equal(original.Progression,restored.Progression);
        Check.Equal((ushort)107,restored.SkillStyles!.Other.Sp);Check.Equal((ushort)14,restored.SkillStyles.Other.Tp);
        Check.True(restored.SkillStyles.Other.Skills.Any(s=>s.Id==20&&s.Level==1));
        Check.Equal(original.DuelSkills,restored.DuelSkills);Check.Bytes(locks.ToArray(),restored.CommandLocks!.Value.ToArray());
        Check.Throws<LocalSkillRuleException>(()=>LocalSkillStyles.Grant(character with {Gameplay=granted},skills));
        Check.Throws<LocalSkillRuleException>(()=>LocalSkillStyles.Grant(character with {Gameplay=original with {Skills=original.Skills.Add(new(999,1,3))}},skills));
        Check.Throws<InvalidDataException>(()=>LocalSkillStyles.ValidateTransition(original,granted));
        var advanced=character with {Gameplay=original with {Progression=original.Progression with {GrowType=1}}};
        Check.True(LocalSkillStyles.Grant(advanced,skills).SkillStyles!.Other.Skills.Any(s=>s.Id==40&&s.Level==1));
        return Task.CompletedTask;
    }
    private static async Task FullBag()
    {
        var f=await QuestCinematicTests.Fixture.Create("skill-style-full-bag");await f.Save(f.Account.Selected! with {Gameplay=Profile()});
        var items=new Items();var shop=new Shop();var skills=new Skills();var template=items.Get(700010)!;
        var full=f.Assets with {Cera=10000,Items=Enumerable.Range(65,56).Concat(Enumerable.Range(3,6)).Select(slot=>
            new LocalItemAsset(Guid.NewGuid(),template,100,0,(ushort)slot,new(0,0),new byte[119].ToImmutableArray(),[])).ToImmutableArray()};
        var funded=f.Account with {Cera=10000};
        var now=DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        ImmutableArray<LocalCashBuySelection> lines=[new(100494,0,255,255)];
        var plan=LocalCashCartRules.Plan(funded,full,lines,now,shop,items,null,skills:skills);
        Check.Equal(4200L,plan.Assets.Cera);Check.True(plan.Assets.Items.SequenceEqual(full.Items));
        Check.True(plan.Assets.Items.All(row=>row.Template.TemplateId!=821));Check.True(plan.Character.Gameplay.SkillStyles is not null);
        Check.Throws<LocalSkillRuleException>(()=>LocalCashCartRules.Plan(funded,full,[lines[0],lines[0]],now,shop,items,null,skills:skills));
        Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(funded,full,lines,now,shop,items,null));
        Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(funded with {Cera=5799},full with {Cera=5799},lines,now,shop,items,null,skills:skills));
        Check.Throws<InvalidDataException>(()=>LocalSkillStyles.RequireOffer(shop.ResolveCash(f.Account.Selected!,100494) with {Premium=new(22,604800,LocalSkillStyles.SourceHash)}));
        Check.True(f.Account.Selected!.Gameplay.SkillStyles is null);Check.Equal(10000L,full.Cera);
    }
    private static async Task Storage(bool withPremium)
    {
        var f=await QuestCinematicTests.Fixture.Create("skill-style");var skills=new Skills();var shop=new Shop();var items=new Items();var avatars=new Avatars();
        await f.Save(f.Account.Selected! with {Gameplay=Profile()});
        using(var wallet=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,
            LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Cera:20000-f.Assets.Cera,Gold:3_000_000-f.Assets.Gold)),default))
        {wallet.Commit();f.Account=wallet.ProposedAccount;f.Assets=wallet.ProposedAssets;}
        var lines=ImmutableArray.Create(new LocalCashBuySelection(100494,0,255,255),new LocalCashBuySelection(77,0,255,255),new LocalCashBuySelection(80,0,1,3));
        if(withPremium)lines=lines.Add(new(LocalPremiumRules.Commodity,0,255,255));
        var now=DateTimeOffset.UtcNow;var initial=f.Facts();var plan=LocalCashCartRules.Plan(f.Account,f.Assets,lines,now,shop,items,avatars,skills:skills);
        var proof=new LocalSkillStylePurchase(lines,now,plan.QualitySeeds);
        async Task Reject(LocalCharacter c,LocalAssetsSnapshot a)
        {bool refused=false;try{using var forged=await f.Store.PrepareSkillStyleCartAsync(f.Account,f.Assets,c,a,proof,shop,items,avatars,skills,default);}catch(InvalidDataException){refused=true;}Check.True(refused);Check.Equal(initial,f.Facts());}
        await Reject(plan.Character,plan.Assets with {Items=f.Assets.Items});
        if(withPremium)await Reject(plan.Character,plan.Assets with {Premium=f.Assets.Premium});
        await Reject(plan.Character with {Gameplay=plan.Character.Gameplay with {SkillStyles=plan.Character.Gameplay.SkillStyles! with {Other=new([],ushort.MaxValue,0)}}},plan.Assets);
        var executor=new LocalCommerceExecutor(f.Store,shop,items,new FoundationExecutor(),avatars,()=>now,skills:skills);
        var buy=new LocalCashBuyCommand(821,lines.Select(l=>l.Commodity).ToImmutableArray()){Selections=lines};
        async Task<LocalCommerceOutcome> Buy(LocalCommerceReplay? replay=null)
        {
            var context=f.Context();if(replay is not null)context=new(f.Account.OwnerGuid,context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalCommerceReplay),replay)});
            var effect=await executor.ExecuteAsync(buy,context,default);using var prepared=effect.Prepared;
            var outcome=(LocalCommerceOutcome)(prepared?.Commit()??prepared?.Success??effect).Outcome!;
            if(outcome.Apply){f.Account=outcome.Account;f.Assets=outcome.Assets!;}return outcome;
        }
        f.Sql("CREATE TRIGGER fail_style BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'style rollback'); END");
        try
        {Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Buy()).Result);Check.Equal(initial,f.Facts());Check.Equal(20000L,(await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Cera);}
        finally{f.Sql("DROP TRIGGER fail_style");}
        var result=await Buy();Check.Equal(LocalCommerceStatus.CashBought,result.Result);Check.True(result.RefreshSkillStyles);Check.Equal(withPremium,result.PremiumChanged);
        Check.Equal(14180L,f.Assets.Cera);Check.Equal(3_000_000L-(withPremium?LocalPremiumRules.Gold:0),f.Assets.Gold);Check.Equal(3u,f.Assets.Items.Single(r=>r.Template.TemplateId==700010).Count);
        Check.Equal(1,f.Account.Selected!.Gameplay.SpecialAssets.Items.Count(r=>r.Template.TemplateId==701080));Check.Equal((ushort)152,f.Account.Selected.Gameplay.SkillStyles!.Other.Sp);
        long revision=f.Assets.Revision;Check.Equal(LocalCommerceStatus.Replayed,(await Buy(result.Replay)).Result);Check.Equal(revision,f.Assets.Revision);
        Check.Equal(LocalCommerceStatus.Rejected,(await Buy()).Result);Check.Equal(revision,f.Assets.Revision);
        var oldAccount=f.Account;await f.Reconnect(Guid.NewGuid());
        Check.Equal(withPremium?now.ToUnixTimeSeconds()+LocalPremiumRules.Duration:0,f.Account.Premium.ConquerorExpiresAt);
        Check.Equal(f.Account.Premium,f.Assets.Premium);Check.Equal((ushort)152,f.Account.Selected!.Gameplay.SkillStyles!.Other.Sp);
        bool fenced=false;try{using var stale=await f.Store.PrepareSkillStyleCartAsync(oldAccount,f.Assets,plan.Character,plan.Assets,proof,shop,items,avatars,skills,default);}catch(Exception ex)when(ex is LocalEntryLeaseException or InvalidDataException or LocalSkillRuleException){fenced=true;}Check.True(fenced);
        var skillExecutor=new LocalSkillsExecutor(f.Store,skills,new LocalGameplayRulesTests.ProgressionCatalog(),new FoundationExecutor());
        async Task<LocalGameplayOutcome> Switch(byte current)
        {var effect=await skillExecutor.ExecuteAsync(new LocalSkillStyleSwitchCommand(current),f.Context(),default);using var p=effect.Prepared;var o=(LocalGameplayOutcome)(p?.Commit()??p?.Success??effect).Outcome!;if(o.Apply){f.Account=o.Account;f.Assets=o.Assets!;}return o;}
        Check.Equal(LocalGameplayStatus.SkillStyleSwitched,(await Switch(0)).Result);Check.Equal((byte)1,f.Account.Selected!.Gameplay.SkillStyles!.Active);
        Check.Equal(LocalGameplayStatus.Rejected,(await Switch(0)).Result);await f.Reconnect(Guid.NewGuid());Check.Equal((byte)1,f.Account.Selected!.Gameplay.SkillStyles!.Active);
        Check.Equal(LocalGameplayStatus.SkillStyleSwitched,(await Switch(1)).Result);Check.Equal((ushort)17,f.Account.Selected!.Gameplay.Progression.Sp);
    }
    private sealed record PurchaseBootstrap:SessionCommand;
    private sealed record PurchaseSnapshot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"SyntheticSkillPurchase";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,
        new LocalDisguiseState(Account.OwnerGuid,Account.Epoch,Account.Selected!.Id,new(44,65,0,1,LocalDisguiseRules.Book,0),
            Assets.Revision,Assets.AccountRevision,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),Account.Selected.Town,Account.Selected.Area,
            2,5002,DateTimeOffset.UtcNow.ToUnixTimeSeconds()+600)];}
    private sealed class PurchaseOwner(QuestCinematicTests.Fixture fixture):ICommandExecutor
    {
        private readonly LocalCommerceExecutor _executor=new(fixture.Store,new Shop(),new Items(),
            new LocalSkillsExecutor(fixture.Store,new Skills(),new LocalGameplayRulesTests.ProgressionCatalog(),new FoundationExecutor()),skills:new Skills());
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is PurchaseBootstrap?ValueTask.FromResult(new CommandEffect("SyntheticSkillPurchase",new PurchaseSnapshot(fixture.Account,fixture.Assets))):_executor.ExecuteAsync(command,context,token);
    }
    private static async Task HostPurchase()
    {
        var f=await QuestCinematicTests.Fixture.Create("skill-purchase-host");await f.Save(f.Account.Selected! with {Gameplay=Profile()});
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,
            LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Cera:10000-f.Assets.Cera)),default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await using var owner=new GameSession(8,new PurchaseOwner(f));await f.Reconnect(owner.Id);await owner.SubmitAsync(new PurchaseBootstrap());
        var frames=new List<WirePacket>();var context=new RouteContext(owner,(bytes,_)=>
            {frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask){NativeChannelInformation=true,ChannelId=19};
        var handlers=LocalCommerceModule.Routes().Concat(LocalSkillsModule.Routes([])).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        async Task Call(ushort opcode,ushort sequence,byte[] body)
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));frames.Clear();
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,sequence,body),TransportKind.Game,PacketDirection.ClientToServer);
            await handlers[opcode].HandleAsync(packet,context,deadline.Token);
        }
        await Call(64,50,CommerceTests.CashCartBody(100494));
        Check.Equal((ushort)64,frames[0].Opcode);Check.Equal((byte)1,frames[0].Body[0]);
        var notices=frames.Where(frame=>frame.Opcode==2).ToArray();Check.Equal(2,notices.Length);
        Check.Equal((byte)1,notices[0].Body[0]);Check.Equal((byte)0,notices[0].Body[144]);
        Check.Equal((byte)0,notices[1].Body[0]);Check.Equal((byte)0,notices[1].Body[^6]);
        // Purchase refresh must retain the CHANNELINFO identity and an already active disguise.
        foreach(var notice in notices){Check.Equal((byte)0,notice.Body[3]);Check.Equal((byte)19,notice.Body[4]);}
        Check.Equal(((byte)2,5002u),DisguiseTests.ReadSceneDisguise(notices[1].Body));
        int mode0=frames.FindIndex(frame=>frame.Opcode==2&&frame.Body[0]==0),tree=frames.FindIndex(frame=>frame.Opcode==19);
        Check.True(mode0>0&&tree>mode0);
        // Independent protobuf vector: A17/11 with10r3(slot9),20r2(slot1),30r2(slot2); B152/16 with10r1(slot0).
        Check.Bytes(Convert.FromHexString("2F0000000813121C0811100B1A060809100A18031A060801101418021A060802101E1802120D08980110101A060800100A1801"),frames[tree].Body);
        Check.Equal(4200L,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Cera);
        Check.True(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.SkillStyles is not null);
        string purchased=f.Facts();long revision=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision;
        await Call(64,51,CommerceTests.CashCartBody(100494));
        Check.Equal(2,frames.Count);
        var rejected=frames[0];Check.Equal((ushort)64,rejected.Opcode);
        Check.Bytes(Convert.FromHexString("00140000FFFFFFFF8E880100000000000000000000000000"),rejected.Body);
        Check.Equal(LocalServerNoticePackets.Opcode,frames[1].Opcode);
        Check.Bytes(LocalServerNoticePackets.SystemLine("该角色已永久开通第二套技能，无需重复购买。"),frames[1].Body);
        // 同样的错误 20 若来自其他商品，不能误称技能类型已开通。
        await Call(64,52,CommerceTests.CashCartBody(100495));
        Check.Equal((ushort)64,frames.Single().Opcode);
        Check.Equal(purchased,f.Facts());Check.Equal(revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
        Check.Equal(4200L,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Cera);Check.True(owner.Snapshot.Active);
        await Call(260,53,[0,0,0,0,0]);
        Check.Equal((ushort)19,frames[0].Opcode);Check.Equal((ushort)260,frames[1].Opcode);Check.Bytes([1,1],frames[1].Body);
        Check.Equal((byte)1,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.SkillStyles!.Active);
        Check.Equal(4200L,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Cera);Check.True(owner.Snapshot.Active);
    }
    private static async Task NativePurchase()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(resources);bool previous=ResourcePins.Strict;
        try
        {
            ResourcePins.Strict=!string.Equals(config.Settings["Resources:StrictContentPins"],"false",StringComparison.OrdinalIgnoreCase);
            catalog.Prepare();
        }
        finally{ResourcePins.Strict=previous;}
        var items=new LocalPvfItemTemplates(resources);var skills=new LocalSkillCatalog(resources);skills.Prepare([0]);
        var f=await LocalGmGameTests.New("native-style");var initial=f.Account.Selected!;
        var baseline=skills.Initial(initial.Job);
        // Leave enough to buy twice: a funds failure must not mask a missing duplicate check.
        await f.Save(initial with {Gameplay=initial.Gameplay with {Skills=baseline}},
            LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Cera:20000-f.Assets.Cera)));
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        string path=Path.Combine(Program.Work,"style-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,f.Path,null,default);
        async Task Login()
        {
            f.Store=SqliteStateStore.OpenPlayers(path,Program.Root);
            await f.Store.InitializeLocalEntryAsync(default);
            using(var login=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default))
            {login.Commit();f.Account=login.Proposed;}
            using(var select=await f.Store.PrepareSaveAsync(f.Account,f.Account with
                {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single()},false,default))
            {select.Commit();f.Account=select.Proposed;}
            f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        }
        void Wallet(long expected)
        {
            Check.Equal(expected,f.Assets.Cera);
            using var db=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                {DataSource=path,Mode=Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly,Pooling=false}.ToString());
            db.Open();using var query=db.CreateCommand();query.CommandText="SELECT cash FROM native_cash_wallet";
            Check.Equal(expected,(long)query.ExecuteScalar()!);
        }
        async Task<LocalCommerceOutcome> Buy(ushort seq)
        {
            var executor=new LocalCommerceExecutor(f.Store,catalog,items,new FoundationExecutor(),skills:skills);
            var command=new LocalCashBuyCommand(seq,[100494]){Selections=[new(100494,0,255,255)]};
            return (LocalCommerceOutcome)f.Apply(await executor.ExecuteAsync(command,f.Context,default)).Outcome!;
        }
        await Login();Wallet(20000);Check.True(f.Account.Selected!.Gameplay.SkillStyles is null);
        LocalSkillStyles.RequireOffer(catalog.ResolveCash(f.Account.Selected!,100494));
        var purchase=await Buy(1);Check.True(purchase.Result==LocalCommerceStatus.CashBought&&purchase.RefreshSkillStyles,purchase.Reason??purchase.Status);
        Wallet(14200);Check.True(f.Assets.Items.All(row=>row.Template.TemplateId!=821));
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        await Login();Wallet(14200);
        Check.Equal((byte)0,f.Account.Selected!.Gameplay.SkillStyles!.Active);
        Check.True(f.Account.Selected.Gameplay.Skills.SequenceEqual(baseline));
        var switching=new LocalSkillsExecutor(f.Store,skills,new LocalGameplayRulesTests.ProgressionCatalog(),new FoundationExecutor());
        ushort id=baseline.First().Id;
        async Task Toggle(bool? value)
        {
            var switches=ImmutableDictionary<ushort,bool>.Empty;
            if(value.HasValue)switches=switches.Add(id,value.Value);
            var result=(LocalGameplayOutcome)f.Apply(await switching.ExecuteAsync(new LocalSkillSwitchSaveCommand(switches),f.Context,default)).Outcome!;
            Check.Equal(LocalGameplayStatus.SkillSwitchesSaved,result.Result);
        }
        async Task CheckNativeSwitches(bool? active,bool? other)
        {
            await using var db=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                {DataSource=path,Mode=Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly,Pooling=false}.ToString());
            await db.OpenAsync();using var query=db.CreateCommand();
            query.CommandText="SELECT local_extra_json FROM s9a1_skill_points_v1 JOIN native_skills USING(character_id) WHERE skills_json=state_json";
            using var json=System.Text.Json.JsonDocument.Parse((string)(await query.ExecuteScalarAsync())!);
            bool? Read(string key)=>json.RootElement.GetProperty(key) is {ValueKind:System.Text.Json.JsonValueKind.Object} map
                ?map.GetProperty(id.ToString(System.Globalization.CultureInfo.InvariantCulture)).GetBoolean():null;
            Check.True(Read("SkillSwitches")==active&&Read("OtherSkillSwitches")==other);
        }
        await Toggle(true);await CheckNativeSwitches(true,null);
        var switched=(LocalGameplayOutcome)f.Apply(await switching.ExecuteAsync(new LocalSkillStyleSwitchCommand(0),f.Context,default)).Outcome!;
        Check.Equal(LocalGameplayStatus.SkillStyleSwitched,switched.Result);
        Check.Equal((byte)1,f.Account.Selected!.Gameplay.SkillStyles!.Active);
        await Toggle(false);await CheckNativeSwitches(false,true);
        var duplicate=await Buy(2);
        Check.Equal(LocalCommerceStatus.Rejected,duplicate.Result);Check.Equal((ushort)20,duplicate.Error);
        Check.Equal(LocalSkillStyles.AlreadyPurchasedReason,duplicate.Reason);Wallet(14200);
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        await Login();Wallet(14200);Check.Equal((byte)1,f.Account.Selected!.Gameplay.SkillStyles!.Active);
        Check.True(f.Account.Selected.Gameplay.SkillSwitches![id]==false&&f.Account.Selected.Gameplay.SkillStyles.Other.SkillSwitches![id]);
        await Toggle(null);await CheckNativeSwitches(null,true);
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        // 原生服切回第一页，技能快照改变后本服仍按页保留偏好。
        await using(var db=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            {DataSource=path,Mode=Microsoft.Data.Sqlite.SqliteOpenMode.ReadWrite,Pooling=false}.ToString()))
        {
            await db.OpenAsync();using var query=db.CreateCommand();
            query.CommandText="UPDATE native_skills SET state_json=json_set(state_json,'$.Style',0)";
            Check.Equal(1,await query.ExecuteNonQueryAsync());
        }
        await Login();Wallet(14200);Check.Equal((byte)0,f.Account.Selected!.Gameplay.SkillStyles!.Active);
        Check.True(f.Account.Selected.Gameplay.SkillSwitches![id]&&f.Account.Selected.Gameplay.SkillStyles.Other.SkillSwitches is null);
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        bool strict=!string.Equals(config.Settings["Resources:StrictContentPins"],"false",StringComparison.OrdinalIgnoreCase);
        var hash=resources.Probe("stackable/cash/skilltree_plusitem.stk").Sha256;
        Check.True(hash==LocalSkillStyles.SourceHash||!strict&&hash=="EAEC7BCBF1D0E5AD3FFC1F140770963A8B88E7616B26480FF9FB124D4089144B");
        var catalog=new LocalCommerceCatalog(resources);bool previous=ResourcePins.Strict;
        try{ResourcePins.Strict=strict;catalog.Prepare();}
        finally{ResourcePins.Strict=previous;}
        var offer=catalog.ResolveCash(Character(),100494);LocalSkillStyles.RequireOffer(offer);
        Check.True(!catalog.TemplateIds.Contains(821));Check.Equal(5800u,offer.Cera);Check.Equal(0u,offer.CharacterRestriction);
        var skills=new LocalSkillCatalog(resources);skills.Prepare(Enumerable.Range(0,16).Select(i=>(byte)i));
        int checkedPages=0;
        for(byte job=0;job<16;job++)
        for(byte branch=0;branch<=5;branch++)
        {
            if(branch!=0&&!skills.SupportsBranch(job,branch))continue;
            for(byte stage=0;stage<=3;stage++)
            {
                byte grow=(byte)(branch+(stage<<4));
                var free=new LocalGameplayProfile(skills.Initial(job),new(0,1234,37,0,156,156,0,100,80),LocalQuestState.Empty,true);
                free=LocalSkillsRules.Advance(job,100,free,grow,skills);
                var character=Character() with {Job=job,Level=100,Gameplay=free};
                var granted=LocalSkillStyles.Grant(character,skills);
                Check.Equal((ushort)1234,granted.SkillStyles!.Other.Sp);Check.Equal((ushort)37,granted.SkillStyles.Other.Tp);
                Check.Equal(free.Progression,granted.Progression);Check.True(free.Skills.SequenceEqual(granted.Skills));
                Check.True(granted.SkillStyles.Other.Skills.Select(s=>(s.Id,s.Level)).OrderBy(s=>s.Id)
                    .SequenceEqual(free.Skills.Select(s=>(s.Id,s.Level)).OrderBy(s=>s.Id)));
                Check.True(granted.SkillStyles.Other.CommandLocks is null);checkedPages++;
            }
        }
        Check.True(checkedPages>=216);
        return Task.CompletedTask;
    }
}
