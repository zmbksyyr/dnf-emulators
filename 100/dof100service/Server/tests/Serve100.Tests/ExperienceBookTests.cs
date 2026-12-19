using Microsoft.Data.Sqlite;
using System.Collections.Immutable;
using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using Serve100.Protocol.Native;
namespace Serve100.Tests;

internal static class ExperienceBookTests
{
    internal static readonly uint[] Ids=[1034,1035,1036,1037,1231,1232];
    internal static readonly uint[] Amounts=[100,1000,10000,100000,1000000,10000000];
    internal static readonly uint[] SkillIds=[1031,1038,1204,1205];
    // C1/30 requests and S1/30 replies copied from the four captured exchanges.
    // Template identities come from the captured before/after inventory rows,
    // not from the slot number alone.
    internal static readonly (uint Template,ushort Slot,byte Category,byte Amount,string Request,string Response)[] SkillVectors=
    [
        (1031,88,0x00,5,"58000000000000000000000000000000","01580000050000000000000000000000"),
        (1038,87,0x00,20,"57000000000000000000000000000000","01570000140000000000000000000000"),
        (1204,86,0x11,1,"56000000000000000000000000000000","01560011010000000000000000000000"),
        (1205,85,0x11,5,"55000000000000000000000000000000","01550011050000000000000000000000")
    ];
    internal static string TextFor(uint id)
    {
        string minimum=id is 1204 or 1205?"50":"1";
        string stackable=id is 1031 or 1204 or 1205?"8":"1";
        return "[name]\n`Synthetic native book`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n"+minimum
            +"\n[attach type]\n`[trade]`\n[stack limit]\n1000\n[stackable type]\n`[etc]` "+stackable+"\n[price]\n10\n";
    }
    internal static string Text=>TextFor(1034);
    internal sealed class Catalog:ILocalExperienceItemCatalog,ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>Ids.Contains(id)||SkillIds.Contains(id)?LocalPvfGiftItemTemplates.Parse(id,false,TextFor(id),new('A',64)):null;
        public LocalExperienceItemDefinition? GetExperienceItem(uint id)=>Get(id) is {} t?LocalExperienceBookResources.Parse(t,TextFor(id)):null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Native books30 independent slot ACK vectors and closed six-source resource grammar",Resources);
        yield return("Native books all six awards one debit level100 guard replay and cold restoration",Lifecycle);
        yield return("Native skill books30 captured bytes four awards replay refusal save and reconnect",SkillLifecycle);
        yield return("Native skill books30 unsupported books and invalid requests keep inventory and points",SkillRefusal);
        yield return("Native books unknown COMMIT stops owner and recovers actual growth and quantity",Unknown);
        yield return("Native skill books unknown COMMIT stops owner and recovers actual points and quantity",SkillUnknown);
        yield return("Native books30 actual slot3 TCP rollback ACK absolute progression replay and cold recovery",CommerceIntegrationTests.ExperienceBookTcp);
        yield return("Native skill books30 actual TCP captured reply replay second copy and cold restoration",CommerceIntegrationTests.SkillBookTcp);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Native books actual six experience and four skill PVF templates direct preparation and post-start GM registration",Actual);}
    private static Task Resources()
    {
        Check.Equal((ushort)3,LocalExperienceBookPackets.Read([3,0]));Check.Equal((ushort)65,LocalExperienceBookPackets.Read([65,0]));
        Check.Equal((ushort)99,LocalExperienceBookPackets.Read([0x63,0,..new byte[14]]));
        foreach(int n in new[]{0,1,3,4,15,17})Check.Throws<ProtocolException>(()=>LocalExperienceBookPackets.Read(new byte[n]));
        bool previousCodec=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;var nativeRoutes=NativeFinishedModule.Routes([],null,null).ToArray();
            var probe=BodyProbes.For(30);Check.True(probe is not null);
            Check.True(probe!.Accepts(new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,30,1,false,[0x63,0,..new byte[14]],[])));
            Check.True(!probe.Accepts(new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,30,1,false,[0x63],[])));
        }
        finally{NativeGameCodec.Enabled=previousCodec;}
        Check.Bytes(Convert.FromHexString("010300006400000000000000"),LocalExperienceBookPackets.Accepted(3,100));Check.Bytes([0,0,0],LocalExperienceBookPackets.Rejected());
        foreach(var vector in SkillVectors)
        {
            Check.Equal(vector.Slot,LocalExperienceBookPackets.Read(Convert.FromHexString(vector.Request)));
            Check.Bytes(Convert.FromHexString(vector.Response),LocalExperienceBookPackets.SkillAccepted(vector.Slot,vector.Category,vector.Amount));
            var award=LocalExperienceBookRules.SkillAward(vector.Template)??throw new InvalidDataException("Missing native skill book rule");
            Check.Equal(vector.Category,LocalExperienceBookRules.NativeKind(award.Kind));Check.Equal(vector.Amount,award.Amount);
            Check.Equal(0u,LocalExperienceBookRules.Amount(vector.Template));
        }
        Check.Throws<ProtocolException>(()=>LocalExperienceBookPackets.SkillAccepted(88,0x01,5));
        Check.Throws<ProtocolException>(()=>LocalExperienceBookPackets.SkillAccepted(88,0x00,0));
        var catalog=new Catalog();var prepared=new LocalExperienceItemResources();
        for(int i=0;i<Ids.Length;i++)
        {
            var t=catalog.Get(Ids[i])!;Check.True(prepared.Prepare(t,Text));var d=prepared.GetExperienceItem(Ids[i])!;
            Check.True(d.NativeBook);Check.Equal(Amounts[i],d.Value);Check.Equal((byte)99,d.MaximumLevel);
            Check.True(d.SkillAward is null);
            Check.Equal(Amounts[i],LocalExperienceBookRules.Amount(Ids[i]));Check.Equal((ushort)65,t.FirstBagSlot);
            foreach(string text in new[]{Text+"[increase status type]\n`[expUp]` 999\n[/increase status type]\n",Text.Replace("`[etc]` 1","`[etc]` 0",StringComparison.Ordinal),
                Text.Replace("[/usable job]\n","",StringComparison.Ordinal),Text+"[price]\n10\n",Text+"[cool time]\n500\n"})
                Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(Ids[i],false,text,new('A',64)));
        }
        foreach(var vector in SkillVectors)
        {
            var t=catalog.Get(vector.Template)!;Check.True(prepared.Prepare(t,TextFor(vector.Template)));
            var d=prepared.GetExperienceItem(vector.Template)!;
            Check.True(d.NativeBook);Check.Equal(0u,d.Value);Check.Equal((byte)100,d.MaximumLevel);
            Check.True(d.SkillAward is not null);Check.Equal(LocalExperienceBookRules.SkillAward(vector.Template),d.SkillAward);
            Check.Equal((ushort)65,t.FirstBagSlot);Check.Equal((ushort)120,t.LastBagSlot);
            bool etc8=vector.Template is 1031 or 1204 or 1205;
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(vector.Template,false,
                TextFor(vector.Template).Replace("`[etc]` "+(etc8?"8":"1"),"`[etc]` 0",StringComparison.Ordinal),new('A',64)));
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(vector.Template,false,
                TextFor(vector.Template).Replace("`[etc]` "+(etc8?"8":"1"),"`[etc]` "+(etc8?"1":"8"),StringComparison.Ordinal),new('A',64)));
        }
        // Similar-looking books are not skill point books: SP test item 80003,
        // TP reset books 1206/1253 and the daily challenge experience book.
        foreach(uint id in new uint[]{80003,1206,1253,10101849})
        {
            Check.True(!LocalExperienceBookRules.IsSkillBook(id));Check.Equal(0u,LocalExperienceBookRules.Amount(id));
            var t=catalog.Get(1034)! with {TemplateId=id};
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(id,false,TextFor(id),new('A',64)));
            Check.True(!prepared.Prepare(t,TextFor(id)));Check.True(prepared.GetExperienceItem(id) is null);
        }
        return Task.CompletedTask;
    }
    internal static async Task<QuestCinematicTests.Fixture> Create(uint id=1034)
    {
        var f=await QuestCinematicTests.Fixture.Create("experience-book");var c=f.Account.Selected!;
        await f.Save(c with {Level=1,Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Experience=0,Sp=13,Tp=3,GrowType=0,Hp=100,Mp=80}}});
        var template=new Catalog().Get(id)!;var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,[LocalGiftBoxRules.Grant(template,1,DateTimeOffset.UtcNow)]);
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}return f;
    }
    internal static async Task<QuestCinematicTests.Fixture> CreateSkill(uint id,byte level=100,int count=1)
    {
        var f=await QuestCinematicTests.Fixture.Create("skill-book");var c=f.Account.Selected!;
        await f.Save(c with {Level=level,Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with
            {Experience=level>=100?495000UL:0UL,Sp=14670,Tp=51,GrowType=0,Hp=100,Mp=80}}});
        var template=new Catalog().Get(id)!;var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,[LocalGiftBoxRules.Grant(template,(uint)count,DateTimeOffset.UtcNow)]);
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}return f;
    }
    private static LocalExperienceItemExecutor Executor(ILocalAssetsStore store)=>new(store,new Catalog(),new ExperienceItemProtocolTests.Progression(),new ExperienceItemProtocolTests.Skills(),new ExperienceItemProtocolTests.Towns(),new FoundationExecutor());
    private static async Task Lifecycle()
    {
        for(int i=0;i<Ids.Length;i++)
        {
            var f=await Create(Ids[i]);var before=f.Assets;var request=new LocalExperienceItemCommand(1,3,0,0,Ids[i]){NativeBook=true};var definition=new Catalog().GetExperienceItem(Ids[i])!;
            var plan=LocalExperienceItemRules.Plan(f.Account,before,request,definition,new ExperienceItemProtocolTests.Progression(),new ExperienceItemProtocolTests.Skills(),new ExperienceItemProtocolTests.Towns(),1_000_000);
            Check.Equal(Amounts[i],plan.ExperienceAward);
            Check.Throws<InvalidDataException>(()=>LocalExperienceItemRules.Plan(f.Account,before,request with {NativeBook=false,NativeReference=1},definition,new ExperienceItemProtocolTests.Progression(),new ExperienceItemProtocolTests.Skills(),new ExperienceItemProtocolTests.Towns(),1_000_000));
            var locked=before with {Items=before.Items.Select(x=>x with {Attributes=x.Attributes with {Locked=true}}).ToImmutableArray()};
            Check.Throws<InvalidDataException>(()=>LocalExperienceItemRules.Plan(f.Account,locked,request,definition,new ExperienceItemProtocolTests.Progression(),new ExperienceItemProtocolTests.Skills(),new ExperienceItemProtocolTests.Towns(),1_000_000));
            var executor=Executor(f.Store);var effect=await executor.ExecuteAsync(new LocalExperienceBookCommand(1,3),f.Context(),default);
            using(var prepared=effect.Prepared){Check.True(prepared is not null);Check.True(prepared!.Commit() is null);var result=(LocalExperienceItemOutcome)prepared.Success.Outcome!;
                Check.Equal(LocalExperienceItemStatus.Used,result.Result);Check.Equal(Amounts[i],result.ExperienceAward);f.Account=result.Account;f.Assets=result.Assets!;
                var context=f.Context();context=new(f.Account.OwnerGuid,context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalExperienceItemReplay),result.Replay!)});
                var replay=await executor.ExecuteAsync(new LocalExperienceBookCommand(1,3),context,default);Check.Equal(LocalExperienceItemStatus.Replay,((LocalExperienceItemOutcome)replay.Outcome!).Result);}
            Check.Equal(0,LocalItemRules.All(f.Assets).Length);Check.True(f.Assets.Receipts.IsEmpty);
            ulong exp=f.Account.Selected!.Gameplay.Progression.Experience;Check.True(exp>0);await f.Reconnect(Guid.NewGuid());Check.Equal(exp,f.Account.Selected!.Gameplay.Progression.Experience);
            var refused=await executor.ExecuteAsync(new LocalExperienceBookCommand(2,3),f.Context(),default);Check.Equal(LocalExperienceItemStatus.Rejected,((LocalExperienceItemOutcome)refused.Outcome!).Result);
            if(i==0){Check.Equal(100UL,exp);Check.Equal((byte)2,f.Account.Selected.Level);}
        }
        var full=await Create();await full.Save(full.Account.Selected! with {Level=100,Gameplay=full.Account.Selected!.Gameplay with {Progression=full.Account.Selected.Gameplay.Progression with {Experience=495000}}});
        var rejected=await Executor(full.Store).ExecuteAsync(new LocalExperienceBookCommand(3,3),full.Context(),default);Check.Equal(LocalExperienceItemStatus.Rejected,((LocalExperienceItemOutcome)rejected.Outcome!).Result);
        Check.Equal("角色已满级，无法使用经验书。",LocalExperienceItemModule.BookFailure((LocalExperienceItemOutcome)rejected.Outcome!));
        Check.Equal(1u,LocalItemRules.All(await full.Store.ReadAssetsAsync(full.Account,default)).Single().Count);
    }
    private static async Task SkillLifecycle()
    {
        foreach(var vector in SkillVectors)
        {
            var f=await CreateSkill(vector.Template,100,2);
            var before=f.Account.Selected!;string factsBefore=f.Facts();
            var source=LocalItemRules.All(f.Assets).Single(r=>r.Template.TemplateId==vector.Template);
            Check.Equal(2u,source.Count);
            var definition=new Catalog().GetExperienceItem(vector.Template)!;
            var planRequest=new LocalExperienceItemCommand(1,source.Slot,0,0,vector.Template){NativeBook=true};
            var locked=f.Assets with {Items=f.Assets.Items.Select(x=>x with {Attributes=x.Attributes with {Locked=true}}).ToImmutableArray()};
            Check.Throws<InvalidDataException>(()=>LocalExperienceItemRules.Plan(f.Account,locked,planRequest,definition,
                new ExperienceItemProtocolTests.Progression(),new ExperienceItemProtocolTests.Skills(),new ExperienceItemProtocolTests.Towns(),1_000_000));
            Check.Equal(factsBefore,f.Facts());
            var executor=Executor(f.Store);
            var effect=await executor.ExecuteAsync(new LocalExperienceBookCommand(1,source.Slot),f.Context(),default);
            LocalExperienceItemOutcome result;
            using(var prepared=effect.Prepared)
            {
                Check.True(prepared is not null,(effect.Outcome as LocalExperienceItemOutcome)?.Reason??"Prepared missing");Check.True(prepared!.Commit() is null);
                result=(LocalExperienceItemOutcome)prepared.Success.Outcome!;
            }
            Check.Equal(LocalExperienceItemStatus.Used,result.Result);Check.Equal(0u,result.ExperienceAward);
            Check.Equal(vector.Template,result.SourceTemplateId);
            f.Account=result.Account;f.Assets=result.Assets!;
            var after=f.Account.Selected!;
            Check.Equal(before.Level,after.Level);Check.Equal(before.Stats,after.Stats);
            Check.Equal(before.Gameplay.Progression.Experience,after.Gameplay.Progression.Experience);
            Check.True(before.Gameplay.Skills.SequenceEqual(after.Gameplay.Skills));
            ushort sp=before.Gameplay.Progression.Sp,tp=before.Gameplay.Progression.Tp;
            if(vector.Category==0x00)sp=checked((ushort)(sp+vector.Amount));else tp=checked((ushort)(tp+vector.Amount));
            Check.Equal(sp,after.Gameplay.Progression.Sp);Check.Equal(tp,after.Gameplay.Progression.Tp);
            Check.Equal(1u,LocalItemRules.All(f.Assets).Single().Count);Check.True(f.Assets.Receipts.IsEmpty);
            // An immediate identical request is a replay: failure ACK plus resync only.
            var context=f.Context();
            context=new(f.Account.OwnerGuid,context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalExperienceItemReplay),result.Replay!)});
            string committed=f.Facts();
            var replay=await executor.ExecuteAsync(new LocalExperienceBookCommand(1,source.Slot),context,default);
            Check.True(replay.Prepared is null);
            Check.Equal(LocalExperienceItemStatus.Replay,((LocalExperienceItemOutcome)replay.Outcome!).Result);
            Check.Equal(committed,f.Facts());Check.Equal(sp,f.Account.Selected!.Gameplay.Progression.Sp);Check.Equal(tp,f.Account.Selected!.Gameplay.Progression.Tp);
            // Relogin restores the persisted balances and the remaining single copy.
            await f.Reconnect(Guid.NewGuid());
            Check.Equal(sp,f.Account.Selected!.Gameplay.Progression.Sp);Check.Equal(tp,f.Account.Selected!.Gameplay.Progression.Tp);
            Check.Equal(1u,LocalItemRules.All(f.Assets).Single().Count);
            // A new sequence consumes the second copy legitimately, never an extra unit.
            var second=await executor.ExecuteAsync(new LocalExperienceBookCommand(2,source.Slot),f.Context(),default);
            LocalExperienceItemOutcome result2;
            using(var prepared=second.Prepared)
            {
                Check.True(prepared is not null,(second.Outcome as LocalExperienceItemOutcome)?.Reason??"Prepared missing");Check.True(prepared!.Commit() is null);
                result2=(LocalExperienceItemOutcome)prepared.Success.Outcome!;
            }
            Check.Equal(LocalExperienceItemStatus.Used,result2.Result);Check.Equal(0u,result2.ExperienceAward);
            f.Account=result2.Account;f.Assets=result2.Assets!;
            if(vector.Category==0x00)sp=checked((ushort)(sp+vector.Amount));else tp=checked((ushort)(tp+vector.Amount));
            Check.Equal(sp,f.Account.Selected!.Gameplay.Progression.Sp);Check.Equal(tp,f.Account.Selected!.Gameplay.Progression.Tp);
            Check.Equal(0,LocalItemRules.All(f.Assets).Length);
            await f.Reconnect(Guid.NewGuid());
            Check.Equal(sp,f.Account.Selected!.Gameplay.Progression.Sp);Check.Equal(tp,f.Account.Selected!.Gameplay.Progression.Tp);
            Check.Equal((ulong)495000,f.Account.Selected!.Gameplay.Progression.Experience);Check.Equal((byte)100,f.Account.Selected!.Level);
            // Empty source slot is refused without any additional points.
            string exhausted=f.Facts();
            var refused=await executor.ExecuteAsync(new LocalExperienceBookCommand(3,source.Slot),f.Context(),default);
            Check.True(refused.Prepared is null&&((LocalExperienceItemOutcome)refused.Outcome!).Result==LocalExperienceItemStatus.Rejected);
            Check.Equal(exhausted,f.Facts());
        }
    }
    private static async Task SkillRefusal()
    {
        // TP books declare minimum level 50 in their resource metadata.
        var low=await CreateSkill(1204,49,1);
        var lowSource=LocalItemRules.All(low.Assets).Single();string lowFacts=low.Facts();
        var lowEffect=await Executor(low.Store).ExecuteAsync(new LocalExperienceBookCommand(1,lowSource.Slot),low.Context(),default);
        Check.True(lowEffect.Prepared is null);
        var lowResult=(LocalExperienceItemOutcome)lowEffect.Outcome!;
        Check.Equal(LocalExperienceItemStatus.Rejected,lowResult.Result);
        Check.Equal(lowFacts,low.Facts());
        Check.Equal((ushort)14670,low.Account.Selected!.Gameplay.Progression.Sp);Check.Equal((ushort)51,low.Account.Selected!.Gameplay.Progression.Tp);
        Check.Equal(1u,LocalItemRules.All(await low.Store.ReadAssetsAsync(low.Account,default)).Single().Count);
        // C30 on similar books or unsupported templates must not mint SP/TP or consume the source.
        var f=await QuestCinematicTests.Fixture.Create("skill-book-refusal");var c=f.Account.Selected!;
        await f.Save(c with {Level=100,Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Experience=495000,Sp=13,Tp=3,Hp=100,Mp=80}}});
        uint[] ids=[80003,1206,1253,10101849];
        var stack=new Catalog().Get(1034)!;
        var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,ids.Select(id=>
            LocalGiftBoxRules.Grant(stack with {TemplateId=id},1,DateTimeOffset.UtcNow)).ToArray());
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var executor=Executor(f.Store);string before=f.Facts();
        foreach(uint id in ids)
        {
            var source=LocalItemRules.All(f.Assets).Single(r=>r.Template.TemplateId==id);
            var effect=await executor.ExecuteAsync(new LocalExperienceBookCommand(1,source.Slot),f.Context(),default);
            var result=(LocalExperienceItemOutcome)effect.Outcome!;
            Check.True(effect.Prepared is null&&result.Result==LocalExperienceItemStatus.Rejected&&result.SourceTemplateId==id);
            if(id==80003)Check.Equal("暂不支持使用这本 SP 技能书，道具未消耗。",LocalExperienceItemModule.BookFailure(result));
            else Check.Equal("暂时无法使用该道具，请确认物品栏位置、锁定状态和使用条件。",LocalExperienceItemModule.BookFailure(result));
        }
        Check.Equal(before,f.Facts());
        var items=LocalItemRules.All(await f.Store.ReadAssetsAsync(f.Account,default));
        foreach(uint id in ids)Check.Equal(1u,items.Single(r=>r.Template.TemplateId==id).Count);
        Check.Equal((ushort)13,f.Account.Selected!.Gameplay.Progression.Sp);Check.Equal((ushort)3,f.Account.Selected!.Gameplay.Progression.Tp);
        // The experience books keep their EXP-only owner and never add SP/TP at level 100.
        var exp=await CreateSkill(1034,100,1);var expSource=LocalItemRules.All(exp.Assets).Single();
        var expEffect=await Executor(exp.Store).ExecuteAsync(new LocalExperienceBookCommand(1,expSource.Slot),exp.Context(),default);
        Check.True(expEffect.Prepared is null&&((LocalExperienceItemOutcome)expEffect.Outcome!).Result==LocalExperienceItemStatus.Rejected);
        Check.Equal((ushort)14670,exp.Account.Selected!.Gameplay.Progression.Sp);Check.Equal((ushort)51,exp.Account.Selected!.Gameplay.Progression.Tp);
        Check.Equal(1u,LocalItemRules.All(await exp.Store.ReadAssetsAsync(exp.Account,default)).Single().Count);
    }
    private sealed record Boot(QuestCinematicTests.Fixture F):IModuleOutcome
    {public string Status=>"BookBoot";public ImmutableArray<IModuleState> StateChanges=>[F.Account,F.Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        =>command is ObserveFrameCommand {Name:"BookBoot"}?ValueTask.FromResult(new CommandEffect("BookBoot",new Boot(f))):inner.ExecuteAsync(command,context,token);}
    private static async Task Unknown()
    {
        foreach(var fault in new[]{PotionTests.Fault.Before,PotionTests.Fault.After})
        {
            var f=await Create();var store=new PotionTests.FaultStore(f.Store){Next=fault};await using var owner=new GameSession(8,new Bootstrap(f,Executor(store)));
            await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("BookBoot"));Exception? error=null;
            try{await owner.SubmitAsync(new LocalExperienceBookCommand(1,3));}catch(Exception ex){error=ex;}
            Check.True(ReferenceEquals(store.Cause,error));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));Check.True(!owner.Snapshot.Active&&ReferenceEquals(owner.UncertainCommit!.Cause,store.Cause));
            await f.Reconnect(Guid.NewGuid());bool saved=fault==PotionTests.Fault.After;Check.Equal(saved?100UL:0UL,f.Account.Selected!.Gameplay.Progression.Experience);Check.Equal(saved?0:1,LocalItemRules.All(f.Assets).Length);
        }
    }
    private static async Task SkillUnknown()
    {
        foreach(var fault in new[]{PotionTests.Fault.Before,PotionTests.Fault.After})
        {
            var f=await CreateSkill(1031,100,1);var store=new PotionTests.FaultStore(f.Store){Next=fault};
            await using var owner=new GameSession(8,new Bootstrap(f,Executor(store)));
            await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("BookBoot"));Exception? error=null;
            try{await owner.SubmitAsync(new LocalExperienceBookCommand(1,3));}catch(Exception ex){error=ex;}
            Check.True(ReferenceEquals(store.Cause,error));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!owner.Snapshot.Active&&ReferenceEquals(owner.UncertainCommit!.Cause,store.Cause));
            await f.Reconnect(Guid.NewGuid());bool saved=fault==PotionTests.Fault.After;
            Check.Equal(saved?(ushort)14675:(ushort)14670,f.Account.Selected!.Gameplay.Progression.Sp);
            Check.Equal((ushort)51,f.Account.Selected!.Gameplay.Progression.Tp);
            Check.Equal(saved?0:1,LocalItemRules.All(f.Assets).Length);
        }
    }
    private static Task Actual()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var items=new LocalPvfItemTemplates(provider);items.Prepare(Ids);
        for(int i=0;i<Ids.Length;i++){var t=items.Get(Ids[i]);Check.True(t is not null);var d=items.GetExperienceItem(Ids[i]);Check.True(d is {NativeBook:true});Check.Equal(Amounts[i],d!.Value);}
        items.Prepare(SkillIds);
        foreach(var vector in SkillVectors)
        {
            var t=items.Get(vector.Template);Check.True(t is not null,vector.Template.ToString());
            var d=items.GetExperienceItem(vector.Template);Check.True(d is {NativeBook:true,SkillAward:not null},vector.Template.ToString());
            Check.Equal(LocalExperienceBookRules.SkillAward(vector.Template),d!.SkillAward);
            Check.Equal(0u,d.Value);Check.Equal((byte)100,d.MaximumLevel);
            Check.Equal((ushort)65,t!.FirstBagSlot);Check.Equal((ushort)120,t.LastBagSlot);
        }
        // Similar C30/stackable resources are not prepared as usable skill books.
        items.Prepare([80003,1206,1253,10101849]);
        foreach(uint id in new uint[]{80003,1206,1253,10101849})Check.True(items.GetExperienceItem(id) is null,id.ToString());
        var postSkill=new LocalPvfItemTemplates(provider);postSkill.PrepareGm(1205);
        Check.Equal(LocalExperienceBookRules.SkillAward(1205),postSkill.GetExperienceItem(1205)?.SkillAward);
        var postStart=new LocalPvfItemTemplates(provider);postStart.PrepareGm(1232);Check.Equal(10000000u,postStart.GetExperienceItem(1232)!.Value);
        return Task.CompletedTask;
    }
}

internal static partial class CommerceIntegrationTests
{
    internal static async Task ExperienceBookTcp()
    {
        string folder=Path.Combine(Program.Work,"experience-book-tcp");Directory.CreateDirectory(folder);var seed=await ExperienceBookTests.Create();await seed.Store.ReleaseOwnerAsync(seed.Account.OwnerGuid,default);
        using(var source=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=seed.File,Pooling=false}.ToString()))
        using(var target=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(folder,"commerce.db"),Pooling=false}.ToString())){source.Open();target.Open();source.BackupDatabase(target);}
        var catalog=new ExperienceBookTests.Catalog();
        await using(var f=await Fixture.Create(folder,experienceCatalog:catalog,items:catalog))
        {
            using var socket=await f.Open();await Enter(socket);string path=Path.Combine(folder,"commerce.db");
            Sql(path,"CREATE TRIGGER reject_book BEFORE DELETE ON local_item_assets BEGIN SELECT RAISE(ABORT,'synthetic book debit rollback'); END");
            await Send(socket,30,[3,0],31);Check.Bytes([0,0,0],(await Expected(socket,1,30,31)).Body);
            Check.Bytes(LocalServerNoticePackets.Announcement("道具保存失败，请稍后重试。"),(await Expected(socket,0,488,31)).Body);
            Check.Equal(0UL,f.Account.Selected!.Gameplay.Progression.Experience);Check.Equal(1,LocalItemRules.All(await f.Store.ReadAssetsAsync(f.Account,default)).Length);Sql(path,"DROP TRIGGER reject_book");
            byte[] nativeBook=[3,0,..new byte[14]];
            await Send(socket,30,nativeBook,32);await BookProjection(socket,32,true);Check.Equal(100UL,f.Account.Selected!.Gameplay.Progression.Experience);Check.Equal((byte)2,f.Account.Selected.Level);
            await Send(socket,30,nativeBook,32);await BookProjection(socket,32,false);Check.Equal(100UL,f.Account.Selected.Gameplay.Progression.Experience);
            await Send(socket,30,nativeBook,33);Check.Bytes([0,0,0],(await Expected(socket,1,30,33)).Body);
            Check.Bytes(LocalServerNoticePackets.Announcement("暂时无法使用该道具，请确认物品栏位置、锁定状态和使用条件。"),(await Expected(socket,0,488,33)).Body);
        }
        await using(var f=await Fixture.Create(folder,experienceCatalog:catalog,items:catalog))
        {using var socket=await f.Open();await Enter(socket);Check.Equal(100UL,f.Account.Selected!.Gameplay.Progression.Experience);Check.Equal(0,LocalItemRules.All(await f.Store.ReadAssetsAsync(f.Account,default)).Length);}
    }
    internal static async Task SkillBookTcp()
    {
        string folder=Path.Combine(Program.Work,"skill-book-tcp");Directory.CreateDirectory(folder);
        var seed=await ExperienceBookTests.CreateSkill(1205,100,2);await seed.Store.ReleaseOwnerAsync(seed.Account.OwnerGuid,default);
        ushort slot=LocalItemRules.All(seed.Assets).Single().Slot;Check.Equal((ushort)3,slot);
        using(var source=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=seed.File,Pooling=false}.ToString()))
        using(var target=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(folder,"commerce.db"),Pooling=false}.ToString())){source.Open();target.Open();source.BackupDatabase(target);}
        var catalog=new ExperienceBookTests.Catalog();
        await using(var f=await Fixture.Create(folder,experienceCatalog:catalog,items:catalog))
        {
            using var socket=await f.Open();await Enter(socket);
            byte[] request=[(byte)slot,(byte)(slot>>8),..new byte[14]];
            byte[] reply=Convert.FromHexString("01030011050000000000000000000000");
            await Send(socket,30,request,31);
            await BookProjection(socket,31,true,495000UL,reply);
            Check.Equal((ushort)56,f.Account.Selected!.Gameplay.Progression.Tp);Check.Equal((ushort)14670,f.Account.Selected.Gameplay.Progression.Sp);
            Check.Equal((ulong)495000,f.Account.Selected.Gameplay.Progression.Experience);
            // Same sequence and source immediately after commit replays the failure
            // reply and resync only; the native increment must not apply twice.
            await Send(socket,30,request,31);await BookProjection(socket,31,false,495000UL);
            Check.Equal((ushort)56,f.Account.Selected.Gameplay.Progression.Tp);
            // A new sequence consumes the second saved copy.
            await Send(socket,30,request,32);await BookProjection(socket,32,true,495000UL,reply);
            Check.Equal((ushort)61,f.Account.Selected.Gameplay.Progression.Tp);
            // No third copy exists: refusal keeps the committed balance.
            await Send(socket,30,request,33);Check.Bytes([0,0,0],(await Expected(socket,1,30,33)).Body);
            Check.Bytes(LocalServerNoticePackets.Announcement("暂时无法使用该道具，请确认物品栏位置、锁定状态和使用条件。"),(await Expected(socket,0,488,33)).Body);
            Check.Equal((ushort)61,f.Account.Selected.Gameplay.Progression.Tp);
        }
        await using(var f=await Fixture.Create(folder,experienceCatalog:catalog,items:catalog))
        {
            using var socket=await f.Open();await Enter(socket);
            Check.Equal((ushort)61,f.Account.Selected!.Gameplay.Progression.Tp);Check.Equal((ushort)14670,f.Account.Selected.Gameplay.Progression.Sp);
            Check.Equal((ulong)495000,f.Account.Selected.Gameplay.Progression.Experience);
            Check.Equal(0,LocalItemRules.All(await f.Store.ReadAssetsAsync(f.Account,default)).Length);
        }
    }
    private static async Task BookProjection(System.Net.Sockets.Socket socket,ushort seq,bool used,ulong experience=100UL,byte[]? accepted=null)
    {
        Check.Bytes(used?(accepted??Convert.FromHexString("010300006400000000000000")):[0,0,0],(await Expected(socket,1,30,seq)).Body);
        await Expected(socket,0,2,seq);var actor=await Expected(socket,0,2,seq);Check.Equal(experience,BinaryPrimitives.ReadUInt64LittleEndian(actor.Body.AsSpan(23)));
        await Expected(socket,0,19,seq);await Expected(socket,0,356,0);await Expected(socket,0,561,seq);await Expected(socket,0,21,seq);
        foreach(ushort op in new ushort[]{13,14,53,13})await Expected(socket,0,op,seq);
    }
}
