using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class LocalAncientHeroLuckyBoxTests
{
    internal static LocalItemTemplate Template(uint id)=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,new string('D',64))
        {PvfGiftItem=true,WeaponQualification=LocalWeaponQualification.None};
    internal static readonly LocalAncientHeroLuckyBoxDefinition Definition=new(Template(490708135),new string('E',64),
        [new(1,100000),new(2,0),new(3,0),new(4,0)],
        Enumerable.Range(1,4).ToImmutableDictionary(i=>(byte)i,_=>ImmutableArray.Create(new LocalLuckyBoxWeight(1,99999),new(2,1),new(3,0),new(4,0))),
        Enumerable.Range(1,4).ToImmutableDictionary(i=>(byte)i,i=>ImmutableArray.Create(new LocalLuckyBoxReward(Template((uint)(20+i)),(uint)(i+1),100000,0))),
        Enumerable.Range(1,4).ToImmutableDictionary(i=>(byte)i,_=>10u),1000,2,[new(Template(30),5,1000,1)]);
    internal sealed class Catalog:ILocalAncientHeroLuckyBoxCatalog
    {public LocalAncientHeroLuckyBoxDefinition? FindLuckyBox(uint id)=>id==Definition.Source.TemplateId?Definition:null;}
    internal sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>town==38&&area==1;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>true;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Lucky-box independent limited result and guarantee on the box filling the gauge",Single);
        yield return("Lucky-box ten-open grade floor doubles only selected ordinary result with sequential gauge",Ten);
        yield return("Lucky-box frozen proof rejects changed rewards gauge source quantities and unrelated state",Proof);
        yield return("Lucky-box source room expiry lock quantity failure leave assets unchanged",Rejects);
        yield return("Lucky-box full bag mails the complete reward and still debits the box",FullBag);
        yield return("Lucky-box mailed common-storage rewards split by stack limit and claim into common storage",FullBagCommon);
    }
    internal static async Task<QuestCinematicTests.Fixture> Create()
    {
        var f=await QuestCinematicTests.Fixture.Create("lucky-box");await f.Position(38,1,200,240);
        var next=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[LocalGiftBoxRules.Grant(Definition.Source,20,DateTimeOffset.UtcNow)],new());
        using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default);
        write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;return f;
    }
    internal static LocalAncientHeroLuckyBoxOpenCommand Request(LocalAssetsSnapshot assets,byte mode=0,int selected=0)=>new(17,mode,
        LocalItemRules.All(assets).Single(x=>x.Template.TemplateId==490708135).Slot,490708135,selected);
    private static Func<long,long> Rolls(params long[] values)
    {var pending=new Queue<long>(values);return maximum=>pending.Count>0?pending.Dequeue():maximum-1;}
    private static uint Count(LocalAssetsSnapshot assets,uint id)=>LocalItemRules.All(assets).Where(x=>x.Template.TemplateId==id).Aggregate(0u,(sum,x)=>checked(sum+x.Count));
    private static LocalAncientHeroLuckyBoxPlan Plan(QuestCinematicTests.Fixture f,LocalAssetsSnapshot before,Func<long,long> rolls,byte mode=0,int selected=0)
        =>LocalAncientHeroLuckyBoxRules.Plan(f.Account,before,Request(before,mode,selected),new Catalog(),new Towns(),DateTimeOffset.UtcNow,rolls);
    private static async Task Single()
    {
        var f=await Create();var before=f.Assets with {TreasureGauge=980};
        var ordinary=Plan(f,before,Rolls(0,0,0,99999));Check.Equal(990u,ordinary.Assets.TreasureGauge);
        Check.Equal(19u,Count(ordinary.Assets,490708135));Check.Equal(2u,Count(ordinary.Assets,21));Check.Equal(0u,Count(ordinary.Assets,30));
        Check.Equal(0u,ordinary.Results[0].LimitedTemplateId);
        Check.True(ordinary.NoticeItems.IsEmpty);
        foreach(var gauge in new uint[]{990,1000})
        {
            var guaranteed=Plan(f,before with {TreasureGauge=gauge},Rolls(0,0,0));
            Check.Equal(30u,guaranteed.NoticeItems.Single());
            Check.Equal(2u,Count(guaranteed.Assets,21));Check.Equal(5u,Count(guaranteed.Assets,30));Check.Equal(0u,guaranteed.Assets.TreasureGauge);
        }
        var independent=Plan(f,f.Assets,Rolls(0,0,0,999));Check.Equal(2u,independent.Results[0].Count);
        Check.Equal(5u,independent.Results[0].LimitedCount);Check.Equal(0u,independent.Assets.TreasureGauge);
        Check.Equal(0u,f.Assets.TreasureGauge);Check.Equal(20u,Count(await f.Store.ReadAssetsAsync(f.Account,default),490708135));
    }
    private static async Task Ten()
    {
        var f=await Create();var rolls=Enumerable.Repeat(0L,33).Concat(new long[]{999}).Concat(Enumerable.Repeat(99999L,9)).ToArray();
        var plan=Plan(f,f.Assets with {TreasureGauge=1000},Rolls(rolls),1,0);
        Check.Equal(10,plan.Results.Length);Check.Equal(1,plan.Results.Count(x=>x.ResultGrade>=2));Check.Equal((byte)2,plan.Results[0].ResultGrade);
        Check.Equal(6u,plan.Results[0].Count);Check.Equal(5u,plan.Results[0].LimitedCount);Check.Equal(5u,Count(plan.Assets,30));
        Check.Equal(18u,Count(plan.Assets,21));Check.Equal(6u,Count(plan.Assets,22));Check.Equal(10u,Count(plan.Assets,490708135));Check.Equal(90u,plan.Assets.TreasureGauge);
        // With 900 energy the tenth draw reaches the limit. Always roll the last allowed value.
        var next=Plan(f,f.Assets with {TreasureGauge=900},Rolls(Enumerable.Repeat(0L,33).ToArray()),1,9);
        Check.True(next.Results.Take(9).All(row=>row.LimitedTemplateId==0));
        Check.Equal(30u,next.Results[9].LimitedTemplateId);Check.Equal(0u,next.Assets.TreasureGauge);
        Check.Equal(4u,next.Results[9].Count);
    }
    private static async Task Proof()
    {
        var f=await Create();var plan=Plan(f,f.Assets,Rolls(0,0,0,0));
        LocalAncientHeroLuckyBoxRules.ValidatePlan(f.Account,f.Assets,plan,new Towns());
        foreach(var bad in new[]{plan with {Assets=plan.Assets with {Gold=plan.Assets.Gold+1}},
            plan with {Assets=plan.Assets with {TreasureGauge=10}},plan with {Results=plan.Results.SetItem(0,plan.Results[0] with {LimitedCount=10})},
            plan with {Results=plan.Results.SetItem(0,plan.Results[0] with {Count=4})},plan with {Debits=[plan.Debits[0] with {Count=2}]},
            plan with {Character=plan.Character with {Level=23}}})
            Check.Throws<InvalidDataException>(()=>LocalAncientHeroLuckyBoxRules.ValidatePlan(f.Account,f.Assets,bad,new Towns()));
    }
    private static async Task Rejects()
    {
        var f=await Create();var before=f.Assets;string facts=f.Facts();int calls=0;long Draw(long maximum){calls++;return 0;}
        var source=LocalItemRules.All(before).Single(x=>x.Template.TemplateId==490708135);
        foreach(var altered in new[]{source with {Count=9},source with {Attributes=source.Attributes with {Locked=true}},
            source with {Attributes=source.Attributes with {ExpiresAt=DateTimeOffset.UtcNow.ToUnixTimeSeconds()-1}}})
        {
            var bad=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(x=>x.InstanceId==source.InstanceId?altered:x));
            Check.Throws<InvalidDataException>(()=>LocalAncientHeroLuckyBoxRules.Plan(f.Account,bad,Request(bad,1),new Catalog(),new Towns(),DateTimeOffset.UtcNow,Draw));
        }
        var outside=f.Account with {Selected=f.Account.Selected! with {Town=39,Area=0}};
        Check.Throws<InvalidDataException>(()=>LocalAncientHeroLuckyBoxRules.Plan(outside,before,Request(before),new Catalog(),new Towns(),DateTimeOffset.UtcNow,Draw));
        foreach(var invalid in new[]{Request(before) with {Mode=2},Request(before) with {SelectedBoxIndex=1},Request(before,1) with {SelectedBoxIndex=10}})
            Check.Throws<InvalidDataException>(()=>LocalAncientHeroLuckyBoxRules.Plan(f.Account,before,invalid,new Catalog(),new Towns(),DateTimeOffset.UtcNow,Draw));
        Check.Equal(0,calls);
        Check.Equal(facts,f.Facts());Check.Equal(20u,Count(await f.Store.ReadAssetsAsync(f.Account,default),490708135));
    }
    internal static async Task<QuestCinematicTests.Fixture> CreateFull()
    {
        var f=await Create();var before=f.Assets;
        var filled=before;
        for(uint id=50000;;id++)
            try{filled=LocalAssetMutations.PlanChange(f.Account,before,[],Enumerable.Range(50000,(int)(id-49999))
                .Select(i=>LocalGiftBoxRules.Grant(Template((uint)i),1,DateTimeOffset.UtcNow)).ToImmutableArray(),new());}
            catch(InvalidDataException error) when(error.Message=="Asset destination category is full"){break;}
        using(var fill=await f.Store.PrepareGameplayChangeAsync(f.Account,before,f.Account.Selected!,filled,default))
        {fill.Commit();f.Account=fill.ProposedAccount;f.Assets=fill.ProposedAssets;}
        return f;
    }
    internal sealed class CommonCatalog:ILocalAncientHeroLuckyBoxCatalog
    {
        private static readonly LocalAncientHeroLuckyBoxDefinition Common=Definition with {Rewards=Definition.Rewards.SetItem(1,
            [new(Template(21) with {AccountCommonInventory=true,StackLimit=3},2,100000,0)])};
        public LocalAncientHeroLuckyBoxDefinition? FindLuckyBox(uint id)=>id==Common.Source.TemplateId?Common:null;
    }
    private static async Task FullBagCommon()
    {
        var f=await CreateFull();
        var plan=LocalAncientHeroLuckyBoxRules.Plan(f.Account,f.Assets,Request(f.Assets,1,9),new CommonCatalog(),new Towns(),DateTimeOffset.UtcNow,
            Rolls(Enumerable.Repeat(0L,33).Concat(Enumerable.Repeat(99999L,10)).ToArray()));
        uint ordinary=plan.Results.Where(x=>x.TemplateId==21).Aggregate(0u,(sum,x)=>sum+x.Count);
        Check.True(plan.Results.Any(x=>x.TemplateId==21&&x.Count>3));
        using(var write=await f.Store.PrepareAncientHeroLuckyBoxAsync(f.Account,f.Assets,plan,new Towns(),default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal(10u,Count(f.Assets,490708135));Check.Equal(0u,Count(f.Assets,21));
        var mailed=f.Account.Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Where(x=>x.Asset.Template.TemplateId==21).ToArray();
        Check.Equal(ordinary,mailed.Aggregate(0u,(sum,x)=>sum+x.Asset.Count));
        Check.True(mailed.All(x=>x.Asset.Count<=3&&x.Asset.Location==LocalItemRules.CommonInventoryLocation));
        var claimed=LocalMailboxRules.ClaimIntoInventory(f.Account,f.Assets,mailed.Select(x=>x.ClaimId).ToImmutableArray());
        var character=f.Account.Selected! with {Gameplay=f.Account.Selected.Gameplay with {Mailbox=claimed.Claim.Mailbox}};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,character,claimed.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;}
        var saved=await f.Store.ReadAssetsAsync(f.Account,default);Check.Equal(ordinary,Count(saved,21));
        Check.True(LocalItemRules.All(saved).Where(x=>x.Template.TemplateId==21).All(x=>x.Location==LocalItemRules.CommonInventoryLocation&&x.Count<=3));
    }
    private static async Task FullBag()
    {
        var f=await CreateFull();
        var plan=Plan(f,f.Assets,Rolls(0,0,0,99999));
        Check.Equal(19u,Count(plan.Assets,490708135));Check.Equal(0u,Count(plan.Assets,21));
        Check.Throws<InvalidDataException>(()=>LocalAncientHeroLuckyBoxRules.ValidatePlan(f.Account,f.Assets,plan with {Character=plan.Character with {Level=23}},new Towns()));
        using(var write=await f.Store.PrepareAncientHeroLuckyBoxAsync(f.Account,f.Assets,plan,new Towns(),default))
        {write.Commit();f.Account=write.ProposedAccount;}
        var reward=f.Account.Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset;
        Check.Equal(21u,reward.Template.TemplateId);Check.Equal(2u,reward.Count);
        Check.Equal(19u,Count(await f.Store.ReadAssetsAsync(f.Account,default),490708135));
    }
}
