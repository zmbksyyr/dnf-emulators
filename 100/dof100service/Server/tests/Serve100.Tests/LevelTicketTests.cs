using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LevelTicketTests
{
    internal const uint Id=490006067;
    private static readonly string Hash=new('A',64);
    private const string Text="[name]\n`Synthetic level ticket`\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[account]`\n"
        +"[cool time]\n1000\n[stackable type]\n`[etc]` 1\n[maximum level]\n89\n[action type]\n`[level up ticket]`\n[/action type]\n"
        +"[usable game server type]\n-1\n[levelup range]\n1\n[stack limit]\n1000\n[impossible contents]\n`hardcore mode`\n[/impossible contents]\n";
    internal static LocalItemTemplate Template=>LocalPvfGiftItemTemplates.Parse(Id,false,Text,Hash);
    internal sealed class Catalog:ILocalLevelTicketCatalog,ILocalQuestTicketCatalog
    {
        public LocalLevelTicketDefinition Definition=LocalLevelTicketResources.Parse(Template,Text);
        public LocalLevelTicketDefinition? GetLevelTicket(uint id)=>id==Definition.Template.TemplateId?Definition:null;
        public ImmutableArray<LocalQuestTicketQuestDefinition> TicketQuests {get;init;}=[];
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Level ticket native410 independent3B request12B success3B failure and resource-driven identity",ResourcesAndWire);
        yield return("Level ticket SQLite Lv47 to48 source cooldown side quests replay reconnect and last unit",Lifecycle);
        yield return("Level ticket invalid source level scene expiry cancellation rollback and old owner preserve facts",Guards);
        yield return("Level ticket uncertain commit preserves exception retires owner and reconnects actual facts",UnknownCommit);
        yield return("Level ticket Host send failure cannot undo committed growth or repeat native consumption",SendFailure);
        yield return("Level ticket real TCP native410 delta then committed views replay and reconnect",CommerceIntegrationTests.LevelTicketTcp);
        yield return("Level ticket event category shop metadata and description-declared quest grades",EventCategoryAndGrades);
        yield return("Level ticket weighted ranges roll once, clear through previous level and retain new quests",Weighted);
        yield return("Level ticket fixed multi-level growth commits one debit and only declared quest gold",FixedLevels);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Level ticket actual PVF490006067 complete acquisition registration and frozen use attributes",ActualResource);
        yield return("One-day event level tickets from GM templates and saved inventory upgrade Lv1 to Lv2 once",EventTickets);
        yield return("PVF multi-level tickets match all four weighted resources and U32 delta at level 89",WeightedResources);
    }
    private static Task EventCategoryAndGrades()
    {
        // Ordinary event coupons (Lv10~19/10~29) carry an `event` display category
        // and shop metadata; neither is a use restriction.
        string Coupon(string explain,string extra="")=>Text.Replace("[name]","[explain]\n`"+explain+"`\n[name]")
            +"[item category]\n`event`\n[/item category]\n[need material]\n10004568 120\n[/need material]\n[price]\n100\n"+extra;
        ImmutableArray<string> Grades(string explain)=>LocalLevelTicketResources.Parse(Template,Coupon(explain)).QuestGrades;
        Check.True(Grades("角色可升Lv1， 并且自动完成上一Lv的外传任务。").SequenceEqual(["side"]));
        Check.True(Grades("角色可升Lv1， 并且自动完成上一Lv的主线任务。").SequenceEqual(["epic"]));
        Check.True(Grades("自动完成上一Lv的所有主线(包含前置)及普通任务。").SequenceEqual(["epic","normal"]));
        Check.True(Grades("使用后角色可升Lv1。").SequenceEqual(["side"]));
        Check.True(LocalLevelTicketResources.Parse(Template,Text).QuestGrades.SequenceEqual(["side"]));
        Check.True(LocalLevelTicketResources.Parse(Template,Coupon("x","[action usable place]\n`[village]` `[seria room]`\n[/action usable place]\n")).QuestGrades.SequenceEqual(["side"]));

        return Task.CompletedTask;
    }
    private static Task ResourcesAndWire()
    {
        var use=LocalLevelTicketPackets.Read(Convert.FromHexString("050000"));Check.Equal(new LocalLevelTicketRequest(5,0),use);
        Check.Bytes(Convert.FromHexString("010500000807000002000100"),LocalLevelTicketPackets.Accepted(use,1800,2,1));
        Check.Bytes([0,0,0],LocalLevelTicketPackets.Rejected());
        foreach(byte[] bad in new byte[][]{[],[5,0],[5,0,0,0]})Check.Throws<ProtocolException>(()=>LocalLevelTicketPackets.Read(bad));
        // IDs do not authorize use: a different ID with identical properties works.
        foreach(uint id in new uint[]{Id,12345678})
        {
            var template=LocalPvfGiftItemTemplates.Parse(id,false,Text,Hash);var def=LocalLevelTicketResources.Parse(template,Text);
            Check.Equal(id,def.Template.TemplateId);Check.Equal((byte)89,def.MaximumLevel);Check.Equal(1000u,def.CooldownMilliseconds);
            var catalog=new LocalLevelTicketResources();catalog.Prepare(template,Text);Check.True(catalog.GetLevelTicket(id) is not null);
        }
        string altered=Text.Replace("89","49",StringComparison.Ordinal).Replace("1000\n[stackable","3000\n[stackable",StringComparison.Ordinal);
        var changed=LocalLevelTicketResources.Parse(LocalPvfGiftItemTemplates.Parse(9999,false,altered,Hash),altered);
        Check.Equal((byte)49,changed.MaximumLevel);Check.Equal(3000u,changed.CooldownMilliseconds);

        const string restrictions="[impossible contents]\n`gift` `hardcore mode`\n[/impossible contents]\n";
        Check.Equal((byte)89,LocalLevelTicketResources.Parse(Template,Text+restrictions).MaximumLevel);

        return Task.CompletedTask;
    }
    private static LocalQuestTicketQuestDefinition Quest(ushort id,byte level,string grade="side")
        =>new(id,Hash,level,100,-1,-1,-1,grade,0,[],[],[],[],[],[]){RewardType="item",GoldAward=500,Rewards=[new(3037,10)]};
    private sealed class Fixture
    {
        public required QuestCinematicTests.Fixture F;
        public required PotionTests.FaultStore Store;
        public Catalog Catalog=new(){TicketQuests=[Quest(201,47),Quest(202,48),Quest(203,47,"epic"),Quest(204,47) with {Job=1},
            Quest(205,47) with {Required=[[999]]},Quest(206,47) with {Collisions=[3156]},Quest(207,47) with {AdvancementChain=1}]};
        public long Now=1_000_000;
        public Func<int,int>? Random;
        public ILocalProgressionCatalog Progression=new ExperienceItemProtocolTests.Progression();
        public LocalLevelTicketReplay? Replay;
        public uint Count=>LocalItemRules.All(F.Assets).Where(i=>i.Template.TemplateId==Id).Aggregate(0u,(n,i)=>n+i.Count);
        public LocalLevelTicketCommand Request(ushort sequence=10)=>new(sequence,LocalItemRules.All(F.Assets).FirstOrDefault(i=>i.Template.TemplateId==Id)?.Slot??3,0);
        public ICommandExecutor Executor=>new LocalLevelTicketExecutor(Store,Catalog,Catalog,Progression,
            new ExperienceItemProtocolTests.Skills(),new ExperienceItemProtocolTests.Towns(),new FoundationExecutor(),()=>Now,Random);
        public CommandContext Context()=>F.Context() with {Snapshot=F.Context().Snapshot with {Modules=Replay is null?F.Context().Snapshot.Modules:
            F.Context().Snapshot.Modules!.SetItem(typeof(LocalLevelTicketReplay),Replay)}};
        public async Task<LocalLevelTicketOutcome> Apply(LocalExperienceItemStatus expected,LocalLevelTicketCommand? command=null)
        {
            var effect=await Executor.ExecuteAsync(command??Request(),Context(),default);using var prepared=effect.Prepared;
            var result=(LocalLevelTicketOutcome)(prepared is null?effect:prepared.Commit()??prepared.Success).Outcome!;
            Check.True(expected==result.Result,$"Expected {expected}, got {result.Result}: {result.Reason}");
            if(result.Result==LocalExperienceItemStatus.Used){F.Account=result.Account;F.Assets=result.Assets!;Replay=result.Replay;F.Replay=result.QuestReplay!;}
            return result;
        }
        public static async Task<Fixture> Create(Guid? owner=null)
        {
            var f=await QuestCinematicTests.Fixture.Create("level-ticket",owner);var c=f.Account.Selected!;
            await f.Save(c with {Level=47,Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Experience=111000,Sp=13,Tp=3},DuelSkills=new([],57,7)}});
            var grants=LocalAssetsRules.PlanGrant(f.Account,f.Assets,[new(Template,3,new(0,0))]);
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,grants,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            return new(){F=f,Store=new(f.Store)};
        }
    }
    private static LocalLevelTicketDefinition Multi(string weights,string explain="主线及普通任务")
    {
        int levels=weights.Split(' ').Length/3;
        string text=Text.Replace("[levelup range]\n1",$"[levelup range]\n{levels}")
            +$"[booster info]\n[etc]\n1 {weights}\n[/etc]\n[/booster info]\n[explain]\n`{explain}`\n";
        return LocalLevelTicketResources.Parse(Template,text);
    }
    private static async Task Weighted()
    {
        var rule=Multi("1 50000 1 1 30000 2 1 10000 3");
        foreach(var (pick,levels) in new[]{(0,1),(49999,1),(50000,2),(79999,2),(80000,3),(89999,3)})
            Check.Equal((byte)levels,rule.Roll(total=>{Check.Equal(90000,total);return pick;}));
        Check.Throws<InvalidDataException>(()=>Multi("1 0 1 1 0 2"));
        Check.Throws<InvalidDataException>(()=>Multi("1 5 1 1 5 1"));
        Check.Throws<InvalidDataException>(()=>LocalLevelTicketResources.Parse(Template,Text.Replace("[levelup range]\n1","[levelup range]\n3")));
        var f=await Fixture.Create();var request=f.Request();int calls=0;
        f.Random=_=>{calls++;return 80000;};
        f.Catalog=new(){Definition=rule,TicketQuests=[Quest(211,47,"epic") with {MaximumLevel=47},
            Quest(212,49,"common unique") with {Required=[[211]]},Quest(213,50,"epic"),Quest(214,47,"side"),
            Quest(215,48,"normal") with {EquipmentSlotQuest=true}]};
        long gold=f.F.Assets.Gold;
        var result=await f.Apply(LocalExperienceItemStatus.Used,request);
        Check.Equal(11500u,result.Experience);Check.Equal((ushort)6,result.Sp);Check.Equal((ushort)3,result.Tp);
        var actor=f.F.Account.Selected!;Check.Equal((byte)50,actor.Level);Check.Equal(122500UL,actor.Gameplay.Progression.Experience);
        Check.Equal((ushort)10,actor.Gameplay.DuelSkills!.Tp);Check.Equal(gold,f.F.Assets.Gold);
        foreach(ushort id in new ushort[]{211,212})Check.Equal((byte)1,actor.Gameplay.Quests.Cleared.GetValueOrDefault(id));
        foreach(ushort id in new ushort[]{213,214,215})Check.Equal((byte)0,actor.Gameplay.Quests.Cleared.GetValueOrDefault(id));
        await f.Apply(LocalExperienceItemStatus.Replay,request);
        Check.Equal(1,calls);Check.Equal(2u,f.Count);
        await f.F.Reconnect(Guid.NewGuid());Check.Equal((byte)50,f.F.Account.Selected!.Level);Check.Equal(2u,f.Count);
        f.Replay=null;f.Now+=1000;
        await f.Apply(LocalExperienceItemStatus.Used,request with {Sequence=11});
        f.Now+=1000;await f.Apply(LocalExperienceItemStatus.Used,request with {Sequence=12});
        f.Now+=1000;await f.Apply(LocalExperienceItemStatus.Replay,request with {Sequence=11});
        Check.Equal(3,calls);Check.Equal(0u,f.Count);
    }
    private static async Task FixedLevels()
    {
        var rule=Multi(string.Join(" ",Enumerable.Range(1,10).Select(n=>$"1 {(n==10?100000:0)} {n}")),
            "主线及普通任务。自动完成的任务只能获得金币奖励。");
        var f=await Fixture.Create();var request=f.Request();
        f.Random=_=>throw new InvalidOperationException("Fixed ticket cannot draw another outcome");
        f.Catalog=new(){Definition=rule,TicketQuests=[Quest(221,47,"epic"),Quest(222,56,"normal"),Quest(223,57,"epic")]};
        var gold=f.F.Assets.Gold;
        var result=await f.Apply(LocalExperienceItemStatus.Used,request);
        Check.Equal((byte)57,f.F.Account.Selected!.Level);Check.Equal(48600u,result.Experience);
        Check.Equal((ushort)20,result.Sp);Check.Equal((ushort)10,result.Tp);
        Check.Equal(2u,f.Count);Check.Equal(1,LocalItemRules.All(f.F.Assets).Length);
        await f.Apply(LocalExperienceItemStatus.Replay,request);await f.F.Reconnect(Guid.NewGuid());
        Check.Equal(gold+1000,f.F.Assets.Gold);Check.Equal(2u,f.Count);
    }
    private static async Task WeightedResources()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        uint[] ids=[2683638,10099881,10151466,10319069];
        var items=new LocalPvfItemTemplates(provider);items.Prepare(ids);
        foreach(uint id in ids)
        {
            var def=items.GetLevelTicket(id)??throw new InvalidDataException($"Unregistered weighted ticket {id}");
            if(id==2683638)
            {
                Check.True(def.LevelWeights.SequenceEqual([((byte)1,50000),((byte)2,30000),((byte)3,10000)]));
                Check.True(!def.QuestGold);
            }
            else {Check.Equal((byte)10,def.Roll());Check.True(def.QuestGold);}
        }
        var f=await Fixture.Create();var c=f.F.Account.Selected!;
        var progression=new LocalProgressionCatalog(provider);progression.Prepare([c.Job]);f.Progression=progression;
        ulong start=(ulong)progression.ThresholdForNext(88);
        await f.F.Save(c with {Level=89,Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Experience=start}}});
        f.Catalog.Definition=items.GetLevelTicket(10319069)! with {Template=Template};
        uint delta=checked((uint)((ulong)progression.ThresholdForNext(98)-start));
        Check.True(delta>int.MaxValue);
        var result=await f.Apply(LocalExperienceItemStatus.Used);
        Check.Equal(delta,result.Experience);Check.Equal((byte)99,f.F.Account.Selected!.Level);
        Check.Equal(delta,BitConverter.ToUInt32(LocalLevelTicketPackets.Accepted(new(65,0),result.Experience,result.Sp,result.Tp),4));
        var catalog=new LocalQuestCatalog(provider);catalog.Prepare([3146,3157,3054,8516]);
        var ticket=new LocalQuestTicketDefinition(10319069,LocalQuestTicketKind.LevelUp,Hash,1,89,ushort.MaxValue,
            [],0,[],false,39){LevelUpGrades=["epic","normal"],LevelUpTarget=57};
        var before=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with
            {Cleared=c.Gameplay.Quests.Cleared.SetItem(4873,1)}}};
        var done=LocalQuestTicketRules.Complete(before,ticket,catalog.TicketQuests,new ExperienceItemProtocolTests.Skills());
        Check.True(done.Completed.SequenceEqual(new ushort[]{3054,3146,3157}));
        var blocked=catalog.TicketQuests.Select(q=>q.Id==3054?q with {EquipmentSlotQuest=true}:q).ToImmutableArray();
        Check.True(LocalQuestTicketRules.Complete(before,ticket,blocked,new ExperienceItemProtocolTests.Skills()).Completed.IsEmpty);
    }
    private static async Task Lifecycle()
    {
        var f=await Fixture.Create();var request=f.Request();var original=f.F.Account.Selected!;var gold=f.F.Assets.Gold;
        var result=await f.Apply(LocalExperienceItemStatus.Used,request);Check.Equal(1800u,result.Experience);
        Check.Equal((ushort)2,result.Sp);Check.Equal((ushort)1,result.Tp);Check.Equal(2u,f.Count);
        var c=f.F.Account.Selected!;Check.Equal((byte)48,c.Level);Check.Equal(112800UL,c.Gameplay.Progression.Experience);
        Check.Equal((ushort)15,c.Gameplay.Progression.Sp);Check.Equal((ushort)4,c.Gameplay.Progression.Tp);
        Check.Equal((ushort)57,c.Gameplay.DuelSkills!.Sp);Check.Equal((ushort)8,c.Gameplay.DuelSkills.Tp);
        Check.Equal(original.Gameplay.Progression.GrowType,c.Gameplay.Progression.GrowType);Check.Equal(gold,f.F.Assets.Gold);
        Check.Equal((byte)1,c.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)201));
        foreach(ushort id in new ushort[]{202,203,204,205,206,207})Check.Equal((byte)0,c.Gameplay.Quests.Cleared.GetValueOrDefault(id));
        Check.Equal(1,LocalItemRules.All(f.F.Assets).Length);Check.True(f.F.Assets.Receipts.IsEmpty);
        string facts=f.F.Facts();await f.Apply(LocalExperienceItemStatus.Replay,request);Check.Equal(facts,f.F.Facts());
        await f.Apply(LocalExperienceItemStatus.Rejected,request with {Sequence=11});Check.Equal(facts,f.F.Facts());
        await f.F.Reconnect(Guid.NewGuid());f.Replay=null;
        Check.Equal((byte)48,f.F.Account.Selected!.Level);Check.Equal(2u,f.Count);
        await f.Apply(LocalExperienceItemStatus.Rejected,request with {Sequence=12});
        f.Now+=1000;await f.Apply(LocalExperienceItemStatus.Used,request with {Sequence=13});Check.Equal(1u,f.Count);
        f.Now+=1000;await f.Apply(LocalExperienceItemStatus.Used,request with {Sequence=14});Check.Equal(0u,f.Count);
        await f.Apply(LocalExperienceItemStatus.Rejected,request with {Sequence=15});
        await f.F.Reconnect(Guid.NewGuid());Check.Equal((byte)50,f.F.Account.Selected!.Level);Check.Equal(0u,f.Count);
    }
    private static async Task Guards()
    {
        var f=await Fixture.Create();string facts=f.F.Facts();var assets=f.F.Assets;var request=f.Request();
        foreach(var bad in new[]{request with {List=2},request with {Slot=64}})
            await f.Apply(LocalExperienceItemStatus.Rejected,bad);
        var good=f.Catalog.Definition;
        foreach(var bad in new[]{good with {MaximumLevel=46},good with {Template=good.Template with {UsableJobs=2}}})
        {f.Catalog.Definition=bad;await f.Apply(LocalExperienceItemStatus.Rejected);}
        f.Catalog.Definition=good;
        foreach(string mutation in new[]{"'$.Locked',json('true')","'$.ExpiresAt',999"})
        {
            f.F.Sql("UPDATE local_item_assets SET attributes_json=json_set(attributes_json,"+mutation+")");
            await f.Apply(LocalExperienceItemStatus.Rejected);
            f.F.Sql("UPDATE local_item_assets SET attributes_json=json_set(attributes_json,'$.Locked',json('false'),'$.ExpiresAt',NULL)");
        }
        var context=f.Context();var loading=context with {Snapshot=context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalAccountSnapshot),f.F.Account with {Phase=LocalEntryPhase.TownLoading})}};
        Check.Equal(LocalExperienceItemStatus.Rejected,((LocalLevelTicketOutcome)(await f.Executor.ExecuteAsync(request,loading,default)).Outcome!).Result);
        var dungeon=new LocalDungeonState(f.F.Account.OwnerGuid,f.F.Account.Epoch,f.F.Account.Selected!.Id,LocalDungeonPhase.Ready,1,[],null);
        var inDungeon=context with {Snapshot=context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalDungeonState),dungeon)}};
        Check.Equal(LocalExperienceItemStatus.Rejected,((LocalLevelTicketOutcome)(await f.Executor.ExecuteAsync(request,inDungeon,default)).Outcome!).Result);
        using(var cancel=new CancellationTokenSource()){cancel.Cancel();await Check.ThrowsAsync<OperationCanceledException>(async()=>await f.Executor.ExecuteAsync(request,context,cancel.Token));}
        var discarded=await f.Executor.ExecuteAsync(request,context,default);Check.True(discarded.Prepared is not null);discarded.Prepared!.Dispose();
        f.F.Sql("CREATE TRIGGER reject_level_ticket BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'level ticket rollback'); END");
        try{await f.Apply(LocalExperienceItemStatus.PersistenceFailure);}
        finally{f.F.Sql("DROP TRIGGER reject_level_ticket");}
        Check.Equal(facts,f.F.Facts());Check.True(LocalItemRules.SameAssets(assets,await f.F.Store.ReadAssetsAsync(f.F.Account,default)));
        await f.F.Reconnect(Guid.NewGuid());Check.Equal(LocalExperienceItemStatus.LeaseLost,((LocalLevelTicketOutcome)(await f.Executor.ExecuteAsync(request,context,default)).Outcome!).Result);
        var c=f.F.Account.Selected!;await f.F.Save(c with {Level=89,Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Experience=391600}}});
        await f.Apply(LocalExperienceItemStatus.Used);Check.Equal((byte)90,f.F.Account.Selected!.Level);
        f.Now+=1000;await f.Apply(LocalExperienceItemStatus.Rejected,request with {Sequence=20});
    }
    private sealed record Boot(Fixture F):IModuleOutcome
    {public string Status=>"LevelTicketBoot";public ImmutableArray<IModuleState> StateChanges=>[F.F.Account,F.F.Assets];}
    private sealed class Bootstrap:ICommandExecutor
    {
        public Fixture F=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand?ValueTask.FromResult(new CommandEffect("LevelTicketBoot",new Boot(F))):F.Executor.ExecuteAsync(command,context,token);
    }
    private static async Task UnknownCommit()
    {
        foreach(var fault in new[]{PotionTests.Fault.Before,PotionTests.Fault.After})
        {
            var boot=new Bootstrap();await using var owner=new GameSession(8,boot);var f=await Fixture.Create(owner.Id);boot.F=f;
            await owner.SubmitAsync(new ObserveFrameCommand("boot"));f.Store.Next=fault;Exception? error=null;
            try{await owner.SubmitAsync(f.Request());}catch(Exception ex){error=ex;}
            Check.True(ReferenceEquals(f.Store.Cause,error));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(error,owner.UncertainCommit!.Cause));
            await f.F.Reconnect(Guid.NewGuid());Check.Equal(fault==PotionTests.Fault.After?(byte)48:(byte)47,f.F.Account.Selected!.Level);
            Check.Equal(fault==PotionTests.Fault.After?2u:3u,f.Count);Check.Equal(1,f.Store.Calls);Check.Equal(1,f.Store.Disposals);
        }
    }
    private static async Task SendFailure()
    {
        var boot=new Bootstrap();await using var owner=new GameSession(8,boot);var f=await Fixture.Create(owner.Id);boot.F=f;
        await owner.SubmitAsync(new ObserveFrameCommand("boot"));
        var frames=new List<WirePacket>();var failure=new IOException("Synthetic level ticket send failure");bool fail=true;
        var context=new RouteContext(owner,(raw,_)=>
        {
            if(fail)throw failure;
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        var request=f.Request();byte[] body=[(byte)request.Slot,(byte)(request.Slot>>8),request.List];
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,410,request.Sequence,body),TransportKind.Game,PacketDirection.ClientToServer);
        var handler=new LocalLevelTicketModule(new LocalGameplayRulesTests.QuestCatalog()).Routes().Single().Value;
        Exception? observed=null;try{await handler.HandleAsync(packet,context,default);}catch(IOException ex){observed=ex;}
        Check.True(ReferenceEquals(failure,observed));Check.Equal((byte)48,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Level);
        Check.Equal(2u,LocalItemRules.All(owner.Snapshot.Get<LocalAssetsSnapshot>()!).Single().Count);
        fail=false;await handler.HandleAsync(packet,context,default);Check.Bytes([0,0,0],frames[0].Body);
        Check.Equal(2u,LocalItemRules.All(owner.Snapshot.Get<LocalAssetsSnapshot>()!).Single().Count);
        await f.F.Reconnect(Guid.NewGuid());Check.Equal((byte)48,f.F.Account.Selected!.Level);Check.Equal(2u,f.Count);
    }
    private static async Task EventTickets()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        uint[] ids=[10002493,10002494,10002495];
        var gm=new LocalPvfItemTemplates(provider);
        var gifts=new LocalPvfGiftBoxCatalog(provider);gifts.Prepare(ids);
        var saved=new LocalPvfItemTemplates(provider);saved.RegisterGiftTemplates(gifts.Templates.Values);
        foreach(uint id in ids)
        {
            gm.Prepare([id]);gm.PrepareGm(id);
            var source=gm.GetGm(id)!;
            var def=saved.GetLevelTicket(id)??throw new InvalidDataException($"Unregistered saved ticket {id}");
            Check.True(gm.GetLevelTicket(id) is not null&&LocalItemRules.SameBoxSourceTemplate(source,def.Template));
            Check.Equal(86400u,source.RelativeLifetimeSeconds);Check.Equal((byte)79,def.MaximumLevel);Check.Equal(1000u,def.CooldownMilliseconds);
            var f=await QuestCinematicTests.Fixture.Create("event-level-ticket");
            await f.Save(f.Account.Selected! with {Level=1});
            var now=DateTimeOffset.UtcNow;
            var grants=LocalAssetsRules.PlanChange(f.Account,f.Assets,[],[LocalGiftBoxRules.Grant(source,1,now)],new(),preferQuickSlots:false);
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,grants,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            await f.Reconnect(Guid.NewGuid());
            var test=new Fixture{F=f,Store=new(f.Store),Catalog=new(){Definition=def},Now=now.ToUnixTimeMilliseconds()};
            var request=new LocalLevelTicketCommand(10,65,0);
            await test.Apply(LocalExperienceItemStatus.Used,request);
            await test.Apply(LocalExperienceItemStatus.Replay,request);
            await f.Reconnect(Guid.NewGuid());
            Check.Equal((byte)2,f.Account.Selected!.Level);Check.True(LocalItemRules.All(f.Assets).IsEmpty);
        }
    }
    private static Task ActualResource()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        string path=provider.ReadIndex("stackable",1048576).Entries[Id],text=provider.ReadText(path,1048576),hash=provider.Probe(path).Sha256;
        var gifts=new LocalPvfGiftBoxCatalog(provider);gifts.Prepare([Id]);Check.True(gifts.Templates.ContainsKey(Id));
        var items=new LocalPvfItemTemplates(provider);items.RegisterGiftTemplates(gifts.Templates.Values);
        var def=items.GetLevelTicket(Id)??throw new InvalidDataException("Actual level ticket was not registered");
        Check.Equal((byte)89,def.MaximumLevel);Check.Equal(1000u,def.CooldownMilliseconds);Check.Equal(hash,def.Template.ResourceHash);
        Check.True(def.Template.PvfGiftItem);Check.Equal(1000u,def.Template.StackLimit);
        Check.True(items.GetExperienceItem(Id) is null);Check.True(items.GetPotion(Id) is null);
        return Task.CompletedTask;
    }
}
