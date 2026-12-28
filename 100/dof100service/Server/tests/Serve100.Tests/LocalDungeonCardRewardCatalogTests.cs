using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class LocalDungeonCardRewardCatalogTests
{
    private const string Common="""
        [gold drop ref table]
        1 40 0 5 200 13 200 400 0
        """;
    private const string Clear="""
        [dungeon difficulty gold drop bonusrate]
        1.02 1.3 1.4 1.6 2
        """;
    private const string CommonHash="AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string ClearHash="BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
    // Independent precomputed SHA256 vectors bind the complete resource identities,
    // every normalized table row, multiplier and declared policy, not just selected fields.
    private const string ExpectedHash="FE3F1BB8B6D82C8CD08C1B58697AA9D16EB428967DCF248C83AA6734995B481E";
    private const string ActualHash="F2AE2A91735DBCDD9D4D15C3C8DECF4BEC6B8887F4C127A733DAA505FF6567D2";
    private static readonly Guid RunId=Guid.Parse("12345678-1234-5678-90ab-1234567890ab");

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Card gold strict level rows and normal multiplier reject malformed resources",Malformed);
        yield return("Card gold independent gold rounding and SHA variance vectors remain stable on retry",StablePlan);
        yield return("Card gold rejects incomplete runs missing weights invalid levels and wallet overflow",RejectedPlans);
        yield return("Card gold selects ordered missing rows and clamps at the last amount",OrderedGold);
        yield return("Card gold rule identity binds raw resources all rows and declared normal policy",Identity);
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
        // Two distinct truncations: group = floor(35 * 1.02), piece = floor(35 / 2 * 1.02).
        Check.Equal((uint)17,catalog.Plan(Run(1),10).Gold);
        Check.Equal((uint)36,catalog.Plan(Run(200),2).Gold);
        // Level 5 gives group 214 and piece 109. Independent digest vectors select -2%, -12%, -1%.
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
    private static Task RejectedPlans()
    {
        var catalog=Catalog();var run=Run();
        foreach(var invalid in new[]{LocalDungeonState.Empty,run with {RunId=Guid.Empty},run with {Definition=null},
            run with {Phase=LocalDungeonPhase.Loading},run with {DungeonCleared=false},run with {RewardLevel=0}})
            Check.Throws<InvalidDataException>(()=>catalog.Plan(invalid,12));
        Check.Throws<InvalidDataException>(()=>catalog.Plan(run with {Definition=run.Definition! with {Difficulty=2}},12));
        Check.Throws<InvalidDataException>(()=>catalog.Plan(run,0));
        Check.Throws<InvalidDataException>(()=>catalog.Plan(run,uint.MaxValue));
        Check.Throws<InvalidDataException>(()=>Catalog(Common.Replace("5 200 13","5 1 0")).Plan(run,1));
        Check.Throws<InvalidDataException>(()=>Catalog(clear:Clear.Replace("1.02","79228162514264337593543950335")).Plan(run,uint.MaxValue));
        return Task.CompletedTask;
    }
    private static Task OrderedGold()
    {
        var catalog=Catalog("[gold drop ref table]\n1 40 0 3 200 0 4 400 0","[dungeon difficulty gold drop bonusrate]\n1 1 1 1 1");
        Check.Equal(35U,catalog.Plan(Run(2),4).Gold);
        Check.Equal(35U,catalog.Plan(Run(3),4).Gold);
        Check.Equal(70U,catalog.Plan(Run(201),4).Gold);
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

    // Called by the Full resource case with its already-open shared provider.
    // No independent PVF load, runtime owner, player database or client is required.
    public static void ActualResources(PvfResourceProvider provider)
    {
        var catalog=new LocalDungeonCardRewardCatalog(provider);
        Check.Throws<InvalidOperationException>(()=>_ = catalog.Hash);
        Check.Throws<InvalidOperationException>(()=>catalog.Plan(Run(),12));
        Check.Equal("05585F8BB53A7540AF7722237F74ABB5FE28FC7DFC3FD79979ED9B429642D318",provider.Probe("etc/itemdropinfo_common.etc").Sha256);
        Check.Equal("60604072C3F05D87AE7E9B7F61D188C910FB88BD173A79B2B96C1F110713E514",provider.Probe("etc/itemdropinfo_clearreward.etc").Sha256);
        Check.Equal(200,catalog.Prepare());Check.Equal(ActualHash,catalog.Hash);
        Check.Equal(200,catalog.Prepare());Check.Equal(ActualHash,catalog.Hash);
        var plan=catalog.Plan(Run(1),10);
        Check.True(plan.Gold is >=4 and <=5);Check.Equal(plan,catalog.Plan(Run(1),10));
        // Last row is 4877 +/- 9%. With weight 10 the second truncation gives 2218.
        var expected=Enumerable.Range(91,19).Select(p=>2218U*(uint)p/100).ToHashSet();
        foreach(byte level in new byte[]{200,201})
            Check.True(expected.SetEquals(Enumerable.Range(0,512).Select(seed=>catalog.Plan(Run(level,(uint)seed),10).Gold)));
    }
}
