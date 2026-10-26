using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class LocalDungeonPaidCardRewardCatalogTests
{
    internal static LocalItemTemplate GroupTemplate(uint id=222,uint limit=100)=>
        new(id,LocalItemKind.Stackable,9,64,ushort.MaxValue,limit,0,1,ushort.MaxValue,CommonHash);
    private static string GroupClear(string rows)=>Clear
        .Replace("`event` 1 200 10000 0","`event` 1 200 10000 100",StringComparison.Ordinal)
        .Replace("1234 10000 1",rows,StringComparison.Ordinal);
    internal static LocalDungeonPaidCardRewardCatalog GroupCatalog(LocalDungeonDefinition definition,uint id=222,uint count=5,uint limit=100)
    {
        string clear=GroupClear($"{id} 10 {count}");
        var groups=LocalDungeonPaidCardGroupSource.Parse(clear,ClearHash,[(definition.Id,"",CommonHash)],[GroupTemplate(id,limit)]);
        return LocalDungeonPaidCardRewardCatalog.ParseNative(Common,clear,CommonHash,ClearHash,[Candidate()],[definition],groups:groups);
    }
    private static Task NormalPaidProfile()
    {
        var definition=Definition();var run=Run(definition);
        // This entry has no event owner. default is the free row; event is
        // the ordinary paid row in the pinned caller, despite its name.
        string paid=Clear.Replace("`default` 1 200 9000 100","`default` 1 200 0 0",StringComparison.Ordinal);
        var enabled=Catalog(definition,[Candidate()],clear:paid);
        Check.Equal(0U,enabled.Profiles["default"].Single().Probability);
        Check.Equal(10000U,enabled.Profiles["event"].Single().Probability);
        Check.True(enabled.Plan(run,12).UnavailableReason is null);
        string freeOnly=paid.Replace("`default` 1 200 0 0","`default` 1 200 10000 0",StringComparison.Ordinal)
            .Replace("`event` 1 200 10000 0","`event` 1 200 0 0",StringComparison.Ordinal);
        NoCharge(Catalog(definition,[Candidate()],clear:freeOnly).Plan(run,12),"paid-card-not-created");
        NoCharge(Catalog(definition,[Candidate()],clear:paid.Replace("`event` 1 200 10000 0","",StringComparison.Ordinal))
            .Plan(run,12),"paid-card-profile-unavailable:event");
        return Task.CompletedTask;
    }
    private static Task NormalPaidGroups()
    {
        const string rows="222 2 1 222 3 5 333 5 2";
        var definition=Definition();string clear=GroupClear(rows);
        var source=LocalDungeonPaidCardGroupSource.Parse(clear,ClearHash,[(definition.Id,"",CommonHash)],[GroupTemplate()]);
        Check.Equal(1,source.GroupCount);Check.Equal(1,source.TemplateCount);
        for(ulong pick=0;pick<10;pick++)
        {
            int draws=0;ulong position=pick;
            var selected=source.Select(3,100,total=>{draws++;Check.Equal(10UL,total);return position;},out string reason);
            Check.Equal(1,draws);
            if(pick<5){Check.True(selected is not null);Check.Equal(222U,selected!.Template.TemplateId);Check.Equal(pick<2?1U:5U,selected.Quantity);Check.Equal("",reason);}
            else{Check.True(selected is null);Check.Equal("paid-card-group-item-unavailable",reason);}
        }
        Check.Throws<InvalidDataException>(()=>source.Select(3,100,total=>total,out _));
        Check.True(source.Select(3,999,_=>throw new Exception("Absent group must not draw"),out string absent) is null);
        Check.Equal("paid-card-group-absent",absent);
        Check.True(source.Select(4,100,_=>throw new Exception("Unknown dungeon must not draw"),out string unknown) is null);
        Check.Equal("paid-card-group-dungeon-unavailable",unknown);
        var special=LocalDungeonPaidCardGroupSource.Parse(clear,ClearHash,[(3U,"[dungeon type]\n`normal prey`",CommonHash)],[GroupTemplate()]);
        Check.True(special.Select(3,100,_=>throw new Exception("Dedicated context must not draw"),out string blocked) is null);
        Check.Equal("paid-card-group-dungeon-unavailable",blocked);Check.True(special.Hash!=source.Hash);
        var normal=LocalDungeonPaidCardGroupSource.Parse(clear,ClearHash,[(3U,"[dungeon type]\n`normal`",CommonHash)],[GroupTemplate()]);
        Check.Equal(1U,normal.Select(3,100,_=>0,out _)!.Quantity);
        var mismatch=LocalDungeonPaidCardGroupSource.Parse(clear.Replace("0 8\n[/reward dungeon type list]","8\n[/reward dungeon type list]",StringComparison.Ordinal),
            ClearHash,[(3U,"",CommonHash)],[GroupTemplate()]);
        Check.True(mismatch.Select(3,100,_=>throw new Exception("Type mismatch must not draw"),out _) is null);
        Check.True(source.Hash!=LocalDungeonPaidCardGroupSource.Parse(GroupClear(rows.Replace("222 3 5","222 3 6",StringComparison.Ordinal)),
            ClearHash,[(3U,"",CommonHash)],[GroupTemplate()]).Hash);
        Check.Throws<InvalidDataException>(()=>LocalDungeonPaidCardGroupSource.Parse(clear,"",[(3U,"",CommonHash)],[GroupTemplate()]));
        Check.Throws<InvalidDataException>(()=>LocalDungeonPaidCardGroupSource.Parse(clear,ClearHash,[(3U,"",CommonHash),(3U,"",CommonHash)],[GroupTemplate()]));
        Check.Throws<InvalidDataException>(()=>LocalDungeonPaidCardGroupSource.Parse(clear,ClearHash,[(3U,"",CommonHash)],[GroupTemplate(444)]));

        // A group is selected after the creation gate, before generic category
        // and rarity pools. Missing weighted outcomes are never redrawn.
        clear=clear.Replace("[drop item type prob]\n0 10000 0 0","[drop item type prob]\n0 0 0 0",StringComparison.Ordinal);
        var catalog=LocalDungeonPaidCardRewardCatalog.ParseNative(Common,clear,CommonHash,ClearHash,[Candidate()],[definition],groups:source);
        int small=0,large=0,unavailable=0;
        for(uint seed=0;seed<128;seed++)
        {
            var run=Run(definition,seed:seed);var plan=catalog.Plan(run,12);
            if(plan.UnavailableReason is null)
            {
                Check.Equal(LocalDungeonSettlementRules.GroupPaidPolicy,plan.Policy);Check.Equal(2620U,plan.Cost);Check.Equal(0U,plan.Gold);Check.True(!plan.Surprise);
                var item=plan.Items.Single();Check.Equal(222U,item.Template.TemplateId);
                if(item.Count==1)small++;else{Check.Equal(5U,item.Count);large++;}
                Check.Equal(0U,item.Attributes.QualitySeed);Check.Equal((ushort)0,item.Attributes.Durability);Check.Equal(119,item.Raw119.Length);
            }
            else{NoCharge(plan,"paid-card-group-item-unavailable");unavailable++;}
            LocalDungeonSettlementRules.ValidatePaidPlan(plan);
            Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(catalog.Plan(run,12)));
        }
        Check.True(small>0&&large>0&&unavailable>0);
        var miss=LocalDungeonPaidCardRewardCatalog.ParseNative(Common,clear.Replace("`event` 1 200 10000 100","`event` 1 200 0 100",StringComparison.Ordinal),
            CommonHash,ClearHash,[Candidate()],[definition],groups:source);
        NoCharge(miss.Plan(Run(definition),12),"paid-card-not-created");
        return Task.CompletedTask;
    }
    private static Task NormalPaidGroupQualification()
    {
        var definition=Definition();var plan=GroupCatalog(definition).Plan(Run(definition),12);
        Check.Equal(5U,plan.Items.Single().Count);LocalDungeonSettlementRules.ValidatePaidPlan(plan);
        foreach(string policy in new[]{plan.Policy,"LocalMemoryLandResourcePremium/v1;ordinary="+plan.Policy,
            LocalDungeonSettlementRules.ChallengePremiumPolicyPrefix+"/100000214/1;ordinary="+plan.Policy})
            LocalDungeonSettlementRules.ValidatePaidPlan(plan with {Policy=policy});
        var item=plan.Items.Single();
        foreach(var bad in new[]{plan with {Policy="unknown;ordinary="+plan.Policy},plan with {Surprise=true},plan with {Gold=1},
            plan with {Items=[item with {StackCount=0}]},plan with {Items=[item with {StackCount=1000001}]},
            plan with {Items=[item with {Attributes=item.Attributes with {QualitySeed=1}}]},plan with {Items=[item,item]}})
            Check.Throws<InvalidDataException>(()=>LocalDungeonSettlementRules.ValidatePaidPlan(bad));
        return Task.CompletedTask;
    }
}
