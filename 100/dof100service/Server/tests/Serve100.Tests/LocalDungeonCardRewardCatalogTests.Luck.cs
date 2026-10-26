using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class LocalDungeonCardRewardCatalogTests
{
    internal sealed class CardLuckPolicy:ILocalDungeonLuckPolicy
    {
        public string Hash=>new('F',64);
        public int PointsPerFatigue=>0;
        public int PointsPerPlayInterval=>0;
        public int PlayIntervalMinutes=>1;
        public int LookupMultiplier(int points)=>points==0?0:40000;
        public int LookupRareDeduction(int level,int gap)=>level<100?4000:0;
    }
    internal static LocalCharacter LuckCharacter(int points,byte level=5)=>new LocalCharacter(1,0,"Luck",0,level,0,0,
        new(ImmutableDictionary<string,long>.Empty),0,0,0,0,0,0,CommonHash)
        {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {LuckPoints=points}}};
    private static Task FreeCardLuck()
    {
        const string bands="500000 900000 1000000 1000000";
        var rows=Enumerable.Range(0,3).Select(r=>LocalDungeonDropCatalog.ParseEquipment((uint)(10+r),
            Equipment.Replace("[rarity]\n0","[rarity]\n"+r,StringComparison.Ordinal),CommonHash)).ToImmutableArray();
        var catalog=LocalDungeonCardRewardCatalog.ParseNative(Common,
            EquipmentClear.Replace("1000000 1000000 1000000 1000000",bands,StringComparison.Ordinal),CommonHash,ClearHash,rows);
        var policy=new CardLuckPolicy();var low=LuckCharacter(0);var high=LuckCharacter(99999);
        int normal=0,lucky=0;
        for(uint seed=0;seed<512;seed++)
        {
            var run=Run(seed:seed) with {Visited=ImmutableHashSet.Create(((byte)0,(byte)0))};
            var a=catalog.Plan(run,12,0,low,policy);var b=catalog.Plan(run,12,0,high,policy);
            Check.Equal(a.Gold,b.Gold);LocalDungeonSettlementRules.ValidateFreePlan(a);LocalDungeonSettlementRules.ValidateFreePlan(b);
            int ar=a.Luck!.Items.Single().Rarity,br=b.Luck!.Items.Single().Rarity;
            Check.True(br>=ar);if(ar==2)normal++;if(br==2)lucky++;
            Check.Equal(JsonSerializer.Serialize(catalog.Plan(run,12).Items),JsonSerializer.Serialize(a.Items));
            Check.Equal(99999,b.Luck.Points);Check.Equal(40000,b.Luck.Multiplier);
        }
        Check.True(normal is >20 and <90&&lucky is >205 and <305&&lucky>normal*3);
        Check.Equal(99999,high.Gameplay.Progression.LuckPoints);
        // The actual PVF's rare2 interval is zero: luck does not invent it.
        var neutral=LocalDungeonCardRewardCatalog.ParseNative(Common,NativeClear.Replace("0 9500 0 500","0 10000 0 0",StringComparison.Ordinal),CommonHash,ClearHash,rows);
        for(uint seed=0;seed<64;seed++)
        {
            var run=Run(seed:seed) with {Visited=ImmutableHashSet.Create(((byte)0,(byte)0))};
            Check.Equal(JsonSerializer.Serialize(neutral.Plan(run,12,0,low,policy) with {Luck=null}),JsonSerializer.Serialize(neutral.Plan(run,12,0,high,policy) with {Luck=null}));
        }
        var equipment=rows[2];
        var source=LocalDungeonSpecificCardSource.Parse([(3U,"[item]\n12 100",CommonHash)],[equipment.Template!],[new(12,5,2)]);
        var specific=LocalDungeonCardRewardCatalog.ParseNative(Common,EquipmentClear.Replace("[drop kind prob]\n10000 0","[drop kind prob]\n0 10000",StringComparison.Ordinal),CommonHash,ClearHash,[],specificItems:source);
        var selected=specific.Plan(Run(),12,0,high,policy);Check.Equal(12U,selected.Items.Single().Template.TemplateId);
        Check.Equal(2,selected.Luck!.Items.Single().Rarity);Check.Equal(5,selected.Luck.Items.Single().Grade);
        Check.Throws<InvalidDataException>(()=>LocalDungeonCardLuckRules.Validate(selected.Luck with {Items=[]},selected.Items));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCardLuckRules.Validate(selected.Luck,[null!]));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCardLuckRules.Validate(selected.Luck,[selected.Items[0] with {Template=null!}]));
        var current=LuckCharacter(100000,100);
        var claim=LocalDungeonCardLuckRules.Claim(current,selected.Luck,selected.Items,policy);
        Check.Equal((byte)100,claim.Proof!.CharacterLevel);Check.Equal(0,claim.Proof.Debits.Single().Percent);
        Check.Equal(100000,claim.Proof.Before);Check.Equal(99999,claim.Character.Gameplay.Progression.LuckPoints);
        Check.True(ReferenceEquals(current,LocalDungeonCardLuckRules.Claim(current,null,selected.Items,null).Character));
        var material=SpecificMaterial();
        var materialSource=LocalDungeonSpecificCardSource.Parse([(3U,"[item]\n222 100",CommonHash)],[material]);
        var materialCatalog=LocalDungeonCardRewardCatalog.ParseNative(Common,
            EquipmentClear.Replace("[drop kind prob]\n10000 0","[drop kind prob]\n0 10000",StringComparison.Ordinal),CommonHash,ClearHash,[],specificItems:materialSource);
        var materialPlan=materialCatalog.Plan(Run(),12,0,current,policy);
        Check.Equal(222U,materialPlan.Items.Single().Template.TemplateId);Check.True(materialPlan.Luck!.Items.IsEmpty);
        Check.Equal(100000,LocalDungeonCardLuckRules.Claim(current,materialPlan.Luck,materialPlan.Items,policy).Character.Gameplay.Progression.LuckPoints);
        Check.Throws<InvalidDataException>(()=>LocalDungeonCardLuckRules.Claim(current,selected.Luck with {Hash=new('C',64)},selected.Items,policy));
        return Task.CompletedTask;
    }
}
