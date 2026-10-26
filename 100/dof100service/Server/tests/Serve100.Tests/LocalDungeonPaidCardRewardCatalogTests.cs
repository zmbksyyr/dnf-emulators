using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonPaidCardRewardCatalogTests
{
    private const string CommonHash="AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string ClearHash="BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
    private static readonly Guid RunId=Guid.Parse("12345678-1234-5678-90ab-1234567890ab");
    private static readonly string Common="[gold drop ref table]\n"+string.Join(' ',Enumerable.Range(1,100).Select(level=>$"{level} 100 0"));
    private static readonly string Clear="""
        [drop prob count]
        1
        [drop prob]
        `event` 1 200 10000 0 `default` 1 200 9000 100
        [/drop prob]
        [drop item type prob]
        0 10000 0 0
        [dungeon difficulty drop bonusrate]
        0 0 0 0 0
        [basis of rarity dicision]
        1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004
        [gold card create rate]
        1
        [gold card cost table]
        """+"\n"+string.Join(' ',Enumerable.Range(1,100).Select(level=>$"{level} {120*level-20}"))+"""

        [/gold card cost table]
        [item drop ref table]
        """+"\n"+string.Join(' ',Enumerable.Range(1,100).Select(level=>$"{level} 7 3"))+"""

        [gold card blank item]
        [/gold card blank item]
        [specific goldcard group]
        [reward group]
        100
        [reward dungeon type list]
        0 8
        [/reward dungeon type list]
        [reward item list]
        1234 10000 1
        [/reward item list]
        [/reward group]
        [/specific goldcard group]
        [cardslot specific reward table]
        [table]
        `fixture` `card 1` 1234 10000 1
        [/table]
        [/cardslot specific reward table]
        """;
    private const string Equipment="""
        [grade]
        22
        [rarity]
        0
        [creation rate]
        2
        [minimum level]
        20
        [equipment type]
        `[weapon]` 18
        [attach type]
        `[free]`
        [usable job]
        `[all]`
        [durability]
        45
        """;

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Normal paid card uses profile1 without active events and preserves missing-profile no-charge behavior",NormalPaidProfile);
        yield return("Normal paid goldcard group retains row weights repeated quantities and dungeon-type boundaries",NormalPaidGroups);
        yield return("Normal paid group acquisition validates quantity source decorators and complete item cores",NormalPaidGroupQualification);
        yield return("Paid card stackable and recipe categories retain separate pools frozen source qualification and no-charge misses",PaidStackableSelection);
        yield return("Paid card creature selection preserves both weighted memberships complete special source and type4 luck isolation",PaidArtifactSelection);
        yield return("Premium delegation preserves normal production owner and fixed material source through ordinary and challenge misses",PremiumDelegation);
        yield return("Paid card luck propagates through the production wrapper and retains specific and unsupported categories",PaidCardLuck);
        foreach(var row in FarmingPremiumCases())yield return row;
        yield return("Ghent premium source exact chance boundary booster weights prepared variants and legacy fallback",GhentPremiumPlan);
        yield return("Ghent premium source rejects malformed price probability booster lifecycle and instance qualification",GhentPremiumMalformed);
        yield return("Paid card resources reject incomplete levels malformed prices profiles and candidate identities",Malformed);
        yield return("Paid card drop-kind selects the dungeon item source before random probability and retains empty outcomes",SpecificKind);
        yield return("Paid specific item freezes source identity durability and strict ordinary asset qualification",SpecificQualification);
        yield return("Paid card deterministic weighted plan creates one ordinary item without extra gold or event blank bonus",StablePlan);
        yield return("Paid card five PVF difficulty bonuses add after creation scaling without changing profiles or charging misses",DifficultyBonus);
        yield return("Card creation truncation removes fractional paid-card chance without charging misses",CreationTruncation);
        yield return("Paid card fixed-10000 categories retain uncovered and excess probability without charge or reroll",ItemTypeSelection);
        yield return("Paid card unsupported empty and creation failures keep original weights and never charge or reroll",Unavailable);
        yield return("Paid card identity preserves all profiles special fields byte hashes and prepared run boundaries",Identity);
        yield return("Paid card initial durability freezes the PVF creation result and leaves price and ownership intact",InitialDurability);
        yield return("Paid card PVF grade window includes the lower edge excludes the upper edge and preserves higher wear requirements",EquipmentWindow);
        yield return("Paid card dungeon basis selects native high-level price profile and equipment window",DungeonBasisLevel);
    }
    private static LocalDungeonDefinition Definition(string hash=CommonHash)
    {
        var room=new LocalDungeonRoom(0,0,100,[new(1,5,3)]);
        return new(3,1,0,0,0,room){Rooms=[room],ResourceHash=hash};
    }
    private static LocalDungeonState Run(LocalDungeonDefinition definition,byte level=22,uint seed=0)=>new(Guid.NewGuid(),1,1,
        LocalDungeonPhase.Ready,2,[3],definition,seed){RunId=RunId,RewardLevel=level,DungeonCleared=true};
    private static LocalDungeonDropCandidate Candidate(uint id=10,string script=Equipment)=>LocalDungeonDropCatalog.ParseEquipment(id,script,CommonHash);
    private static LocalDungeonPaidCardRewardCatalog Catalog(LocalDungeonDefinition definition,IEnumerable<LocalDungeonDropCandidate> candidates,
        string common="",string clear="")=>LocalDungeonPaidCardRewardCatalog.Parse(common.Length==0?Common:common,clear.Length==0?Clear:clear,CommonHash,ClearHash,candidates,[definition]);
    private static Task DungeonBasisLevel()
    {
        var definition=Definition() with {BasisLevel=135};
        string common="[gold drop ref table]\n"+string.Join(' ',Enumerable.Range(1,135).Select(level=>$"{level} 100 0"));
        string clear=Clear.Replace("`event` 1 200 10000 0","`event` 1 100 0 0 101 200 10000 0",StringComparison.Ordinal)
            .Replace("[drop prob count]\n1","[drop prob count]\n2",StringComparison.Ordinal)
            .Replace("`default` 1 200 9000 100","`default` 1 100 9000 100 101 200 9000 100",StringComparison.Ordinal)
            .Replace(string.Join(' ',Enumerable.Range(1,100).Select(level=>$"{level} {120*level-20}")),
                string.Join(' ',Enumerable.Range(1,135).Select(level=>$"{level} {120*level-20}")),StringComparison.Ordinal)
            .Replace(string.Join(' ',Enumerable.Range(1,100).Select(level=>$"{level} 7 3")),
                string.Join(' ',Enumerable.Range(1,135).Select(level=>$"{level} {(level==135?113:7)} 3")),StringComparison.Ordinal);
        var catalog=Catalog(definition,[Candidate()],common,clear);
        var low=Run(definition,1);var high=low with {RewardLevel=100};
        var plan=catalog.Plan(low,12);
        Check.True(plan.UnavailableReason is null);Check.Equal(16180U,plan.Cost);
        Check.Equal(10U,plan.Items.Single().Template.TemplateId);
        Check.Equal(new LocalDungeonPaidCardPoolInfo(1,2,1,0),catalog.PoolInfo(135,0));
        Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(catalog.Plan(high,12)));
        Check.Equal((byte)100,high.RewardLevel);
        Check.Throws<InvalidDataException>(()=>_ = catalog.Price(136));
        var absent=clear.Replace("135 113 3","136 113 3",StringComparison.Ordinal);
        Check.Throws<InvalidDataException>(()=>Catalog(definition,[Candidate()],common,absent));
        Check.Throws<InvalidDataException>(()=>Catalog(definition,[Candidate()],common,
            clear.Replace("101 200 10000 0","101 134 10000 0",StringComparison.Ordinal)));
        return Task.CompletedTask;
    }
    private static Task DifficultyBonus()
    {
        const string tag="[dungeon difficulty drop bonusrate]\n";
        var definition=Definition() with {SelectableDifficulties=[0,1,2,3,4]};
        string source=Clear.Replace(tag+"0 0 0 0 0",tag+"0 600 1000 1400 1200",StringComparison.Ordinal)
            .Replace("`event` 1 200 10000 0","`event` 1 200 8000 0",StringComparison.Ordinal)
            .Replace("[gold card create rate]\n1","[gold card create rate]\n0.25",StringComparison.Ordinal);
        LocalDungeonPaidCardRewardCatalog With(string text)=>Catalog(definition,[Candidate()],clear:text);
        var catalog=With(source);
        // 8000 * .25 = 2000, then add the selected PVF difficulty slot.
        ulong[] thresholds=[20000000,26000000,30000000,34000000,32000000];
        for(byte difficulty=0;difficulty<5;difficulty++)
        {
            int granted=0,empty=0;
            for(uint seed=0;seed<256;seed++)
            {
                var run=Run(definition with {Difficulty=difficulty},seed:seed);
                var plan=catalog.Plan(run,12);
                bool expected=ReferenceDraw(run,12,catalog.Hash,0,100000000)<thresholds[difficulty];
                Check.True(expected==(plan.UnavailableReason is null),"Paid card must add its PVF difficulty slot after creation scaling");
                if(expected){granted++;Check.Equal(10U,plan.Items.Single().Template.TemplateId);Check.Equal(2620U,plan.Cost);}
                else{empty++;Check.Equal("paid-card-not-created",plan.UnavailableReason!);Check.Equal(0U,plan.Cost);Check.True(plan.Items.IsDefaultOrEmpty);}
                LocalDungeonSettlementRules.ValidatePaidPlan(plan);
                if(seed==0)Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(catalog.Plan(run,12)));
            }
            Check.True(granted>0&&empty>0);
        }
        var zero=source.Replace("`event` 1 200 8000 0","`event` 1 200 0 0",StringComparison.Ordinal);
        var guaranteed=With(zero.Replace("0 600 1000 1400 1200","0 10000 1000 1400 1200",StringComparison.Ordinal));
        Check.True(guaranteed.Plan(Run(definition with {Difficulty=1}),12).UnavailableReason is null);
        var capped=With(source.Replace("0 600 1000 1400 1200","0 79228162514264337593543950335 1000 1400 1200",StringComparison.Ordinal));
        Check.True(capped.Plan(Run(definition with {Difficulty=1}),12).UnavailableReason is null);
        Check.True(catalog.Hash!=With(source.Replace("0 600 1000 1400 1200","0 601 1000 1400 1200",StringComparison.Ordinal)).Hash);
        foreach(string bad in new[]{"0 1 2 3","0 1 2 3 4 5","0 -1 2 3 4","0 NaN 2 3 4"})
            Check.Throws<InvalidDataException>(()=>With(source.Replace("0 600 1000 1400 1200",bad,StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>With(source.Replace(tag+"0 600 1000 1400 1200\n","",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>catalog.Plan(Run(definition with {Difficulty=5}),12));
        return Task.CompletedTask;
    }
    private static Task CreationTruncation()
    {
        var definition=Definition() with {SelectableDifficulties=[0,1]};
        string source=Clear.Replace("`event` 1 200 10000 0","`event` 1 200 9999 0",StringComparison.Ordinal)
            .Replace("[gold card create rate]\n1","[gold card create rate]\n0.5",StringComparison.Ordinal)
            .Replace("[dungeon difficulty drop bonusrate]\n0 0 0 0 0","[dungeon difficulty drop bonusrate]\n0 1 0 0 0",StringComparison.Ordinal);
        var catalog=Catalog(definition,[Candidate()],clear:source);var run=Run(definition);
        // floor(9999 * .5)=4999 points: the half-point interval is a miss.
        // Keep the existing composite draw domain; only the source threshold changes.
        uint? boundarySeed=null;
        for(uint seed=0;seed<500000;seed++)
        {
            ulong position=ReferenceDraw(run with {Seed=seed},12,catalog.Hash,0,100000000);
            if(position>=49990000&&position<49995000){boundarySeed=seed;break;}
        }
        Check.True(boundarySeed is not null,"Independent fractional-boundary sample must exist");
        var selected=run with {Seed=boundarySeed!.Value};var empty=catalog.Plan(selected,12);
        Check.Equal("paid-card-not-created",empty.UnavailableReason!);Check.Equal(0U,empty.Cost);
        Check.Equal(0U,empty.Gold);Check.True(empty.Items.IsDefaultOrEmpty);
        LocalDungeonSettlementRules.ValidatePaidPlan(empty);
        Check.Equal(JsonSerializer.Serialize(empty),JsonSerializer.Serialize(catalog.Plan(selected,12)));
        var added=catalog.Plan(selected with {Definition=definition with {Difficulty=1}},12);
        Check.True(added.UnavailableReason is null);Check.Equal(2620U,added.Cost);
        Check.Equal(10U,added.Items.Single().Template.TemplateId);
        return Task.CompletedTask;
    }
    private static Task Malformed()
    {
        var definition=Definition();var candidate=Candidate();
        foreach(string common in new[]{Common.Replace("22 100 0",""),Common.Replace("22 100 0","22 100"),Common.Replace("22 100 0","22 0 0"),
            Common.Replace("22 100 0","22 100 100"),Common+"\n[gold drop ref table]\n22 100 0"})
            Check.Throws<InvalidDataException>(()=>Catalog(definition,[candidate],common:common));
        foreach(string clear in new[]{Clear.Replace("22 2620",""),Clear.Replace("22 2620","22 0"),Clear.Replace("22 2620","22 4294967296"),
            Clear.Replace("`event` 1 200 10000 0","`event` 2 200 10000 0"),Clear.Replace("`default` 1 200 9000 100","`default` 1 99 9000 100"),
            Clear.Replace("`default` 1 200 9000 100","`event` 1 200 9000 100"),Clear.Replace("1000000 1000000","1000000 1"),
            Clear.Replace("[gold card create rate]\n1","[gold card create rate]\n1.01"),Clear.Replace("[gold card create rate]\n1","[gold card create rate]\n0.00001"),
            Clear.Replace("1234 10000 1","1234 10000 0"),Clear+"\n[gold card cost table]\n22 2620"})
            Check.Throws<InvalidDataException>(()=>Catalog(definition,[candidate],clear:clear));
        Check.Throws<InvalidDataException>(()=>Catalog(definition,[]));Check.Throws<InvalidDataException>(()=>Catalog(definition,[candidate,candidate]));
        Check.Throws<InvalidDataException>(()=>Catalog(definition,[candidate with {Grade=103}]));
        Check.Throws<InvalidDataException>(()=>Catalog(definition,[candidate with {MinimumLevel=21}]));
        Check.Throws<InvalidDataException>(()=>LocalDungeonPaidCardRewardCatalog.Parse(Common,Clear,"",ClearHash,[candidate],[definition]));
        return Task.CompletedTask;
    }
    private static Task StablePlan()
    {
        var definition=Definition();var known=Candidate();var catalog=Catalog(definition,[known]);var run=Run(definition);
        Check.Equal(1,catalog.PoolCount);Check.Equal(0,catalog.UnsupportedCount);Check.Equal(2620U,catalog.Price(22));Check.Equal(11980U,catalog.Price(100));
        var plan=catalog.Plan(run,12);Check.Equal("LocalNormalPaid/v1",plan.Policy);Check.Equal(catalog.Hash,plan.ResourceHash);
        Check.True(plan.UnavailableReason is null);Check.Equal(2620U,plan.Cost);Check.Equal(0U,plan.Gold);Check.Equal(1,plan.Items.Length);
        var item=plan.Items.Single();Check.Equal(10U,item.Template.TemplateId);Check.Equal((ushort)45,item.Attributes.Durability);
        Check.Equal(119,item.Raw119.Length);Check.True(item.Raw119.All(value=>value==0));Check.True(item.Detail.IsEmpty&&!item.Detail.IsDefault);
        Check.True(item.Attributes.QualitySeed is >0 and <999999999);
        Check.Equal((uint)ReferenceDraw(run,12,catalog.Hash,4,999999998)+1,item.Attributes.QualitySeed);
        Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(catalog.Plan(run,12)));
        Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(Catalog(definition,[known]).Plan(run,12)));
        var sealedCatalog=Catalog(definition,[Candidate(script:Equipment.Replace("`[free]`","`[sealing]`"))]);
        var sealedPlan=sealedCatalog.Plan(run,12);var sealedItem=sealedPlan.Items.Single();
        Check.True(sealedItem.Template.InitialSealed);Check.Equal((byte)1,sealedItem.Attributes.Binding);
        Check.Equal((byte)1,sealedItem.Raw119[13]);LocalDungeonSettlementRules.ValidatePaidPlan(sealedPlan);
        Check.True(catalog.Hash!=sealedCatalog.Hash);
        return Task.CompletedTask;
    }
    private static Task ItemTypeSelection()
    {
        var definition=Definition();var known=Candidate();
        LocalDungeonPaidCardRewardCatalog With(string weights)=>Catalog(definition,[known],
            clear:Clear.Replace("0 10000 0 0",weights,StringComparison.Ordinal));
        foreach(var (weights,type) in new[]{("10000 0 0 0",1),("0 10000 0 0",2),("0 0 10000 0",3),("0 0 0 10000",4)})
        {
            var plan=With(weights).Plan(Run(definition),12);
            if(type==2){Check.True(plan.UnavailableReason is null);Check.Equal(10U,plan.Items.Single().Template.TemplateId);}
            else NoCharge(plan,"paid-card-unsupported-item-type:"+type);
            LocalDungeonSettlementRules.ValidatePaidPlan(plan);
        }
        NoCharge(With("0 0 0 0").Plan(Run(definition),12),"paid-card-empty-item-type-domain");
        // Expected intervals are independent of the production loop: type1
        // owns any unfilled tail and later columns cannot expand the domain.
        foreach(var (weights,first,last,fourthEnd) in new[]{("0 7000 0 3000",0UL,7000UL,10000UL),
            ("0 2500 0 2500",0UL,2500UL,5000UL),("2000 7000 0 3000",2000UL,9000UL,10000UL),
            ("0 15000 0 5000",0UL,10000UL,10000UL),("0 4294967295 0 4294967295",0UL,10000UL,10000UL)})
        {
            var catalog=With(weights);int ordinary=0,unavailable=0;
            for(uint seed=0;seed<256;seed++)
            {
                var run=Run(definition,seed:seed);var plan=catalog.Plan(run,12);
                ulong position=ReferenceDraw(run,12,catalog.Hash,1,10000);
                if(position>=first&&position<last)
                {ordinary++;Check.True(plan.UnavailableReason is null);Check.Equal(catalog.Price(22),plan.Cost);Check.Equal(10U,plan.Items.Single().Template.TemplateId);}
                else{unavailable++;NoCharge(plan,"paid-card-unsupported-item-type:"+(position>=last&&position<fourthEnd?4:1));}
                Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(catalog.Plan(run,12)));
            }
            Check.True(ordinary>0);
            Check.True(last-first==10000?unavailable==0:unavailable>0);
        }
        foreach(string malformed in new[]{"0 10000 0","0 10000 0 0 0","0 -1 0 0","0 4294967296 0 0"})
            Check.Throws<InvalidDataException>(()=>With(malformed));
        Check.Throws<InvalidDataException>(()=>Catalog(definition,[known],clear:
            Clear.Replace("[drop item type prob]\n0 10000 0 0\n","",StringComparison.Ordinal)));
        return Task.CompletedTask;
    }
    private static Task Unavailable()
    {
        var definition=Definition();var known=Candidate();var unsupported=Candidate(11,Equipment.Replace("[creation rate]\n2","[creation rate]\n8")+"\n[random option]\n1");
        var catalog=Catalog(definition,[known,unsupported]);Check.Equal(new LocalDungeonPaidCardPoolInfo(2,10,1,8),catalog.PoolInfo(22,0));
        int grants=0,rejections=0;
        for(uint seed=0;seed<64;seed++)
        {
            var run=Run(definition,seed:seed);var plan=catalog.Plan(run,12);
            if(ReferenceDraw(run,12,catalog.Hash,3,10)<2){grants++;Check.True(plan.UnavailableReason is null);Check.Equal(10U,plan.Items.Single().Template.TemplateId);}
            else{rejections++;NoCharge(plan,"paid-card-unsupported-instance:11");}
            Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(catalog.Plan(run,12)));
        }
        Check.True(grants>0&&rejections>0);
        foreach(var excluded in new[]{known with {Grade=26},known with {Grade=14},
            known with {Rarity=1},known with {CreationWeight=0}})
            NoCharge(Catalog(definition,[excluded]).Plan(Run(definition),12),"paid-card-empty-rarity-pool");
        NoCharge(Catalog(definition,[known],clear:Clear.Replace("[gold card create rate]\n1","[gold card create rate]\n0")).Plan(Run(definition),12),"paid-card-not-created");
        NoCharge(Catalog(definition,[known],clear:Clear.Replace("`event` 1 200 10000 0","`event` 1 200 10000 100")).Plan(Run(definition),12),"paid-card-group-source-unavailable");
        return Task.CompletedTask;
    }
    private static Task Identity()
    {
        var definition=Definition();var candidate=Candidate();var catalog=Catalog(definition,[candidate]);
        Check.Equal(100U,catalog.Profiles["default"].Single().SpecialGroup);
        Check.True(catalog.PreservedSpecialRules["cardslot specific reward table"].Contains("`fixture`"));
        foreach(string changed in new[]{Clear.Replace("9000 100","8999 100"),Clear.Replace("`fixture`","`other`"),
            Clear.Replace("[reward dungeon type list]\n0 8","[reward dungeon type list]\n0 9"),Clear+"\n[unused future rule]\n1"})
            Check.True(catalog.Hash!=Catalog(definition,[candidate],clear:changed).Hash);
        Check.True(catalog.Hash!=LocalDungeonPaidCardRewardCatalog.Parse(Common,Clear,ClearHash,CommonHash,[candidate],[definition]).Hash);
        Check.True(catalog.Hash!=Catalog(definition,[candidate with {Template=null}]).Hash);
        var run=Run(definition);
        foreach(var invalid in new[]{run with {RunId=Guid.Empty},run with {Definition=Definition(ClearHash)},run with {RewardLevel=101},
            run with {RewardLevel=0},run with {DungeonCleared=false},run with {Phase=LocalDungeonPhase.Loading}})
            Check.Throws<InvalidDataException>(()=>catalog.Plan(invalid,12));
        Check.Throws<InvalidDataException>(()=>catalog.Plan(run,0));Check.Throws<InvalidDataException>(()=>catalog.Price(101));
        return Task.CompletedTask;
    }
    private static Task EquipmentWindow()
    {
        var definition=Definition();var run=Run(definition);
        LocalDungeonDropCandidate Row(int grade,int minimum=20)=>Candidate(10,
            Equipment.Replace("[grade]\n22","[grade]\n"+grade,StringComparison.Ordinal)
                .Replace("[minimum level]\n20","[minimum level]\n"+minimum,StringComparison.Ordinal));
        foreach(var row in new[]{Row(15),Row(24),Row(22,99)})
        {
            var plan=Catalog(definition,[row]).Plan(run,12);
            Check.True(plan.UnavailableReason is null);Check.Equal(1,plan.Items.Length);
            Check.Equal(row.MinimumLevel,plan.Items.Single().Template.MinimumLevel);
            LocalDungeonSettlementRules.ValidatePaidPlan(plan);
        }
        foreach(var row in new[]{Row(14),Row(25),Row(26),Row(22) with {CreationWeight=0}})
            NoCharge(Catalog(definition,[row]).Plan(run,12),"paid-card-empty-rarity-pool");
        return Task.CompletedTask;
    }
    private static void NoCharge(LocalDungeonPaidCardRewardPlan plan,string reason)
    {Check.Equal(reason,plan.UnavailableReason);Check.Equal(0U,plan.Cost);Check.Equal(0U,plan.Gold);Check.True(plan.Items.IsEmpty&&!plan.Items.IsDefault);}

    // The actual resource owner supplies one already-open provider and ordinary template owner.
    // This verifies the frozen export and high-level pools without rescanning the PVF directory.
    public static void ActualResources(PvfResourceProvider provider,LocalPvfItemTemplates items,LocalDungeonCatalog dungeons)
    {
        var definitions=dungeons.PreparedDefinitions();var catalog=new LocalDungeonPaidCardRewardCatalog(provider,items);
        Check.Throws<InvalidOperationException>(()=>_ = catalog.Hash);Check.Equal(8055,catalog.Prepare(definitions));
        Check.Equal(8014,catalog.PoolCount-catalog.CreatureCandidateCount);Check.Equal(41,catalog.CreatureCandidateCount);Check.Equal(0,catalog.UnsupportedCount);
        Check.True(catalog.DropKindProbabilities.SequenceEqual(new uint[]{10000,0}));
        Check.True(catalog.DropItemTypeProbabilities.SequenceEqual(new uint[]{0,9500,0,500}));
        Check.Equal(8,catalog.Profiles.Count);Check.Equal(6,catalog.Profiles["default"].Length);
        Check.Equal(2,catalog.SpecificGroupCount);Check.Equal(2,catalog.SpecificGroupTemplateCount);
        Check.Equal(2620U,catalog.Price(22));Check.Equal(11980U,catalog.Price(100));Check.Equal(16180U,catalog.Price(135));Check.Equal(23980U,catalog.Price(200));
        // The pinned reference builds grade[15,25): exclude grade25 by its
        // source window, not by minimum wear level. Higher wear restrictions
        // on an in-window grade remain valid acquisition metadata.
        Check.Equal(new LocalDungeonPaidCardPoolInfo(130,65250,130,0),catalog.PoolInfo(22,0));
        var combined=catalog.PoolInfo(22,1);var creatures=catalog.CreaturePoolInfo(22,1);
        Check.Equal(new LocalDungeonPaidCardPoolInfo(130,63375,130,0),new(combined.Candidates-creatures.Candidates,
            combined.CreationWeight-creatures.CreationWeight,combined.Supported-creatures.Supported,combined.UnsupportedCreationWeight-creatures.UnsupportedCreationWeight));
        Check.True(creatures.Candidates>0);Check.Equal(0,catalog.CreaturePoolInfo(100,1).Candidates);
        Check.Equal(new LocalDungeonPaidCardPoolInfo(136,27200,136,0),catalog.PoolInfo(100,0));
        Check.Equal(new LocalDungeonPaidCardPoolInfo(137,20400,137,0),catalog.PoolInfo(100,1));
        for(int level=1;level<=200;level++){Check.Equal((uint)(120*level-20),catalog.Price((byte)level));for(int rarity=0;rarity<8;rarity++)_ = catalog.PoolInfo((byte)level,rarity);}
        var ordinary=definitions.First(row=>row.Id==3&&row.QuestConnections.IsEmpty);
        // The Gran-only resource fixture has no farming/quest owner. Verify
        // the135 plan here only when that real definition is in the caller's
        // prepared scope; the full-resource audit covers both real dungeons.
        foreach(var definition in new[]{ordinary}.Concat(definitions.Where(row=>row.Id==100000002&&row.Difficulty==0).Take(1)))
        {
            bool granted=false,otherType=false;
            for(uint seed=0;seed<256;seed++)
            {
                var run=Run(definition,100,seed);var plan=catalog.Plan(run,12);
                var normalized=run with {RewardLevel=definition.BasisLevel};
                Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(catalog.Plan(run,12)));
                if(ReferenceDraw(normalized,12,catalog.Hash,1,10000)>=9500)
                {otherType=true;Check.True(plan.Items.IsEmpty);if(plan.Artifact is null)NoCharge(plan,"paid-card-empty-rarity-pool");}
                else Check.True(plan.UnavailableReason!="paid-card-unsupported-item-type:4");
                if(plan.UnavailableReason is not null){Check.Equal(0U,plan.Cost);Check.Equal(0U,plan.Gold);Check.True(plan.Items.IsEmpty&&plan.Artifact is null);continue;}
                granted=true;Check.Equal(catalog.Price(definition.BasisLevel),plan.Cost);LocalDungeonSettlementRules.ValidatePaidPlan(plan);
                if(plan.Artifact is not null){Check.True(plan.Items.IsEmpty);Check.Equal(0U,plan.Gold);continue;}
                Check.Equal(1,plan.Items.Length);
                Check.Equal(0U,plan.Gold);
                var item=plan.Items.Single();Check.Equal(119,item.Raw119.Length);Check.True(item.Detail.IsEmpty);Check.True(LocalItemRules.ValidTemplate(item.Template));
            }
            Check.True(granted,"Actual prepared dungeon pool must produce a supported frozen reward");
            Check.True(otherType,"Actual PVF must exercise its creature selector, retaining no-charge outcomes for empty grade/rarity pools");
        }
        var actualLuck=LocalDungeonLuckParameters.Prepare(provider);
        var luckyCharacter=LocalDungeonCardRewardCatalogTests.LuckCharacter(99999,100);
        foreach(var definition in new[]{ordinary}.Concat(definitions.Where(row=>row.Id==100000002&&row.Difficulty==0).Take(1)))
        for(uint seed=0;seed<64;seed++)
        {
            var run=Run(definition,100,seed);var plain=catalog.Plan(run,12);var lucky=catalog.Plan(run,12,luckyCharacter,actualLuck);
            LocalDungeonSettlementRules.ValidatePaidPlan(lucky);
            Check.Equal(JsonSerializer.Serialize(plain),JsonSerializer.Serialize(lucky with {Luck=null}));
            Check.Equal(actualLuck.Hash,lucky.Luck!.Hash);Check.Equal(99999,lucky.Luck.Points);
        }
        string hash=catalog.Hash;Check.Equal(8055,catalog.Prepare(definitions));Check.Equal(hash,catalog.Hash);
    }
    // Challenge definitions are supplied by the mainline resource owner with
    // its prepared quest catalog; the Gran-only fixture has no farming gates.
    public static void ActualChallengeResources(PvfResourceProvider provider,LocalPvfItemTemplates items,
        IReadOnlyCollection<LocalDungeonDefinition> definitions,ILocalDungeonPaidCardRewardCatalog catalog)
    {
        var challenge=new LocalGhentPremiumCardRewardCatalog(provider,items,catalog,challengeOnly:true);
        Check.True(challenge.Prepare(definitions)>0,"Challenge premium card source must prepare its PVF reward containers");
        var ordinaryIds=new HashSet<uint>();
        foreach(var definition in definitions.Where(row=>row.Difficulty==0&&LocalDungeonSpecialRewardRules.Supported(row.Id)
            &&!LocalFarmingDungeonRules.Challenge(row.Id)).DistinctBy(row=>row.Id))
        {
            var run=Run(definition,100,17);
            Check.Equal(JsonSerializer.Serialize(catalog.Plan(run,12)),JsonSerializer.Serialize(challenge.Plan(run,12)));
            ordinaryIds.Add(definition.Id);
        }
        foreach(uint id in new[]{LocalDungeonSpecialRewardRules.Ghent,LocalDungeonSpecialRewardRules.MemoryLand,
            LocalDungeonSpecialRewardRules.MineOfAbyss,LocalDungeonSpecialRewardRules.CryptOfPain,LocalDungeonSpecialRewardRules.DarkTemple})
            Check.True(ordinaryIds.Contains(id),"The production owner must delegate every prepared ordinary farming dungeon");
        foreach(uint dungeon in LocalFarmingDungeonRules.ChallengeIds)
        {
            var baseDefinition=definitions.First(definition=>definition.Id==dungeon);
            foreach(ushort stage in new ushort[]{1,2})
            {
                var variant=baseDefinition with {Difficulty=4,ChallengeStage=stage};
                var run=Run(variant,100,(uint)stage);
                var plan=challenge.Plan(run,12);Check.True(plan.Policy.StartsWith(LocalGhentPremiumCardRewardCatalog.ChallengePolicyPrefix+"/"));
                if(plan.Surprise)Check.True(LocalDungeonSettlementRules.PremiumDungeonMatches(dungeon,plan));
            }
        }
    }
    // Independent BinaryWriter encoding of the documented run/seed/level/weight/hash domain.
    // Source weight decisions are checked from this draw, never from a production-created expected item.
    private static ulong ReferenceDraw(LocalDungeonState run,uint weightedKills,string hash,uint counter,ulong upper)
    {
        using var stream=new MemoryStream();using(var writer=new BinaryWriter(stream,Encoding.UTF8,true))
        {writer.Write(run.RunId.ToByteArray());writer.Write(run.Seed);writer.Write(run.RewardLevel);writer.Write(weightedKills);writer.Write(Convert.FromHexString(hash));}
        byte[] digest=SHA256.HashData(stream.ToArray()),input=new byte[36];digest.CopyTo(input,0);
        BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(32),counter);ulong sample=BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(input));
        Check.True(sample>=unchecked(0UL-upper)%upper,"Synthetic vectors must not require an additional rejection draw");return sample%upper;
    }
}
