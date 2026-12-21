using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Resources.NativePvf100;

namespace Serve100.Tests;

internal static class Level100ResourceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Level100 PVF experience high/low words preserve signed-low bits and reject incomplete pairs",NativeExperience);
        yield return("Level100 progression tables require complete EXP SP and TP through the supported cap",CompleteTables);
        yield return("Level100 fractional character growth continues through levels91 to100 without cumulative rounding",Growth);
        yield return("Level100 proficiency PVF rows reject gaps duplicates zero and overflow, clamp level penalties",ProficiencyTables);
    }
    private static Task ProficiencyTables()
    {
        const string tag="[honor expert exp table]\n";
        var table=LocalProgressionCatalog.ParseProficiency(tag+"1 `1000000` 2 `1040000` 3 `5000000000`\n[/honor expert exp table]");
        Check.Equal(new LocalProficiency(0,999999),table.Project(999999));
        Check.Equal(new LocalProficiency(1,0),table.Project(1000000));
        Check.Equal(new LocalProficiency(2,4999999999),table.Project(5002039999));
        Check.Equal(new LocalProficiency(3,0),table.Project(ulong.MaxValue));
        foreach(string invalid in new[]{"","1","1 `0`","1 `22` 3 `30`","1 `20` 1 `22`","1 `18446744073709551615` 2 `1`"})
            Check.Throws<InvalidDataException>(()=>LocalProgressionCatalog.ParseProficiency(tag+invalid));
        string quest="[difficulty]\n`M` 10 `10` 10\n[/difficulty]\n[exp reward table]\n100 -1 280168 -1\n[/exp reward table]\n";
        foreach(string name in new[]{"green","grey","epic green","epic grey"})
            quest+="["+name+" level penalty]\n12 100 30\n";
        var xp=LocalQuestExperienceTable.Parse(quest);
        Check.Equal(8405u,xp.Calculate(new(1,"M",false,false,false),100));
        Check.Equal(84890u,xp.Calculate(new(1,"M",false,false,false),99));
        Check.Equal(84890u,xp.Calculate(new(1,"10",false,false,false),100));
        Check.Equal(84890u,xp.Calculate(new(1,"M",true,false,false),100));
        Check.Equal(0u,xp.Calculate(new(1,"M",false,false,true),100));
        const string header="[penalty table info]\n";
        var rates=LocalDungeonExperienceCatalog.ParseLevelPenalty(header+"-1 0.7 0 1 1 0.3");
        Check.Equal(0.7m,rates.At(-255));Check.Equal(1m,rates.At(0));Check.Equal(0.3m,rates.At(35));
        foreach(string invalid in new[]{"","0 1 1","0 1 2 0.5","-1 0.3","0 0","0 1 0 1"})
            Check.Throws<InvalidDataException>(()=>LocalDungeonExperienceCatalog.ParseLevelPenalty(header+invalid));
        return Task.CompletedTask;
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Level100 proficiency actual PVF Ghent kills quest and level costs",()=>
        {
            using var configuration=EffectiveConfiguration.Load(Program.Root);
            using var resources=new PvfResourceProvider(configuration.PvfPath,configuration.ClientProfilePath);
            var catalog=new LocalProgressionCatalog(resources);catalog.Prepare([0]);
            Check.Equal((long)LocalExperienceBalance.Level100Threshold,catalog.ThresholdForNext(99));
            Check.Equal(new LocalProficiency(10,0),catalog.Project(12006104));
            Check.Equal(new LocalProficiency(11,0),catalog.Project(13486348));
            Check.Equal(new LocalProficiency(305,0),catalog.Project(3918030043168));
            const int budget=1024*1024;
            var maps=resources.ReadIndex("map",budget).Entries;
            var monsters=resources.ReadIndex("monster",budget).Entries;
            const uint id=100000002;
            var definition=LocalDungeonCatalog.ParseDefinition(id,resources.ReadText(resources.ReadIndex("dungeon",budget).Entries[id],budget),
                map=>resources.ReadText(maps[map],budget),code=>monsters.ContainsKey(code),3,true,_=>true)!;
            var room=definition.Rooms.First(r=>r.MapId==100000079);
            var rewards=new LocalDungeonExperienceCatalog(resources);rewards.Prepare();
            ulong total=12255229;
            Check.Equal(new LocalProficiency(10,249125),catalog.Project(total));
            var ordinary=room.Monsters.Where(m=>m.Code is 109009959 or 109009963 or 109009962).ToArray();
            Check.Equal(9,ordinary.Length);
            foreach(var monster in ordinary)
            {
                uint award=rewards.Reward(definition,monster,100);
                Check.Equal(6267u,award);total+=award;
            }
            Check.Equal(new LocalProficiency(10,305528),catalog.Project(total));
            var quests=new LocalQuestCatalog(resources);quests.Prepare([62]);
            var quest=quests.Get(62)!;
            Check.Equal(84890u,quests.ExperienceReward(quest,99));
            uint ordinaryAward=quests.ExperienceReward(quest,100);
            Check.Equal(8405u,ordinaryAward);
            var now=DateTimeOffset.FromUnixTimeSeconds(1000);
            Check.Equal(8405u,LocalPremiumRules.GrowthExperience(LocalAccountPremium.Empty,ordinaryAward,now));
            uint handIn=LocalPremiumRules.GrowthExperience(new LocalAccountPremium{GrowthExpiresAt=1001},ordinaryAward,now);
            Check.Equal(10086u,handIn);
            Check.Equal(new LocalProficiency(10,315614),catalog.Project(total+handIn));
            return Task.CompletedTask;
        });
        yield return("Level100 actual PVF thresholds all job growth SP TP and level100 reward resources remain complete",()=>
        {
            using var configuration=EffectiveConfiguration.Load(Program.Root);
            using var resources=new PvfResourceProvider(configuration.PvfPath,configuration.ClientProfilePath);
            ActualResources(resources);
            return Task.CompletedTask;
        });
    }

    private static Task NativeExperience()
    {
        // Independent numeric vector: Type0 row90; Type9 high/low words for
        // rows91,96,97,99,100; finally high1/lowFFFFFFFF exercises unsigned low bits.
        byte[] raw=Convert.FromHexString("0070BF7A78090000000009A4E0068A0900000000093CC673F50901000000095BB2410D090100000009BAC4EF3C090100000009FBEACF54090100000009FFFFFFFF");
        long[] expected=[2021310320,2315706532,4118005308,4517376603,5317313722,5717879547,8589934591];
        Check.True(expected.SequenceEqual(PvfArchive.DecodeExperienceThresholds(raw)));
        // Generic script text retains its existing contract. The dedicated
        // reader owns Type9 pairing and never consumes a following declaration.
        Check.Equal("2021310320 ",PvfArchive.DecodeScript(raw,_=>throw new InvalidOperationException()));
        Check.Equal("\n[marker]\n",PvfArchive.DecodeScript(Convert.FromHexString("090100000009FFFFFFFF0300000000"),_=>"[marker]"));
        foreach(byte[] invalid in new byte[][]
        {
            [],[0,1,0,0],Convert.FromHexString("00FFFFFFFF"),Convert.FromHexString("0901000000"),
            Convert.FromHexString("090100000000FFFFFFFF"),Convert.FromHexString("090100000006FFFFFFFF"),
            Convert.FromHexString("09000000800900000000"),Convert.FromHexString("090100000009FFFFFFFF0901000000"),
            Convert.FromHexString("0200000000"),Convert.FromHexString("0300000000")
        })Check.Throws<InvalidDataException>(()=>PvfArchive.DecodeExperienceThresholds(invalid));
        return Task.CompletedTask;
    }

    private static string Thresholds(int levels=100)=>string.Join(' ',Enumerable.Range(1,levels).Select(level=>(long)level*100000000));
    private static string Points(int? missingSp=null,int? missingTp=null)
        =>"[sp table]\n"+string.Join('\n',Enumerable.Range(1,100).Where(level=>level!=missingSp).Select(level=>$"{level} {(level>=91?270:level*2)}"))
            +"\n[/sp table]\n[tp table]\n"+string.Join('\n',Enumerable.Range(50,51).Where(level=>level!=missingTp).Select(level=>$"{level} 1"))+"\n[/tp table]";

    private static Task CompleteTables()
    {
        Check.Equal((byte)100,LocalProgressionRules.MaximumLevel);
        var thresholds=LocalProgressionCatalog.ParseThresholds(Thresholds());
        Check.Equal(100,thresholds.Length);Check.Equal(9900000000L,thresholds[98]);Check.Equal(10000000000L,thresholds[99]);
        Check.Equal(100,LocalProgressionCatalog.ParseThresholds(Thresholds(150)).Length);
        foreach(string invalid in new[]{"",Thresholds(99),Thresholds()+" 9999999999",Thresholds()+" -1",Thresholds()+" 1.5",Thresholds()+" unknown"})
            Check.Throws<InvalidDataException>(()=>LocalProgressionCatalog.ParseThresholds(invalid));
        var points=LocalProgressionCatalog.ParsePointTables(Points());
        Check.Equal((ushort)180,points.Sp[90]);Check.Equal((ushort)270,points.Sp[91]);Check.Equal((ushort)270,points.Sp[100]);
        Check.True(!points.Tp.ContainsKey(49));Check.Equal((ushort)1,points.Tp[50]);Check.Equal((ushort)1,points.Tp[100]);
        foreach(string invalid in new[]{Points(missingSp:91),Points(missingTp:100),
            Points().Replace("91 270","91 270\n91 270",StringComparison.Ordinal),
            Points().Replace("100 1\n[/tp table]","100\n[/tp table]",StringComparison.Ordinal),
            Points().Replace("100 1\n[/tp table]","100 65536\n[/tp table]",StringComparison.Ordinal),
            Points().Replace("[tp table]","[unknown table]",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalProgressionCatalog.ParsePointTables(invalid));
        return Task.CompletedTask;
    }

    private const string SyntheticGrowth="""
        [initial value]
        [HP MAX] 100
        [MP MAX] 50
        [physical attack] 10
        [physical defense] 12
        [magical attack] 11
        [magical defense] 13
        [growtype 1]
        [HP MAX] 5
        [MP MAX] 3
        [physical attack] 0.25
        [physical defense] 0.4
        [magical attack] 0.3
        [magical defense] 0.2
        """;
    private static Task Growth()
    {
        var table=LocalGrowthTable.Parse(SyntheticGrowth);
        for(byte level=91;level<=100;level++)
        {
            var growth=table.Compute(level,0);
            Check.Equal(checked((long)((100+(level-1)*5)*10)),growth["hp_max"]);
            Check.Equal(checked((long)((50+(level-1)*3)*10)),growth["mp_max"]);
            Check.Equal(checked((long)decimal.Truncate((10+(level-1)*0.25m)*10)),growth["strength"]);
        }
        Check.Equal(347L,table.Compute(100,0)["strength"]);
        Check.Throws<InvalidDataException>(()=>table.Compute(100,1));
        return Task.CompletedTask;
    }

    // The Full resource owner calls this with its already-open provider. This
    // adds no archive load, player database, server process or client UI run.
    public static void ActualResources(PvfResourceProvider resources)
    {
        var expProbe=resources.Probe("character/exptable.tbl");
        Check.Equal(1050,expProbe.Bytes);Check.Equal("4890A0A848A6E086F3F241548E57DBDE83BD1F7DDF51486533C440FB7F2C82B7",expProbe.Sha256);
        Check.Equal("BDC3E4807EAB25CA3FA99887EF7C59A406890B9B141DF80373E8F071EA919EDC",resources.Probe("etc/sptable.etc").Sha256);
        Check.Throws<InvalidDataException>(()=>resources.ReadExperienceThresholds(1049));
        var rawRows=resources.ReadExperienceThresholds(1050);Check.Equal(150,rawRows.Length);Check.Equal(26253846207L,rawRows[149]);
        byte[] jobs=Enumerable.Range(0,16).Select(job=>(byte)job).ToArray();
        var catalog=new LocalProgressionCatalog(resources);
        Check.Throws<InvalidOperationException>(()=>catalog.ThresholdForNext(99));
        Check.Throws<InvalidOperationException>(()=>catalog.TraitPointsAtLevel(49));
        Check.Equal(16,catalog.Prepare(jobs));Check.Equal(16,catalog.Prepare(jobs));
        long[] expected=[2021310320,2315706532,2615990668,2922280486,3320457250,3719032191,4118005308,4517376603,4917146074,5317313722,5717879547];
        for(byte level=90;level<=100;level++)Check.Equal(expected[level-90],catalog.ThresholdForNext(level));
        Check.Equal(long.MaxValue,catalog.ThresholdForNext(101));
        for(byte level=91;level<=100;level++)
        {Check.Equal((ushort)270,catalog.SkillPointsAtLevel(level));Check.Equal((ushort)1,catalog.TraitPointsAtLevel(level));}
        Check.Equal((ushort)0,catalog.TraitPointsAtLevel(49));Check.Equal((ushort)1,catalog.TraitPointsAtLevel(50));
        Check.Equal(14670,Enumerable.Range(1,100).Sum(level=>catalog.SkillPointsAtLevel((byte)level)));
        Check.Equal(51,Enumerable.Range(1,100).Sum(level=>catalog.TraitPointsAtLevel((byte)level)));
        var characterIndex=resources.ReadIndex("character",1024*1024);
        var saved=new LocalCharacterStats(ImmutableDictionary<string,long>.Empty.Add("independent_saved",123));
        foreach(byte job in jobs)
        {
            string text=resources.ReadText(characterIndex.Entries[job],1024*1024);
            string initial=Regex.Match(text,@"(?is)\[initial value\](.*?)(?=\[growtype\s+\d+\])").Groups[1].Value;
            string increment=Regex.Match(text,@"(?is)\[growtype 1\](.*?)(?=\[(?:growtype\s+\d+|awakening\s+[1-3])\]|$)").Groups[1].Value;
            for(byte level=91;level<=100;level++)
            {
                var stats=catalog.Growth(job,level,0,saved);Check.Equal(123L,stats.Get("independent_saved"));
                foreach(var field in new (string Tag,string Key,long Bonus)[]
                {("HP MAX","hp_max",9800),("MP MAX","mp_max",10500),("physical attack","strength",0),
                    ("physical defense","vitality",0),("magical attack","intelligence",0),("magical defense","spirit",0)})
                {
                    decimal begin=Number(initial,field.Tag),delta=Number(increment,field.Tag);
                    long expectedStat=checked((long)decimal.Truncate((begin+(level-1)*delta)*10)+field.Bonus);
                    Check.Equal(expectedStat,stats.Get(field.Key));
                }
            }
            var table=LocalGrowthTable.Parse(text);
            foreach(Match branch in Regex.Matches(text,@"\[growtype (\d+)\]",RegexOptions.IgnoreCase))
            for(int stage=0;stage<=3;stage++)
                _=table.Compute(100,checked((byte)(stage*16+int.Parse(branch.Groups[1].Value,CultureInfo.InvariantCulture)-1)));
        }
        ActualLevel100Rewards(resources);
    }

    private static void ActualLevel100Rewards(PvfResourceProvider resources)
    {
        ActualCardGold100(resources);
        ActualQuestExperience100(resources);
        ActualGoldCarry100(resources);
    }

    private static void ActualCardGold100(PvfResourceProvider resources)
    {
        const string commonHash="DD7A6F1AE456C832A0F0E391AB1FB0242AC513A0AD80559BAE49EC509839A5D4";
        const string clearHash="84F3144187DE2323CCD2CB64A5BA5FB8396E2645F7160B7AA9EE33804EFD169E";
        const string ruleHash="03B99F39A9753285207235DF37EB6B6BC06C7B7087673701694FDBD7BF75CA0F";
        string common=resources.ReadText("etc/itemdropinfo_common.etc",1024*1024);
        string clear=resources.ReadText("etc/itemdropinfo_clearreward.etc",1024*1024);
        Check.Equal(commonHash,resources.Probe("etc/itemdropinfo_common.etc").Sha256);
        Check.Equal(clearHash,resources.Probe("etc/itemdropinfo_clearreward.etc").Sha256);
        var source=SourceSection(common,"gold drop ref table");string[] rows=SourceTokens(source);
        Check.Equal(0,rows.Length%3);
        int at=Enumerable.Range(0,rows.Length/3).Select(index=>index*3).Single(index=>rows[index]=="100");
        uint amount=uint.Parse(rows[at+1],CultureInfo.InvariantCulture);int maximum=int.Parse(rows[at+2],CultureInfo.InvariantCulture);
        string[] rates=SourceTokens(SourceSection(clear,"dungeon difficulty gold drop bonusrate"));Check.Equal(5,rates.Length);
        decimal normalRate=decimal.Parse(rates[0],CultureInfo.InvariantCulture);Check.True(amount>0 && normalRate>0 && maximum is >=0 and <=99);
        var room=new LocalDungeonRoom(0,0,100,[new(1,5,3)]);
        var definition=new LocalDungeonDefinition(3,1,0,0,0,room){Rooms=[room],ResourceHash=commonHash};
        var run=new LocalDungeonState(Guid.Parse("AAAAAAAA-AAAA-AAAA-AAAA-AAAAAAAAAAAA"),1,1,LocalDungeonPhase.Ready,2,[3],definition,0)
            {RunId=Guid.Parse("12345678-1234-5678-90ab-1234567890ab"),RewardLevel=100,DungeonCleared=true};
        var catalog=new LocalDungeonCardRewardCatalog(resources);Check.Equal(200,catalog.Prepare());Check.Equal(ruleHash,catalog.Hash);
        // Independently frozen SHA256 of the 61-byte run/seed/level100/weight10/rule/attempt0 input:
        // FC3F0442F7DFFABAF383560F5CAFB3870AEA5C94C58BE7AA8797ABC75F596B41.
        const ulong sample=13473327488289751036UL;
        int variance=checked((int)(sample%(ulong)(maximum*2+1)))-maximum;
        uint basis=checked((uint)decimal.Floor(amount*normalRate*7m/8m));
        uint expected=checked((uint)(basis*(100L+variance)/100L));Check.True(expected>0);
        var plan=catalog.Plan(run,10);Check.Equal(expected,plan.Gold);Check.Equal(ruleHash,plan.ResourceHash);Check.Equal(plan,catalog.Plan(run,10));
        // Rejection controls mutate only decoded text in memory, never the actual archive.
        string missing=WithSourceRows(common,source,rows.Take(at).Concat(rows.Skip(at+3)));
        var incomplete=LocalDungeonCardRewardCatalog.Parse(missing,clear,new string('A',64),new string('B',64));
        Check.Throws<InvalidDataException>(()=>incomplete.Plan(run,10));
    }

    private static void ActualQuestExperience100(PvfResourceProvider resources)
    {
        string text=resources.ReadText("n_quest/questparameter.etc",1024*1024);
        var source=SourceSection(text,"exp reward table");string[] rows=SourceTokens(source);
        Check.True(rows.Length>=202 && rows.Length%2==0,"Actual quest EXP source must contain row zero and the level100 pair");
        long amount=long.Parse(rows[200],CultureInfo.InvariantCulture);Check.True(amount>0);Check.Equal("-1",rows[201]);
        var difficulty=Regex.Match(SourceSection(text,"difficulty").Value,@"(?:^|\s)`10`\s+(-?\d+)(?=\s|$)");
        Check.True(difficulty.Success,"Actual quest EXP difficulty10 source row is absent");
        long rate=long.Parse(difficulty.Groups[1].Value,CultureInfo.InvariantCulture);
        uint expected=checked((uint)decimal.Floor(amount*(1+rate/1000m)));
        var policy=new LocalQuestExperiencePolicy(1,"10",false,true,false);
        var table=LocalQuestExperienceTable.Parse(text);Check.Equal(expected,table.Calculate(policy,100));
        // Exercise the early mainline separately from the ignore-level cap path.
        var mainlineDifficulty=Regex.Match(SourceSection(text,"difficulty").Value,@"(?:^|\s)`1`\s+(-?\d+)(?=\s|$)");
        Check.True(mainlineDifficulty.Success);
        long mainlineBase=long.Parse(rows[26],CultureInfo.InvariantCulture);
        long mainlineRate=long.Parse(mainlineDifficulty.Groups[1].Value,CultureInfo.InvariantCulture);
        uint mainlineExpected=checked((uint)decimal.Floor(mainlineBase*(1+mainlineRate/1000m)));
        Check.Equal(mainlineExpected,table.Calculate(new(13,"1",true,false,false),14));
        // Native100 uses level as the zero-based row index, including at the cap.
        string missing=WithSourceRows(text,source,rows.Take(200));
        Check.Throws<InvalidDataException>(()=>LocalQuestExperienceTable.Parse(missing).Calculate(policy,100));
    }

    private static void ActualGoldCarry100(PvfResourceProvider resources)
    {
        string text=resources.ReadText("etc/goldlimitbylevel.etc",1024*1024);
        var source=SourceSection(text,"gold limit from level");string[] rows=SourceTokens(source);
        Check.Equal(202,rows.Length);Check.Equal("100",rows[200]);
        long expected=long.Parse(rows[201],CultureInfo.InvariantCulture);Check.True(expected>0 && expected<=int.MaxValue);
        var policy=new LocalPlayerMailPolicy(resources,new EmptyTemplates());Check.Equal(0,policy.Prepare([]));
        Check.Equal(expected,policy.GoldCarryLimit(100));Check.Throws<InvalidDataException>(()=>policy.GoldCarryLimit(101));
        string missing=WithSourceRows(text,source,rows.Take(200));
        Check.Throws<InvalidDataException>(()=>LocalPlayerMailPolicy.ParseGold(missing));
    }

    private sealed class EmptyTemplates : ILocalItemTemplates
    {public LocalItemTemplate? Get(uint template)=>null;}
    private static Group SourceSection(string text,string tag)
    {
        // Independent source extraction; expected rows do not use any production catalog parser.
        var match=Regex.Match(text,@"(?ims)^[ \t]*\["+Regex.Escape(tag)+@"\][ \t]*\r?\n(?<rows>.*?)(?=^[ \t]*\[|\z)");
        Check.True(match.Success,"Actual source section is absent: "+tag);return match.Groups["rows"];
    }
    private static string[] SourceTokens(Group source)=>source.Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
    private static string WithSourceRows(string text,Group source,IEnumerable<string> rows)
        =>text[..source.Index]+string.Join(' ',rows)+"\n"+text[(source.Index+source.Length)..];
    private static decimal Number(string block,string tag)
    {
        var match=Regex.Match(block,@"\["+Regex.Escape(tag)+@"\]\s*(-?\d+(?:\.\d+)?)",RegexOptions.IgnoreCase);
        Check.True(match.Success,"Actual character growth field is absent: "+tag);
        return decimal.Parse(match.Groups[1].Value,CultureInfo.InvariantCulture);
    }
}
