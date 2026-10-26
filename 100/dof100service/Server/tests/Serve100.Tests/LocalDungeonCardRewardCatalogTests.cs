using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonCardRewardCatalogTests
{
    private const string Common="""
        [gold drop ref table]
        1 40 0 5 200 13 200 400 0
        """;
    private const string Clear="""
        [dungeon difficulty gold drop bonusrate]
        1.02 1.3 1.4 1.6 2
        """;
    private const string NativeClear="""
        [drop prob count]
        1
        [drop prob]
        `default` 1 200 10000 0
        [/drop prob]
        [drop kind prob]
        10000 0
        [drop item type prob]
        0 9500 0 500
        [dungeon difficulty drop bonusrate]
        0 0 0 0 0
        [dungeon difficulty gold drop bonusrate]
        1.02 1.3 1.4 1.6 2
        [basis of rarity dicision]
        800000 999900 999900 1000000 1000001 1000002 1000003 1000004
        [item drop ref table]
        1 7 3
        [reward item rate per map max count]
        1 10000
        """;
    private const string CommonHash="AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string ClearHash="BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
    // Independent precomputed SHA256 vectors bind the complete resource identities,
    // every normalized table row, multiplier and declared policy, not just selected fields.
    private const string ExpectedHash="FE3F1BB8B6D82C8CD08C1B58697AA9D16EB428967DCF248C83AA6734995B481E";
    private const string ActualHash="0F21F1CE5C82D12D039D12C9D75092FF77F47DB1985D70D05F6FE084081E4276";
    private static readonly Guid RunId=Guid.Parse("12345678-1234-5678-90ab-1234567890ab");

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Free card honors all eight PVF rarity columns without downgrading unsupported instances or inventing missing profiles",FullRarityDomain);
        yield return("Free card stackable and recipe categories retain overlapping source weights one-count cores and no equipment luck",FreeStackableSelection);
        yield return("Free card creature category retains both equipment memberships complete artifact source and unavailable weights",FreeArtifactSelection);
        yield return("Free card luck uses shared PVF rarity arithmetic without preview debit and preserves neutral and specific pools",FreeCardLuck);
        yield return("Native free zero gold preserves empty and equipment outcomes and rejects malformed or legacy zero sources",ZeroGoldResults);
        yield return("Card gold strict level rows and normal multiplier reject malformed resources",Malformed);
        yield return("Card gold independent gold rounding and SHA variance vectors remain stable on retry",StablePlan);
        yield return("Card gold reference stages preserve base and half truncation before float weights",GoldStages);
        yield return("Card gold reads PVF rank bonuses and the default solo rate without altering rank RNG",RankBonuses);
        yield return("Card gold rank and solo sources reject malformed or incomplete rows",MalformedRankBonuses);
        yield return("Card gold rejects incomplete runs missing weights unsupported levels and wallet overflow",RejectedPlans);
        yield return("Card gold rule identity binds raw resources all rows and declared normal policy",Identity);
        yield return("Native card selectors are frozen into the prepared identity",NativeSelectors);
        yield return("Free card specific source uses dungeon item percentages with empty and unavailable outcomes",SpecificItemSource);
        yield return("Free card drop-kind selects random or specific rewards without renormalization or reroll",DropKindSelection);
        yield return("Free card dungeon basis selects both gold and equipment independently of character level",DungeonBasisLevel);
        yield return("Free card five PVF difficulty bonuses add after exploration and clamp before the item draw",DifficultyBonus);
        yield return("Card creation truncation removes fractional free-card chance before difficulty points",CreationTruncation);
        yield return("Free card zero map-rate bypass preserves base chance and partial exploration",MapRateSentinel);
        yield return("Free card fixed-10000 categories preserve uncovered and excess probability without reroll",ItemTypeSelection);
        yield return("Free card misses and unsupported equipment cannot activate event gold-card blank rewards",UnsupportedEquipment);
        yield return("Free card identity binds equipment support and canonical candidate order",EquipmentIdentity);
        yield return("Free card initial durability freezes the PVF creation result without random reinforcement or red letters",InitialDurability);
        yield return("Free card PVF grade window includes the lower edge and excludes the upper edge without a wear-level gate or fallback",EquipmentWindow);
    }
    private static LocalDungeonCardRewardCatalog Catalog(string common=Common,string clear=Clear)
        =>LocalDungeonCardRewardCatalog.Parse(common,clear,CommonHash,ClearHash);
    private static LocalDungeonState Run(byte level=5,uint seed=0)
    {
        var room=new LocalDungeonRoom(0,0,100,[new(1,5,3)]);
        var definition=new LocalDungeonDefinition(3,1,0,0,0,room){Rooms=[room],ResourceHash=CommonHash};
        return new(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,2,[3],definition,seed)
            {RunId=RunId,RewardLevel=level,DungeonCleared=true};
    }
    private static Task Malformed()
    {
        foreach(string common in new[]{"",Common+"\n[gold drop ref table]\n2 20 0",Common.Replace("5 200 13","5 200"),
            Common.Replace("5 200 13","1 200 13"),Common.Replace("5 200 13","0 200 13"),Common.Replace("5 200 13","256 200 13"),
            Common.Replace("5 200 13","5 0 13"),Common.Replace("5 200 13","5 -1 13"),Common.Replace("5 200 13","5 4294967296 13"),
            Common.Replace("5 200 13","5 200 -1"),Common.Replace("5 200 13","5 200 100"),Common.Replace("5 200 13","5 200 1.5")})
            Check.Throws<InvalidDataException>(()=>Catalog(common));
        foreach(string clear in new[]{"",Clear+"\n[dungeon difficulty gold drop bonusrate]\n1 1 1 1 1",
            Clear.Replace("1.02 1.3 1.4 1.6 2","1 1 1 1"),Clear.Replace("1.02 1.3 1.4 1.6 2","1 1 1 1 1 1"),
            Clear.Replace("1.02","0"),Clear.Replace("1.02","-1"),Clear.Replace("1.02","NaN"),Clear.Replace("1.02","1e2")})
            Check.Throws<InvalidDataException>(()=>Catalog(clear:clear));
        return Task.CompletedTask;
    }
    private static Task StablePlan()
    {
        var catalog=Catalog();Check.Equal(ExpectedHash,catalog.Hash);Check.Equal(3,catalog.Prepare());
        // floor(40*.175)=7; floor(7*10/2)*1.02 ->35; floor(35/2*1.02)=17.
        Check.Equal((uint)17,catalog.Plan(Run(1),10).Gold);
        Check.Equal((uint)36,catalog.Plan(Run(200),2).Gold);
        // Level5 staged amount is109; independent digest vectors select -2%, -12%, -1%.
        Check.Equal((uint)106,catalog.Plan(Run(seed:0),12).Gold);
        Check.Equal((uint)95,catalog.Plan(Run(seed:2),12).Gold);
        Check.Equal((uint)107,catalog.Plan(Run(seed:15),12).Gold);
        var run=Run();var plan=catalog.Plan(run,12);
        Check.Equal("LocalInheritedGold/v1",plan.Policy);Check.Equal(ExpectedHash,plan.ResourceHash);
        Check.Equal(plan,catalog.Plan(run,12));Check.Equal(plan,Catalog().Plan(run,12));
        var amounts=Enumerable.Range(0,64).Select(seed=>catalog.Plan(Run(seed:(uint)seed),12).Gold).ToArray();
        Check.True(amounts.All(gold=>gold is >=94 and <=123));Check.True(amounts.Distinct().Count()>1);
        return Task.CompletedTask;
    }
    private const string RankSource="[rank grade]\n99 90 80 60 50 30 20 10\n[/rank grade]";
    private const string RankBonusSource="[clear rank exp bonusrate]\n0.05 0.1 0.12 0.15 0.2";
    private static LocalDungeonCardRewardCatalog.RankParameters Rank(string rank=RankSource,string parameters=RankBonusSource)
        =>LocalDungeonCardRewardCatalog.RankParameters.Parse(rank,parameters,CommonHash,ClearHash);
    private static Task GoldStages()
    {
        var run=Run();
        var baseFloor=Catalog(Common.Replace("5 200 13","5 205 0",StringComparison.Ordinal),Clear.Replace("1.02","1",StringComparison.Ordinal));
        Check.Equal(87U,baseFloor.Plan(run,10).Gold);
        var halfFloor=Catalog(Common.Replace("5 200 13","5 200 0",StringComparison.Ordinal),Clear.Replace("1.02","2",StringComparison.Ordinal));
        Check.Equal(34U,halfFloor.Plan(run,1).Gold);
        return Task.CompletedTask;
    }
    private static Task RankBonuses()
    {
        var rank=Rank();
        var catalog=LocalDungeonCardRewardCatalog.ParseNative(Common.Replace("5 200 13","5 200 0",StringComparison.Ordinal),
            NativeClear.Replace("1.02 1.3 1.4 1.6 2","1 1 1 1 1",StringComparison.Ordinal),CommonHash,ClearHash,rank:rank);
        var run=Run();
        foreach(var (grade,gold,bonus) in new (byte,uint,decimal)[]{(0,105,0),(10,105,0),(20,105,0),(30,105,0),
            (50,115,.05m),(60,127,.1m),(80,131,.12m),(90,138,.15m),(99,151,.2m),(23,105,0),(75,105,0),(100,105,0),(128,105,0),(255,105,0)})
        {
            Check.Equal(bonus,rank.Bonus(grade));Check.Equal(gold,catalog.Plan(run,12,grade).Gold);
            Check.Equal(JsonSerializer.Serialize(catalog.Plan(run,12,grade)),JsonSerializer.Serialize(catalog.Plan(run,12,grade)));
        }
        Check.Equal(catalog.Plan(run,12,0),catalog.Plan(run,12));
        var equipment=LocalDungeonCardRewardCatalog.ParseNative(Common.Replace("5 200 13","5 200 0",StringComparison.Ordinal),
            EquipmentClear.Replace("1.02 1.3 1.4 1.6 2","1 1 1 1 1",StringComparison.Ordinal),CommonHash,ClearHash,[EquipmentRow()],rank);
        var visited=run with {Visited=ImmutableHashSet.Create(((byte)0,(byte)0))};
        var noBonus=equipment.Plan(visited,12,0);var bestRank=equipment.Plan(visited,12,99);
        Check.Equal(10U,noBonus.Items.Single().Template.TemplateId);
        Check.Equal(JsonSerializer.Serialize(noBonus.Items),JsonSerializer.Serialize(bestRank.Items));
        Check.Equal(105U,noBonus.Gold);Check.Equal(151U,bestRank.Gold);
        string party="\n[party member drop bonusrate]\n[dungeon type]\n-1 2 1.2 1.4 1.6\n[/dungeon type]\n[dungeon type]\n0 3 1.1 1.2 1.3\n[/dungeon type]\n[/party member drop bonusrate]";
        var solo=LocalDungeonCardRewardCatalog.ParseNative(Common.Replace("5 200 13","5 200 0",StringComparison.Ordinal),
            NativeClear.Replace("1.02 1.3 1.4 1.6 2","1 1 1 1 1",StringComparison.Ordinal)+party,CommonHash,ClearHash,rank:rank);
        Check.Equal(420U,solo.Plan(run,12,0).Gold);
        Check.True(solo.Hash!=catalog.Hash);
        var changed=Rank(parameters:RankBonusSource.Replace("0.2","0.3",StringComparison.Ordinal));
        Check.True(changed.Hash!=rank.Hash);Check.Equal(.3m,changed.Bonus(99));
        var lowercase=LocalDungeonCardRewardCatalog.RankParameters.Parse(RankSource,RankBonusSource,CommonHash.ToLowerInvariant(),ClearHash.ToLowerInvariant());
        Check.Equal(rank.Hash,lowercase.Hash);
        return Task.CompletedTask;
    }
    private static Task MalformedRankBonuses()
    {
        foreach(string source in new[]{"",RankSource.Replace("99 90 80 60 50 30 20 10","99 90 80 60",StringComparison.Ordinal),
            RankSource.Replace("90 80","90 90",StringComparison.Ordinal),RankSource.Replace("99 90","90 99",StringComparison.Ordinal),
            RankSource.Replace("99 90","256 90",StringComparison.Ordinal),RankSource.Replace("20 10","20 -1",StringComparison.Ordinal),
            RankSource.Replace("99 90 80 60 50 30 20 10","100 99 98 97 96 95 94 93 92 91 90",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>Rank(source));
        foreach(string source in new[]{"",RankBonusSource.Replace("0.2","",StringComparison.Ordinal),RankBonusSource+" 0.4",
            RankBonusSource.Replace("0.2","NaN",StringComparison.Ordinal),RankBonusSource.Replace("0.2","-1",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>Rank(parameters:source));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCardRewardCatalog.RankParameters.Parse(RankSource,RankBonusSource,CommonHash[..63],ClearHash));
        foreach(string party in new[]{"[dungeon type]\n-1 1 1 1\n[/dungeon type]", "[dungeon type]\n0 1 1 1 1\n[/dungeon type]",
            "[dungeon type]\n-1 0 1 1 1\n[/dungeon type]", "[dungeon type]\n-1 1 1 1 1\n[/dungeon type]\n[dungeon type]\n-1 1 1 1 1\n[/dungeon type]"})
            Check.Throws<InvalidDataException>(()=>Catalog(clear:Clear+"\n[party member drop bonusrate]\n"+party+"\n[/party member drop bonusrate]"));
        return Task.CompletedTask;
    }
    private static Task RejectedPlans()
    {
        var catalog=Catalog();var run=Run();
        foreach(var invalid in new[]{LocalDungeonState.Empty,run with {RunId=Guid.Empty},run with {Definition=null},
            run with {Phase=LocalDungeonPhase.Loading},run with {DungeonCleared=false},run with {RewardLevel=0},run with {RewardLevel=2},run with {RewardLevel=201}})
            Check.Throws<InvalidDataException>(()=>catalog.Plan(invalid,12));
        Check.Throws<InvalidDataException>(()=>catalog.Plan(run with {Definition=run.Definition! with {Difficulty=2}},12));
        Check.Throws<InvalidDataException>(()=>catalog.Plan(run,0));
        Check.Throws<InvalidDataException>(()=>catalog.Plan(run,uint.MaxValue));
        Check.Throws<InvalidDataException>(()=>Catalog(Common.Replace("5 200 13","5 1 0")).Plan(run,1));
        Check.Throws<InvalidDataException>(()=>Catalog(clear:Clear.Replace("1.02","79228162514264337593543950335")).Plan(run,uint.MaxValue));
        return Task.CompletedTask;
    }
    private static Task Identity()
    {
        var catalog=Catalog();
        Check.Equal(ExpectedHash,LocalDungeonCardRewardCatalog.Parse(Common,Clear,CommonHash.ToLowerInvariant(),ClearHash.ToLowerInvariant()).Hash);
        Check.True(ExpectedHash!=LocalDungeonCardRewardCatalog.Parse(Common,Clear,ClearHash,CommonHash).Hash);
        Check.True(ExpectedHash!=Catalog(Common.Replace("200 400 0","200 401 0")).Hash);
        Check.True(ExpectedHash!=Catalog(clear:Clear.Replace("1.6","1.7")).Hash);
        Check.True(ExpectedHash!=Catalog(clear:Clear.Replace("1.02","1.03")).Hash);
        foreach(string bad in new[]{"",CommonHash[..63],new string('G',64)})
            Check.Throws<InvalidDataException>(()=>LocalDungeonCardRewardCatalog.Parse(Common,Clear,bad,ClearHash));
        Check.Equal((uint)17,catalog.Plan(Run(1),10).Gold);
        return Task.CompletedTask;
    }

    private static Task DungeonBasisLevel()
    {
        var catalog=EquipmentCatalog(EquipmentRow());
        var original=Run() with {Visited=ImmutableHashSet.Create(((byte)0,(byte)0))};
        var definition=original.Definition! with {BasisLevel=5,MinimumLevel=1};
        var low=original with {Definition=definition,RewardLevel=1};
        var high=low with {RewardLevel=100};
        var plan=catalog.Plan(low,12);
        Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(catalog.Plan(high,12)));
        Check.True(plan.Gold is >=94 and <=123);
        Check.Equal(10U,plan.Items.Single().Template.TemplateId);
        Check.Equal((byte)100,high.RewardLevel);
        Check.Throws<InvalidDataException>(()=>catalog.Plan(high with {Definition=definition with {BasisLevel=2}},12));
        // An older definition without a PVF basis still uses its frozen input.
        var legacy=high with {Definition=definition with {BasisLevel=0},RewardLevel=5};
        Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(catalog.Plan(legacy,12)));
        return Task.CompletedTask;
    }
    private static Task NativeSelectors()
    {
        var catalog=LocalDungeonCardRewardCatalog.ParseNative(Common,NativeClear,CommonHash,ClearHash);
        Check.True(catalog.DropKindProbabilities.SequenceEqual(new uint[]{10000,0}));
        Check.True(catalog.DropItemTypeProbabilities.SequenceEqual(new uint[]{0,9500,0,500}));
        var changed=LocalDungeonCardRewardCatalog.ParseNative(Common,
            NativeClear.Replace("0 9500 0 500","0 9000 0 1000",StringComparison.Ordinal),CommonHash,ClearHash);
        Check.True(catalog.Hash!=changed.Hash);
        return Task.CompletedTask;
    }

    private const string Equipment="""
        [grade]
        5
        [rarity]
        0
        [creation rate]
        2
        [minimum level]
        1
        [equipment type]
        `[weapon]` 18
        [attach type]
        `[free]`
        [usable job]
        `[all]`
        [durability]
        45
        """;
    private static string EquipmentClear=>NativeClear.Replace("800000 999900 999900 1000000","1000000 1000000 1000000 1000000",StringComparison.Ordinal)
        .Replace("0 9500 0 500","0 10000 0 0",StringComparison.Ordinal)
        .Replace("1 7 3","1 7 3\n5 7 3",StringComparison.Ordinal);
    private static LocalDungeonDropCandidate EquipmentRow(uint id=10)
        =>LocalDungeonDropCatalog.ParseEquipment(id,Equipment,CommonHash);
    private static LocalDungeonCardRewardCatalog EquipmentCatalog(params LocalDungeonDropCandidate[] rows)
        =>LocalDungeonCardRewardCatalog.ParseNative(Common,EquipmentClear,CommonHash,ClearHash,rows.ToImmutableArray());
    private static Task DifficultyBonus()
    {
        const string tag="[dungeon difficulty drop bonusrate]\n";
        var original=Run();var definition=original.Definition! with
        {SelectableDifficulties=[0,1,2,3,4],Rooms=[original.Definition!.Start,new(1,0,101,[])]};
        var run=original with {Definition=definition,Visited=ImmutableHashSet.Create(((byte)0,(byte)0))};
        string source=EquipmentClear.Replace(tag+"0 0 0 0 0",tag+"0 600 1000 1400 1200",StringComparison.Ordinal)
            .Replace("[reward item rate per map max count]\n1 10000","[reward item rate per map max count]\n2 4000",StringComparison.Ordinal);
        LocalDungeonCardRewardCatalog With(string text)=>LocalDungeonCardRewardCatalog.ParseNative(Common,text,CommonHash,ClearHash,[EquipmentRow()]);
        var catalog=With(source);
        // Base10000 * configured room rate .4 * exploration 1/2 = 2000.
        // Difficulty is additive AFTER exploration, not another multiplier.
        decimal[] thresholds=[2000,2600,3000,3400,3200];
        for(byte difficulty=0;difficulty<5;difficulty++)
        {
            int granted=0,empty=0;
            for(uint seed=0;seed<256;seed++)
            {
                var selected=run with {Seed=seed,Definition=definition with {Difficulty=difficulty}};
                var plan=catalog.Plan(selected,12);
                using var bytes=new MemoryStream();using(var writer=new BinaryWriter(bytes,System.Text.Encoding.UTF8,true))
                {writer.Write(selected.RunId.ToByteArray());writer.Write(seed);writer.Write(selected.RewardLevel);writer.Write(12U);
                    writer.Write(Convert.FromHexString(plan.ResourceHash));writer.Write(0U);}
                ulong position=BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(bytes.ToArray()))%10000;
                bool expected=position<thresholds[difficulty];
                Check.True(expected==!plan.Items.IsDefaultOrEmpty,"Free card must use its PVF difficulty slot after exploration");
                if(expected)granted++;else empty++;
                if(seed==0)Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(catalog.Plan(selected,12)));
            }
            Check.True(granted>0&&empty>0);
        }
        var zero=source.Replace("`default` 1 200 10000 0","`default` 1 200 0 0",StringComparison.Ordinal);
        var guaranteed=With(zero.Replace("0 600 1000 1400 1200","0 10000 1000 1400 1200",StringComparison.Ordinal));
        Check.Equal(10U,guaranteed.Plan(run with {Definition=definition with {Difficulty=1}},12).Items.Single().Template.TemplateId);
        var capped=With(source.Replace("0 600 1000 1400 1200","0 79228162514264337593543950335 1000 1400 1200",StringComparison.Ordinal));
        Check.Equal(10U,capped.Plan(run with {Definition=definition with {Difficulty=1}},12).Items.Single().Template.TemplateId);
        Check.True(catalog.Hash!=With(source.Replace("0 600 1000 1400 1200","0 601 1000 1400 1200",StringComparison.Ordinal)).Hash);
        foreach(string bad in new[]{"0 1 2 3","0 1 2 3 4 5","0 -1 2 3 4","0 NaN 2 3 4"})
            Check.Throws<InvalidDataException>(()=>With(source.Replace("0 600 1000 1400 1200",bad,StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>With(source.Replace(tag+"0 600 1000 1400 1200\n","",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>catalog.Plan(run with {Definition=definition with {Difficulty=5}},12));
        return Task.CompletedTask;
    }
    private static Task CreationTruncation()
    {
        var original=Run();var definition=original.Definition! with
        {SelectableDifficulties=[0,1],Rooms=[original.Definition!.Start,new(1,0,101,[])]};
        var run=original with {Definition=definition,Visited=ImmutableHashSet.Create(((byte)0,(byte)0))};
        string source=EquipmentClear.Replace("`default` 1 200 10000 0","`default` 1 200 9999 0",StringComparison.Ordinal)
            .Replace("[dungeon difficulty drop bonusrate]\n0 0 0 0 0","[dungeon difficulty drop bonusrate]\n0 1 0 0 0",StringComparison.Ordinal);
        var catalog=LocalDungeonCardRewardCatalog.ParseNative(Common,source,CommonHash,ClearHash,[EquipmentRow()]);
        // Hand-derived: floor(9999 * 1/2)=4999 points; difficulty1 adds1.
        // Each difficulty has its own rule hash and independent sample domain.
        for(byte difficulty=0;difficulty<=1;difficulty++)
        {
            var variant=run with {Definition=definition with {Difficulty=difficulty}};
            string hash=catalog.Plan(variant,12).ResourceHash;var seen=new HashSet<ulong>();
            for(uint seed=0;seed<500000&&seen.Count<3;seed++)
            {
                using var bytes=new MemoryStream();using(var writer=new BinaryWriter(bytes,System.Text.Encoding.UTF8,true))
                {writer.Write(run.RunId.ToByteArray());writer.Write(seed);writer.Write(run.RewardLevel);writer.Write(12U);
                    writer.Write(Convert.FromHexString(hash));writer.Write(0U);}
                ulong position=BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(bytes.ToArray()))%10000;
                if(position is <4998 or >5000||!seen.Add(position))continue;
                var selected=variant with {Seed=seed};var plan=catalog.Plan(selected,12);
                Check.True((position<(difficulty==0?4999UL:5000UL))==!plan.Items.IsDefaultOrEmpty,
                    $"Fractional exploration chance must be truncated; difficulty={difficulty}, position={position}");
                Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(catalog.Plan(selected,12)));
            }
            Check.Equal(3,seen.Count);
        }
        return Task.CompletedTask;
    }
    private static Task MapRateSentinel()
    {
        const string table="[reward item rate per map max count]\n";
        string zeroSource=EquipmentClear.Replace(table+"1 10000",table+"1 0",StringComparison.Ordinal);
        LocalDungeonCardRewardCatalog With(string source)=>LocalDungeonCardRewardCatalog.ParseNative(Common,source,CommonHash,ClearHash,[EquipmentRow()]);
        var zero=With(zeroSource);var full=Run() with {Visited=ImmutableHashSet.Create(((byte)0,(byte)0))};
        for(uint seed=0;seed<16;seed++)
            Check.Equal(10U,zero.Plan(full with {Seed=seed},12).Items.Single().Template.TemplateId);
        // A zero table entry bypasses only the additional multiplier. Visiting
        // one of two rooms must still leave exactly half of the base chance.
        var partial=full with {Definition=full.Definition! with {Rooms=[full.Definition!.Start,new(1,0,101,[])]}};
        foreach(string source in new[]{zeroSource.Replace(table+"1 0",table+"2 0",StringComparison.Ordinal),zeroSource})
        {
            var catalog=With(source);int granted=0,empty=0;
            for(uint seed=0;seed<64;seed++)
            {
                var run=partial with {Seed=seed};var plan=catalog.Plan(run,12);
                using var bytes=new MemoryStream();using(var writer=new BinaryWriter(bytes,System.Text.Encoding.UTF8,true))
                {writer.Write(run.RunId.ToByteArray());writer.Write(seed);writer.Write(run.RewardLevel);writer.Write(12U);
                    writer.Write(Convert.FromHexString(plan.ResourceHash));writer.Write(0U);}
                ulong position=BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(bytes.ToArray()))%10000;
                Check.True((position<5000)==!plan.Items.IsDefaultOrEmpty,"Zero or missing map-rate must preserve half exploration");
                if(plan.Items.IsDefaultOrEmpty)empty++;else granted++;
            }
            Check.True(granted>0&&empty>0);
        }
        // Bypassing a table multiplier must not manufacture a nonzero base.
        var noBase=With(zeroSource.Replace("`default` 1 200 10000 0","`default` 1 200 0 0",StringComparison.Ordinal));
        Check.True(noBase.Plan(full,12).Items.IsDefaultOrEmpty);
        Check.True(zero.Hash!=With(EquipmentClear).Hash);
        return Task.CompletedTask;
    }
    private static Task ItemTypeSelection()
    {
        var run=Run() with {Visited=ImmutableHashSet.Create(((byte)0,(byte)0))};
        string WithWeights(string weights)=>EquipmentClear.Replace("0 10000 0 0",weights,StringComparison.Ordinal)
            +"\n[gold card blank item]\n10000 222 3\n[/gold card blank item]";
        LocalDungeonCardRewardCatalog With(string weights)=>LocalDungeonCardRewardCatalog.ParseNative(Common,WithWeights(weights),
            CommonHash,ClearHash,[EquipmentRow()]);
        foreach(var (weights,ordinary) in new[]{("10000 0 0 0",false),("0 10000 0 0",true),
            ("0 0 10000 0",false),("0 0 0 10000",false),("0 0 0 0",false)})
        {
            var plan=With(weights).Plan(run,12);
            Check.True(ordinary==!plan.Items.IsDefaultOrEmpty,"An empty/unsupported type must not become equipment or a blank-card material");
            if(ordinary)Check.Equal(10U,plan.Items.Single().Template.TemplateId);
            Check.True(plan.Gold>0);LocalDungeonSettlementRules.ValidateFreePlan(plan);
        }
        // Independent intervals: incomplete totals leave a type1 tail; sums
        // above 10000 truncate later categories rather than renormalizing.
        foreach(var (weights,first,last) in new[]{("0 7000 0 3000",0UL,7000UL),
            ("0 2500 0 2500",0UL,2500UL),("2000 7000 0 3000",2000UL,9000UL),
            ("0 15000 0 5000",0UL,10000UL),("0 4294967295 0 4294967295",0UL,10000UL)})
        {
            var catalog=With(weights);int equipment=0,empty=0;
            for(uint seed=0;seed<256;seed++)
            {
                var selected=run with {Seed=seed};var plan=catalog.Plan(selected,12);
                // Independent serialization of the declared type-draw domain.
                using var bytes=new MemoryStream();using(var writer=new BinaryWriter(bytes,System.Text.Encoding.UTF8,true))
                {writer.Write(selected.RunId.ToByteArray());writer.Write(seed);writer.Write(selected.RewardLevel);writer.Write(12U);
                    writer.Write(Convert.FromHexString(plan.ResourceHash));writer.Write(5U);}
                ulong position=BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(bytes.ToArray()))%10000;
                if(position>=first&&position<last){equipment++;Check.Equal(10U,plan.Items.Single().Template.TemplateId);}
                else{empty++;Check.True(plan.Items.IsDefaultOrEmpty);}
                Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(catalog.Plan(selected,12)));
            }
            Check.True(equipment>0);
            Check.True(last-first==10000?empty==0:empty>0);
        }
        foreach(string malformed in new[]{"0 10000 0","0 10000 0 0 0","0 -1 0 0","0 4294967296 0 0"})
            Check.Throws<InvalidDataException>(()=>With(malformed));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCardRewardCatalog.ParseNative(Common,
            EquipmentClear.Replace("[drop item type prob]\n0 10000 0 0\n","",StringComparison.Ordinal),CommonHash,ClearHash,[EquipmentRow()]));
        return Task.CompletedTask;
    }
    private static Task UnsupportedEquipment()
    {
        var known=EquipmentRow();
        var unknown=LocalDungeonDropCatalog.ParseEquipment(11,Equipment.Replace("[creation rate]\n2","[creation rate]\n8",StringComparison.Ordinal)
            +"\n[random option]\n1",CommonHash);
        Check.True(unknown.Template is null);
        var catalog=EquipmentCatalog(known,unknown);int grants=0,empty=0;
        for(uint seed=0;seed<64;seed++)
        {
            var run=Run(seed:seed) with {Visited=ImmutableHashSet.Create(((byte)0,(byte)0))};
            var plan=catalog.Plan(run,12);
            // Independent digest construction chooses a position in the full
            // ten-unit source domain, including the unsupported eight units.
            using var bytes=new MemoryStream();using(var writer=new BinaryWriter(bytes,System.Text.Encoding.UTF8,true))
            {writer.Write(run.RunId.ToByteArray());writer.Write(seed);writer.Write(run.RewardLevel);writer.Write(12U);
                writer.Write(Convert.FromHexString(plan.ResourceHash));writer.Write(2U);}
            ulong draw=BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(bytes.ToArray()))%10;
            if(draw<2){grants++;Check.Equal(10U,plan.Items.Single().Template.TemplateId);}
            else{empty++;Check.True(plan.Items.IsDefaultOrEmpty,"Unsupported draw must not transfer its weight to supported equipment");}
            Check.True(plan.Gold>0);
            Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(catalog.Plan(run,12)));
        }
        Check.True(grants>0&&empty>0);
        string clear=EquipmentClear+"\n[gold card blank item]\n10000 222 3\n[/gold card blank item]";
        // The event-only row is deliberately not supplied as a prepared item.
        var unsupportedOnly=LocalDungeonCardRewardCatalog.ParseNative(Common,clear,CommonHash,ClearHash,[unknown]);
        var cleared=Run() with {Visited=ImmutableHashSet.Create(((byte)0,(byte)0))};
        Check.True(unsupportedOnly.Plan(cleared,12).Items.IsDefaultOrEmpty,
            "Unsupported equipment must not reroll into a configured blank-card material");
        var miss=LocalDungeonCardRewardCatalog.ParseNative(Common,clear.Replace("`default` 1 200 10000 0","`default` 1 200 0 0",StringComparison.Ordinal),
            CommonHash,ClearHash,[unknown]);
        var blankPlan=miss.Plan(cleared,12);Check.True(blankPlan.Items.IsDefaultOrEmpty);
        Check.True(blankPlan.Gold>0);LocalDungeonSettlementRules.ValidateFreePlan(blankPlan);
        var changedBlank=LocalDungeonCardRewardCatalog.ParseNative(Common,
            clear.Replace("10000 222 3","9999 222 3",StringComparison.Ordinal),CommonHash,ClearHash,[unknown]);
        Check.True(unsupportedOnly.Hash!=changedBlank.Hash);
        return Task.CompletedTask;
    }
    private static Task EquipmentIdentity()
    {
        var first=EquipmentRow();var second=EquipmentRow(11);
        var catalog=EquipmentCatalog(first,second);
        Check.Equal(catalog.Hash,EquipmentCatalog(second,first).Hash);
        var run=Run() with {Visited=ImmutableHashSet.Create(((byte)0,(byte)0))};
        Check.Equal(JsonSerializer.Serialize(catalog.Plan(run,12)),JsonSerializer.Serialize(EquipmentCatalog(second,first).Plan(run,12)));
        Check.True(catalog.Hash!=EquipmentCatalog(first,second with {CreationWeight=8}).Hash);
        Check.True(catalog.Hash!=EquipmentCatalog(first,second with {Template=null}).Hash,
            "Changing supported instance semantics must invalidate the frozen card plan");
        Check.True(catalog.Hash!=EquipmentCatalog(first,second with {DefinitionHash=new string('C',64)}).Hash);
        var sealedRow=LocalDungeonDropCatalog.ParseEquipment(10,Equipment.Replace("`[free]`","`[sealing]`"),CommonHash);
        var sealedCatalog=EquipmentCatalog(sealedRow);var sealedPlan=sealedCatalog.Plan(run,12);
        var item=sealedPlan.Items.Single();Check.True(item.Template.InitialSealed);
        Check.Equal((byte)1,item.Attributes.Binding);Check.Equal((byte)1,item.Raw119[13]);
        LocalDungeonSettlementRules.ValidateFreePlan(sealedPlan);
        Check.True(sealedCatalog.Hash!=EquipmentCatalog(first).Hash);
        return Task.CompletedTask;
    }

    private static Task EquipmentWindow()
    {
        var run=Run() with {Visited=ImmutableHashSet.Create(((byte)0,(byte)0))};
        string clear=EquipmentClear.Replace("5 7 3","5 2 3",StringComparison.Ordinal);
        LocalDungeonDropCandidate Row(int grade,int minimum=1)=>LocalDungeonDropCatalog.ParseEquipment(10,
            Equipment.Replace("[grade]\n5","[grade]\n"+grade,StringComparison.Ordinal)
                .Replace("[minimum level]\n1","[minimum level]\n"+minimum,StringComparison.Ordinal),CommonHash);
        LocalDungeonCardRewardCatalog With(LocalDungeonDropCandidate row)=>LocalDungeonCardRewardCatalog.ParseNative(Common,clear,CommonHash,ClearHash,[row]);
        foreach(var row in new[]{Row(3),Row(7),Row(5,9)})
        {
            var plan=With(row).Plan(run,12);var item=plan.Items.Single();
            Check.Equal(10U,item.Template.TemplateId);Check.Equal(row.MinimumLevel,item.Template.MinimumLevel);
            LocalDungeonSettlementRules.ValidateFreePlan(plan);
        }
        foreach(var row in new[]{Row(2),Row(8),Row(9),Row(5) with {CreationWeight=0}})
            Check.True(With(row).Plan(run,12).Items.IsDefaultOrEmpty);
        var zero=LocalDungeonCardRewardCatalog.ParseNative(Common,clear.Replace("5 2 3","5 0 0",StringComparison.Ordinal),CommonHash,ClearHash,[Row(5)]);
        Check.True(zero.Plan(run,12).Items.IsDefaultOrEmpty);
        // Level200 has a gold row but no PVF equipment window. It must not
        // silently acquire the historic hard-coded down7/up3 window.
        var missing=With(Row(199)).Plan(run with {RewardLevel=200},12);
        Check.True(missing.Gold>0&&missing.Items.IsDefaultOrEmpty);
        return Task.CompletedTask;
    }

    // Called by the Full resource case with its already-open shared provider.
    // No independent PVF load, runtime owner, player database or client is required.
    public static void ActualResources(PvfResourceProvider provider)
    {
        var catalog=new LocalDungeonCardRewardCatalog(provider);
        Check.Throws<InvalidOperationException>(()=>_ = catalog.Hash);
        Check.Throws<InvalidOperationException>(()=>catalog.Plan(Run(),12));
        Check.Equal("DD7A6F1AE456C832A0F0E391AB1FB0242AC513A0AD80559BAE49EC509839A5D4",provider.Probe("etc/itemdropinfo_common.etc").Sha256);
        Check.Equal("84F3144187DE2323CCD2CB64A5BA5FB8396E2645F7160B7AA9EE33804EFD169E",provider.Probe("etc/itemdropinfo_clearreward.etc").Sha256);
        Check.Equal(200,catalog.Prepare());Check.Equal(ActualHash,catalog.Hash);
        Check.Equal(200,catalog.Prepare());Check.Equal(ActualHash,catalog.Hash);
        var plan=catalog.Plan(Run(1),10);
        Check.True(plan.Gold is >=4 and <=5);Check.Equal(plan,catalog.Plan(Run(1),10));
        // The production owner also freezes the conventional equipment pool
        // and can carry a native free-card item without changing the legacy
        // gold-only fixture above.
        var items=new LocalPvfItemTemplates(provider);
        Check.Equal(0,LocalDungeonSpecificCardSource.Prepare(provider,items).DungeonCount);
        var native=new LocalDungeonCardRewardCatalog(provider,items);
        Check.Equal(200,native.Prepare());Check.Equal(0,native.StackableCandidateCount);
        var stackables=LocalDungeonCardRewardCatalog.PrepareStackableCandidates(provider,new LocalPvfItemTemplates(provider));
        Check.True(stackables.Length>0&&stackables.All(row=>!row.Equipment&&row.CreationWeight>0));
        Check.Equal(56,stackables.Count(row=>row.Recipe));
        var daily=Run(100) with {Definition=Run().Definition! with {BasisLevel=135}};
        var dailyPlan=native.Plan(daily,12);
        Check.True(dailyPlan.Gold is >=1265 and <=1516,"Actual PVF135 gold row must replace the character100 row");
        Check.Equal(JsonSerializer.Serialize(dailyPlan),JsonSerializer.Serialize(native.Plan(daily with {RewardLevel=1},12)));
        Check.Equal(8014,native.EquipmentCandidateCount-native.CreatureCandidateCount);
        Check.Equal(41,native.CreatureCandidateCount);Check.Equal(0,native.UnsupportedEquipmentCount);
        Check.True(items.Get(106020091) is {Kind:LocalItemKind.Weapon,RelativeLifetimeSeconds:0});
        Check.True(items.Get(100050231) is {TemplateId:100050231,RelativeLifetimeSeconds:0});
        Check.True(items.GetMagicSeal(100050231) is not null);
        Check.True(items.Get(100050697) is {TemplateId:100050697,RelativeLifetimeSeconds:0});
        Check.True(items.Get(24139) is {Kind:LocalItemKind.Equipment,RelativeLifetimeSeconds:0});
        Check.True(items.Get(104010527) is {Kind:LocalItemKind.Weapon});
        foreach(uint id in new uint[]{28200,101040033})
        {
            var qualification=items.Get(id)!.WeaponQualification;
            Check.True(qualification.Jobs.SequenceEqual(new LocalWeaponJobSkill[]{new(0,33),new(9,33),new(11,95)}));
            Check.True(!qualification.Allows(0,[]));Check.True(qualification.Allows(0,[new(33,1,ushort.MaxValue)]));
        }
        var withoutEquipment=LocalDungeonCardRewardCatalog.ParseNative(provider.ReadText("etc/itemdropinfo_common.etc",1024*1024),
            provider.ReadText("etc/itemdropinfo_clearreward.etc",1024*1024),provider.Probe("etc/itemdropinfo_common.etc").Sha256,
            provider.Probe("etc/itemdropinfo_clearreward.etc").Sha256);
        Check.True(native.Hash!=withoutEquipment.Hash,"Production preparation must bind the loaded equipment pool");
        var nativePlan=native.Plan(Run(1),10);
        Check.True(nativePlan.Gold is >=4 and <=5);
        Check.True(nativePlan.Items.IsDefaultOrEmpty||nativePlan.Items.All(item=>item.Template is not null));
        Check.True(native.DropItemTypeProbabilities.SequenceEqual(new uint[]{0,9500,0,500}));
        Check.True(LocalDungeonClearRewardSource.ParseDifficultyDropBonuses(provider.ReadText("etc/itemdropinfo_clearreward.etc",1024*1024))
            .SequenceEqual(new decimal[]{0,600,1000,1400,1200}));
        var actualLuck=LocalDungeonLuckParameters.Prepare(provider);var luckyCharacter=LuckCharacter(99999);
        int ordinaryGrants=0,otherTypeDraws=0;
        for(byte difficulty=0;difficulty<5;difficulty++)
        for(uint seed=0;seed<128;seed++)
        {
            var selected=Run(5,seed) with {Visited=ImmutableHashSet.Create(((byte)0,(byte)0))};
            selected=selected with {Definition=selected.Definition! with {Difficulty=difficulty,SelectableDifficulties=[0,1,2,3,4]}};
            var reward=native.Plan(selected,12);
            var lucky=native.Plan(selected,12,0,luckyCharacter,actualLuck);
            LocalDungeonSettlementRules.ValidateFreePlan(lucky);
            Check.Equal(JsonSerializer.Serialize(reward),JsonSerializer.Serialize(lucky with {Luck=null}));
            Check.Equal(actualLuck.Hash,lucky.Luck!.Hash);Check.Equal(99999,lucky.Luck.Points);
            using var bytes=new MemoryStream();using(var writer=new BinaryWriter(bytes,System.Text.Encoding.UTF8,true))
            {writer.Write(selected.RunId.ToByteArray());writer.Write(seed);writer.Write(selected.RewardLevel);writer.Write(12U);
                writer.Write(Convert.FromHexString(reward.ResourceHash));writer.Write(5U);}
            ulong category=BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(bytes.ToArray()))%10000;
            byte[] chanceBytes=bytes.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(chanceBytes.AsSpan(chanceBytes.Length-4),0);
            ulong chancePosition=BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(chanceBytes))%10000;
            uint[] chanceThresholds=[2000,2600,3000,3400,3200];
            if(chancePosition>=chanceThresholds[difficulty])Check.True(reward.Items.IsDefaultOrEmpty&&reward.Artifact is null,"Actual PVF free-card difficulty threshold must gate every item category");
            if(category>=9500){otherTypeDraws++;Check.True(reward.Items.IsDefaultOrEmpty);}
            else if(!reward.Items.IsDefaultOrEmpty)ordinaryGrants++;
            LocalDungeonSettlementRules.ValidateFreePlan(reward);
        }
        Check.True(ordinaryGrants>0&&otherTypeDraws>0,"Actual PVF must exercise both ordinary-item grants and non-ordinary category weight");
        Check.Throws<InvalidDataException>(()=>catalog.Plan(Run(201),10));
    }
}
