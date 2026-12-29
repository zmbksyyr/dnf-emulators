using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class EquipmentCraftResourceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Weapon reinforcement correction uses independent PVF rates, ordinary and portable attempts and tickets",EquipmentCraftTests.ReinforcementCorrection);
        yield return("Equipment craft native100 upgrade rows select weapon and100lv prices with staged float rounding",()=>Run(UpgradeQuotes));
        yield return("Equipment craft strict24 operand grammar rejects obsolete19 rows and ambiguous resource fields",()=>Run(UpgradeMalformed));
        yield return("Equipment craft forging probabilities floor materials and enforce weapon and maximum level",()=>Run(ForgeQuotes));
        yield return("Equipment craft forging grammar rejects duplicate materials and invalid probability dimensions",()=>Run(ForgeMalformed));
        yield return("Equipment craft native100 destruction preserves cube floor selection fractional souls and independent capacity options",()=>Run(Destruction));
        yield return("Equipment craft destruction rejects weighted dedicated and epic-piece wallet recipes",()=>Run(DestructionRestrictions));
        yield return("Equipment craft wisdom product remodel tables key groups select weighted failure penalties",()=>Run(RemodelQuotes));
        yield return("Equipment craft remodel grammar rejects invalid weights losses and duplicate groups",()=>Run(RemodelMalformed));
        yield return("Equipment craft preparation cache preserves metadata destruction recipes and source IO failures",()=>Run(PreparationCache));
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Prey craft actual100 transfer and fusion",EquipmentCraftTests.PreyTransfers);
        yield return("Equipment transfer actual100 C1721 C1722 C271 C370 shared payments, progression and reconnect",EquipmentCraftTests.Transfers);
        yield return("Equipment craft actual100 inheritance C1722 moves both item states and debits one portable device atomically",EquipmentCraftTests.Inheritance);
        yield return("Equipment craft actual100 texture C1538 converts armor at Della with shared soul or portable converter",EquipmentCraftTests.Texture);
        yield return("Equipment craft actual100 C44 upgrade potions enforce shared groups and adjust only matching attempts after reconnect",EquipmentCraftTests.UpgradePotions);
        yield return("Equipment craft actual100 beamsword101040585 and wisdom sword101040708 prices materials penalties and forging limits",ActualResources);
        yield return("Equipment craft actual100 portable devices and fixed tickets via quick slots and TCP",CommerceIntegrationTests.EquipmentConsumableTcp);
        yield return("Equipment craft actual100 C393 then C80 keeps magic seal on katana 101010374 with a +12 ticket",CommerceIntegrationTests.MagicSealTicketTcp);
        yield return("Equipment craft actual100 portable amplifier 490708084 preserves mythic coat on success and grants all destruction returns on failure",EquipmentCraftTests.Amplifier);
        yield return("Equipment craft actual100 amplification book 490709503 validates target level and book identity before TCP replay and reconnect",CommerceIntegrationTests.EquipmentBookTcp);
    }
    private static Task Run(Action action){action();return Task.CompletedTask;}

    private static LocalEquipmentCraftEquipmentDefinition Equipment(short slot=12,int level=100,int grade=50,int rarity=4)
        =>new(100,"synthetic-equipment",slot==12?"[weapon]":"[coat]",slot,level,grade,rarity);

    private static void PreparationCache()
    {
        const string item="[equipment type]\n`[weapon]`\n[minimum level]\n100\n[grade]\n50\n[rarity]\n6\n[value]\n10000\n";
        const string accepted=item+"[impossible contents]\n`separate upgrade`\n";
        static (string Path,byte[] Body,int Type) Entry(string path,string body)=>(path,Encoding.ASCII.GetBytes(body),0);
        string source=ResourceCacheTests.Write("craft-equipment-cache",
            Entry("list/equipment.lst","100 `equipment/accepted.equ`\n101 `equipment/ambiguous.equ`\n102 `equipment/disabled.equ`\n103 `equipment/absent.equ`\n"
                +"104 `equipment/dedicated.equ`\n105 `equipment/no-recipe.equ`\n"),
            Entry("list/stackable.lst","999 `stackable/unused.stk`\n"),
            Entry("equipment/accepted.equ",accepted),
            Entry("equipment/ambiguous.equ",item+"[grade]\n50\n"),
            Entry("equipment/disabled.equ",item+"[no upgrade]\n"),
            Entry("equipment/dedicated.equ",item),
            Entry("equipment/no-recipe.equ",item+"[value]\n10000\n"),
            Entry("etc/upgrade.etc",UpgradeText()),
            Entry("etc/amplifyupgrade.etc",UpgradeText().Replace("`normal`","`amplify`",StringComparison.Ordinal)
                +"[amplification const]\n"+string.Join(' ',Enumerable.Repeat("0",128))+"\n"),
            Entry("etc/upgrade_separate.etc",ForgeText()),
            Entry("etc/upgrade_remodel.etc",RemodelText()),
            Entry("etc/disjoint.etc",DestructionText()+"104 3333 42\n"),
            Entry("equipment/pricetable.tbl","[rate]\n500 300 200\n"),
            Entry("etc/epicpieceinfo.etc",PiecesText()));
        string directory=Path.Combine(Program.Work,"craft-equipment-cache");
        string identity=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source)));
        var expected=Equipment(rarity:6) with {ResourceHash=Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(accepted))),CanForge=false};
        PvfResourceProvider Open()=>new(source,cacheDirectory:directory,sourceSha256:identity);

        void PrepareAndCheck(LocalEquipmentCraftCatalog catalog)
        {
            Check.Equal(4,catalog.Prepare([100,101,102,104,105]));
            Check.Equal(expected,catalog.FindEquipment(100));
            Check.True(catalog.FindEquipment(101) is not null && catalog.FindEquipment(102) is null);
            Check.Equal(75u,catalog.DestructionRewards(expected,1)[3037]);
            Check.Equal(42u,catalog.DestructionRewards(catalog.FindEquipment(104)!,1)[3333]);
            Check.Throws<InvalidDataException>(()=>catalog.DestructionRewards(catalog.FindEquipment(105)!,1));
            Check.Throws<InvalidDataException>(()=>catalog.DestructionRewards(expected with {Grade=51},1));
        }

        using(var cold=Open())
        {
            PrepareAndCheck(new(cold));
            cold.FlushPreparationCache();
        }
        using(var warm=Open())
        {
            var catalog=new LocalEquipmentCraftCatalog(warm);
            Check.Equal(0,catalog.Prepare([]));
            long before=warm.PreparationCacheInfo.Hits;
            PrepareAndCheck(catalog);
            Check.Equal(before+9,warm.PreparationCacheInfo.Hits);
            Check.Equal(0L,warm.PreparationCacheInfo.Misses);
            Check.Throws<FileNotFoundException>(()=>catalog.Prepare([103]));
            Check.True(catalog.FindEquipment(103) is null);
        }
    }

    private static Task ActualResources()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        // Prepare unrelated premium products under the same content policy as the host.
        var commerce=new LocalCommerceCatalog(provider);bool previous=ResourcePins.Strict;
        try
        {
            ResourcePins.Strict=!string.Equals(effective.Settings["Resources:StrictContentPins"],"false",StringComparison.OrdinalIgnoreCase);
            commerce.Prepare();
        }
        finally{ResourcePins.Strict=previous;}
        var catalog=new LocalEquipmentCraftCatalog(provider,commerce);catalog.Prepare([101040585,101040708]);
        var character=new LocalCharacter(1,0,"catalog",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),2,2,0,0,0,0,"");
        commerce.RequireCraft(character,LocalEquipmentCraftMethod.Reinforce,17);
        commerce.RequireCraft(character with {Area=6},LocalEquipmentCraftMethod.Amplify,26);
        // Modern Klonter shares a valid NPC block with two off-screen rows.
        var modern=character with {Town=41,Area=1,Gameplay=character.Gameplay with
            {Quests=character.Gameplay.Quests with {Cleared=character.Gameplay.Quests.Cleared.Add(3223,1)}}};
        commerce.RequireCraft(modern,LocalEquipmentCraftMethod.Amplify,26);
        commerce.RequireCraft(modern,LocalEquipmentCraftMethod.Amplify,-1);
        var restored=modern with {Gameplay=modern.Gameplay with {Quests=modern.Gameplay.Quests with
            {Cleared=modern.Gameplay.Quests.Cleared.Add(3254,1).Add(3280,1)}}};
        commerce.RequireCraft(restored,LocalEquipmentCraftMethod.Amplify,26);
        commerce.RequireCraft(restored,LocalEquipmentCraftMethod.Amplify,-1);
        // CommerceScenes accepts any phase of this area for skipped quests. Explicit hide rules above still apply.
        commerce.RequireCraft(character with {Town=41,Area=1},LocalEquipmentCraftMethod.Amplify,26);
        var shonan=character with {Town=11,Area=1};
        commerce.RequireCraft(shonan,LocalEquipmentCraftMethod.Forge,-1);
        shonan=shonan with {Gameplay=shonan.Gameplay with {Quests=shonan.Gameplay.Quests with {Cleared=shonan.Gameplay.Quests.Cleared.SetItem(3616,1)}}};
        commerce.RequireCraft(shonan,LocalEquipmentCraftMethod.Forge,-1);
        commerce.RequireCraft(shonan,LocalEquipmentCraftMethod.Forge,124);

        var equipment=catalog.FindEquipment(101040585)??throw new InvalidDataException("Actual100 beamsword crafting definition missing");
        Check.Equal(100,equipment.MinimumLevel);Check.Equal(105,equipment.Grade);Check.Equal(6,equipment.Rarity);
        Check.Equal((short)12,equipment.TargetEquipmentSlot);Check.Equal("[weapon]",equipment.EquipmentType);
        var first=catalog.QuoteUpgrade(equipment,0,LocalEquipmentCraftMethod.Reinforce);
        Check.Equal(354600L,first.Gold);Check.Equal(3037u,first.MaterialId);Check.Equal(10u,first.MaterialCount);
        Check.Equal(0,first.FailureWeight);
        var normal=catalog.QuoteUpgrade(equipment,10,LocalEquipmentCraftMethod.Reinforce);
        Check.Equal(1063800L,normal.Gold);Check.Equal(120u,normal.MaterialCount);
        Check.Equal(75000,normal.FailureWeight);Check.Equal(2,normal.PenaltyType);Check.Equal(3,normal.PenaltyLoss);
        Check.Equal(1000,normal.CompensationStep);
        Check.Equal(1000,catalog.QuoteUpgrade(equipment,11,LocalEquipmentCraftMethod.Reinforce).CompensationStep);
        Check.Equal(0,catalog.QuoteUpgrade(equipment with {TargetEquipmentSlot=14},10,LocalEquipmentCraftMethod.Reinforce).CompensationStep);
        var destroyed=catalog.QuoteUpgrade(equipment,12,LocalEquipmentCraftMethod.Reinforce);
        Check.Equal(3,destroyed.PenaltyType);Check.Equal(11u,destroyed.DestroyRewards[3243]);
        var amplify=catalog.QuoteUpgrade(equipment,10,LocalEquipmentCraftMethod.Amplify);
        Check.Equal(0,amplify.CompensationStep);
        Check.Equal(739200L,amplify.Gold);Check.Equal(3242u,amplify.MaterialId);Check.Equal(11u,amplify.MaterialCount);
        Check.Equal(60000,amplify.FailureWeight);Check.Equal(3,amplify.PenaltyType);
        Check.Equal(1u,amplify.DestroyRewards[3243]);Check.Equal(1u,amplify.DestroyRewards[3244]);
        Check.Equal(221625L,catalog.QuoteUpgrade(equipment with{MinimumLevel=95,Grade=101,Rarity=3},0,LocalEquipmentCraftMethod.Reinforce).Gold);
        Check.Equal(354600L,catalog.QuoteUpgrade(equipment with{MinimumLevel=96,Rarity=3},0,LocalEquipmentCraftMethod.Reinforce).Gold);
        var forge=catalog.QuoteForge(equipment,7);
        Check.Equal(0L,forge.Gold);Check.Equal(3326u,forge.MaterialId);Check.Equal(124u,forge.MaterialCount);
        Check.Equal(92500,forge.FailureWeight);Check.Equal(1,forge.PenaltyType);
        Check.Equal(71u,catalog.QuoteForge(equipment,0).MaterialCount);
        Check.Equal((ushort)0,catalog.AmplificationBonus(0,1));Check.Equal((ushort)35,catalog.AmplificationBonus(10,4));
        Check.Throws<InvalidDataException>(()=>catalog.QuoteUpgrade(equipment,31,LocalEquipmentCraftMethod.Reinforce));
        Check.Throws<InvalidDataException>(()=>catalog.QuoteForge(equipment,8));
        Check.Throws<InvalidDataException>(()=>catalog.QuoteForge(equipment with{TargetEquipmentSlot=14},0));
        var wisdom=catalog.FindEquipment(101040708)??throw new InvalidDataException("Actual wisdom sword crafting definition missing");
        Check.True(wisdom.CanRemodel);Check.Equal(1,wisdom.RemodelGroup);Check.True(!wisdom.CanReinforce);
        var stage0=catalog.QuoteUpgrade(wisdom,0,LocalEquipmentCraftMethod.Remodel);
        Check.Equal(921960L,stage0.Gold);Check.Equal(10313659u,stage0.MaterialId);Check.Equal(5u,stage0.MaterialCount);
        Check.Equal(35000,stage0.FailureWeight);Check.Equal(0,stage0.RemodelPenalties.Length);
        Check.Equal(3u,stage0.DestroyRewards[10313659]);
        var stage1=catalog.QuoteUpgrade(wisdom,1,LocalEquipmentCraftMethod.Remodel);
        Check.Equal(1028340L,stage1.Gold);Check.Equal(10u,stage1.MaterialCount);Check.Equal(55000,stage1.FailureWeight);
        Check.True(stage1.RemodelPenalties.SequenceEqual(new[]{(0,80000),(1,20000)}));
        var stage5=catalog.QuoteUpgrade(wisdom,5,LocalEquipmentCraftMethod.Remodel);
        Check.True(stage5.RemodelPenalties.SequenceEqual(new[]{(-1,50000),(0,50000)}));
        Check.Throws<InvalidDataException>(()=>catalog.QuoteUpgrade(wisdom,31,LocalEquipmentCraftMethod.Remodel));
        Check.Throws<InvalidDataException>(()=>catalog.QuoteUpgrade(equipment,0,LocalEquipmentCraftMethod.Remodel));
        for(int seed=0;seed<20;seed++)
        {
            var returns=catalog.DestructionRewards(equipment,seed);
            // This beamsword has a dedicated event-result triple; it overrides ordinary cube/soul returns.
            Check.Equal(60u,returns[10313057]);Check.Equal(1,returns.Count);
        }
        return Task.CompletedTask;
    }

    private static void UpgradeQuotes()
    {
        var rules=LocalEquipmentCraftCatalog.ParseUpgradeRules(UpgradeText(),"normal","synthetic-normal");
        Check.Equal(0,rules.Quote(Equipment(),10).CompensationStep);
        var adjusted=LocalEquipmentCraftCatalog.ParseUpgradeRules(UpgradeText()+"\n[compensate value]\n11 1000 0 12 1000 0\n[/compensate value]\n","normal","test");
        Check.Equal(0,adjusted.Quote(Equipment(),9).CompensationStep);
        Check.Equal(1000,adjusted.Quote(Equipment(),10).CompensationStep);
        Check.Equal(1000,adjusted.Quote(Equipment(),11).CompensationStep);
        Check.Equal(0,adjusted.Quote(Equipment(),12).CompensationStep);
        Check.Equal(0,adjusted.Quote(Equipment(14),10).CompensationStep);
        var weapon=rules.Quote(Equipment(),10);
        Check.Equal(11000,weapon.FailureWeight);Check.Equal(2,weapon.PenaltyType);Check.Equal(3,weapon.PenaltyLoss);
        Check.Equal(3037u,weapon.MaterialId);Check.Equal(110u,weapon.MaterialCount);
        Check.Equal(142u,weapon.DestroyRewards[3243]); // attempted11: (11-1)^2*1.42f, truncated.
        Check.Equal("synthetic-normal",weapon.ResourceHash);
        var armor=rules.Quote(Equipment(14),10);
        Check.Equal(22000,armor.FailureWeight);Check.Equal(3,armor.PenaltyType);
        Check.Equal(0,armor.PenaltyLoss);
        // Float32 prices are rounded after type, rarity, and level weighting separately.
        Check.Equal(8L,rules.Quote(Equipment(),0).Gold);
        Check.Equal(6L,rules.Quote(Equipment(level:95,grade:2),0).Gold);
        Check.Equal(8L,rules.Quote(Equipment(14),0).Gold);
        Check.Equal(9L,rules.Quote(Equipment(24),0).Gold);
        Check.Equal(3,rules.Quote(Equipment(rarity:0),8).PenaltyType);
        Check.Equal(rules.Quote(Equipment(),18).Gold,rules.Quote(Equipment(),30).Gold);
        foreach(var equipment in new[]{Equipment(13),Equipment(11),Equipment(26),Equipment(level:101),Equipment(rarity:8),Equipment(grade:-1)})
            Check.Throws<InvalidDataException>(()=>rules.Quote(equipment,0));
        Check.Throws<InvalidDataException>(()=>rules.Quote(Equipment(),31));
        Check.Equal(0,rules.Quote(Equipment(grade:1),10).DestroyRewards.Count);
    }

    private static void UpgradeMalformed()
    {
        string text=UpgradeText();
        foreach(string invalid in new[]{
            text.Replace(Row(0),string.Join(' ',Row(0).Split(' ').Take(19))),
            text+"[type]\n1\n",text.Replace("[type]\n","[type missing]\n"),
            text.Replace("`common` 8","`common` 8 `common` 9"),
            text.Replace("`common` 8","`unknown` 8"),
            text.Replace("[cost weight by upgrade level]\n0 1.1 1.3","[cost weight by upgrade level]\n0 1.1"),
            text.Replace("3037 10","-1 10"),text.Replace("3037 10","3037 10.5"),
            text.Replace(Row(0),Row(0).Replace("1000 2000","100001 2000")),
            text.Replace(Row(0),Row(0)+" garbage")})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseUpgradeRules(invalid,"normal","bad"));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseUpgradeRules(text,"absent","bad"));
        string another="[table]\n[table type]\n`event` "+Row(0)+"\n[/table]\n";
        Check.Equal(31,LocalEquipmentCraftCatalog.ParseUpgradeRules(text+another,"normal","good").Rows.Length);
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseUpgradeRules(text+another.Replace("`event`","`normal`"),"normal","bad"));
        string absentLevelCost=text[..text.IndexOf("[cost weight by upgrade level]",StringComparison.Ordinal)];
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseUpgradeRules(absentLevelCost,"normal","bad"));
        Check.Equal(7L,LocalEquipmentCraftCatalog.ParseUpgradeRules(absentLevelCost,"normal","good",true).Quote(Equipment(),0).Gold);
    }

    private static void ForgeQuotes()
    {
        var rules=LocalEquipmentCraftCatalog.ParseForgeRules(ForgeText(),"synthetic-forge");
        var first=rules.Quote(Equipment(),0);
        Check.Equal(0L,first.Gold);Check.Equal(3326u,first.MaterialId);Check.Equal(71u,first.MaterialCount);
        Check.Equal(0,first.FailureWeight);Check.Equal(1,first.PenaltyType);Check.Equal(0,first.PenaltyLoss);
        Check.Equal(0,first.DestroyRewards.Count);Check.Equal("synthetic-forge",first.ResourceHash);
        Check.Equal(75000,rules.Quote(Equipment(),7).FailureWeight);
        Check.Equal(124u,rules.Quote(Equipment(),7).MaterialCount);
        Check.Equal(50u,rules.Quote(Equipment(level:95,grade:50,rarity:3),0).MaterialCount);
        Check.Equal(71u,rules.Quote(Equipment(level:96,rarity:3),0).MaterialCount);
        Check.Equal(1u,rules.Quote(Equipment(level:95,grade:1,rarity:0),0).MaterialCount);
        foreach(var equipment in new[]{Equipment(14),Equipment(level:101),Equipment(grade:108),Equipment(level:95,grade:2)})
            Check.Throws<InvalidDataException>(()=>rules.Quote(equipment,0));
        Check.Throws<InvalidDataException>(()=>rules.Quote(Equipment(),8));
    }

    private static void ForgeMalformed()
    {
        string text=ForgeText();
        foreach(string invalid in new[]{
            text.Replace("[separate upgrade max]\n8","[separate upgrade max]\n9"),
            text.Replace("2 1 10000 1","2 1 10001 1"),
            text.Replace("2 1 10000 1","2 1 10000 -1"),
            text.Replace("1 3326 1","1 3326 1 1 3326 2"),
            text.Replace("[item weights by grade 100lv]\n","[item weights by grade 100lv]\n96 0 1 "),
            text.Replace("[item weights by rarity]\n0.4","[item weights by rarity]\n0.4 0.4"),
            text.Replace("[table]\n","[table]\n1 "),text+"[level]\n8\n"})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseForgeRules(invalid,"bad"));
    }

    private static void RemodelQuotes()
    {
        var rules=LocalEquipmentCraftCatalog.ParseRemodelRules(RemodelText(),"synthetic-remodel");
        var equipment=Equipment() with{CanRemodel=true,RemodelGroup=1};
        var first=rules.Quote(equipment,0);
        Check.Equal(120L,first.Gold);Check.Equal(3037u,first.MaterialId);Check.Equal(5u,first.MaterialCount);
        Check.Equal(35000,first.FailureWeight);Check.Equal(0,first.RemodelPenalties.Length);
        Check.Equal(3u,first.DestroyRewards[3037]);Check.Equal("synthetic-remodel",first.ResourceHash);
        var second=rules.Quote(equipment,1);
        Check.Equal(10u,second.MaterialCount);Check.Equal(55000,second.FailureWeight);
        Check.True(second.RemodelPenalties.SequenceEqual(new[]{(0,80000),(1,20000)}));
        var third=rules.Quote(equipment,2);
        Check.True(third.RemodelPenalties.SequenceEqual(new[]{(-1,50000),(0,50000)}));
        Check.Equal(5u,rules.Quote(equipment with{RemodelGroup=2},0).MaterialCount);
        Check.Throws<InvalidDataException>(()=>rules.Quote(equipment with{RemodelGroup=0},0));
        Check.Throws<InvalidDataException>(()=>rules.Quote(equipment with{RemodelGroup=3},0));
        Check.Throws<InvalidDataException>(()=>rules.Quote(equipment,3));
    }

    private static void RemodelMalformed()
    {
        string text=RemodelText();
        foreach(string invalid in new[]{
            text.Replace("35000 3037 5 0","100001 3037 5 0"),
            text.Replace("0 80000 1 20000","0 80000 1 20001"),
            text.Replace("0 80000 1 20000","-2 80000 1 20000"),
            text.Replace("55000 3037 10 2","55000 3037 10 9"),
            text.Replace("[group key index]\n1","[group key index]\n9"),
            text.Replace("2 35000 3037 5 0","2 35000"),
            text+"[table for remodel]\n1 35000 3037 5 0\n[/table for remodel]\n",
            text.Replace("[cost weight by upgrade level]\n0 1 1","[cost weight by upgrade level]\n0 1")})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseRemodelRules(invalid,"bad"));
    }

    private static string RemodelText()=>"[table for remodel]\n"+
        "1 35000 3037 5 0 55000 3037 10 2 0 80000 1 20000 85000 3037 24 2 -1 50000 0 50000\n[/table for remodel]\n"+
        "[table for remodel]\n2 35000 3037 5 0\n[/table for remodel]\n"+
        "[remodel group info]\n[remodel group]\n[group key index]\n1\n[item break bonus]\n3037 3\n[/remodel group]\n"+
        "[remodel group]\n[group key index]\n2\n[item break bonus]\n3038 4\n[/remodel group]\n[/remodel group info]\n"+
        "[notice]\n5\n[type]\n1.2 0 1 1 1 1 1 1 1 1 1 1 1\n"+
        "[cost weights by rarity]\n1 1 1 1 1 1 1 1\n[cost weights by rarity 100lv]\n1 1 1 1 1 1 1 1\n"+
        "[cost]\n0 1 1\n[cost 100lv]\n100 100 100 100 100\n"+
        "[cost weight by upgrade level]\n0 1 1 1 1 1 5 1 1\n";

    private static void Destruction()
    {
        var rules=LocalEquipmentCraftCatalog.ParseDestructionRules(DestructionText(),"[rate]\n500 300 200\n",PiecesText());
        var definition=rules.Prepare(Equipment(rarity:6),"[value]\n10000\n");
        var random=new SequenceRandom([1,200000,0,400000,400000,50000]);
        var rewards=definition.Roll(random);
        Check.Equal(75u,rewards[3037]);Check.Equal(5u,rewards[11]);Check.Equal(4u,rewards[12]);Check.Equal(3,rewards.Count);
        Check.True(random.Bounds.SequenceEqual(new[]{2,1000000,1000000,1000000,1000000,1000000}));
        var excluded=LocalEquipmentCraftCatalog.ParseDestructionRules(DestructionText().Replace("[exclude additional result expand]\n","[exclude additional result expand]\n100\n"),"[rate]\n500 300 200\n",PiecesText())
            .Prepare(Equipment(rarity:6),"[value]\n10000\n").Roll(new Random(1));
        Check.True(!excluded.ContainsKey(12));
        foreach(string suffix in new[]{"[impossible contents]\n`[disjoint]`\n","[attach type]\n`[trade delete]`\n"})
        {
            var prohibited=rules.Prepare(Equipment(rarity:6),"[value]\n10000\n"+suffix);
            Check.Equal(0,prohibited.Roll(new Random(1)).Count);
            Check.Equal(1,prohibited.CapacityOptions().Length);Check.Equal(0,prohibited.CapacityOptions()[0].Count);
        }
        var options=definition.CapacityOptions();Check.Equal(2,options.Length);
        Check.True(options.All(option=>option[3037]==75 && option[12]==4 && option.Count==3));
        Check.True(options.Any(option=>option.GetValueOrDefault(10u)==5 && !option.ContainsKey(11)));
        Check.True(options.Any(option=>option.GetValueOrDefault(11u)==5 && !option.ContainsKey(10)));
        var noSoul=definition with {SuppressSoul=true};Check.True(noSoul.CapacityOptions().All(option=>!option.ContainsKey(12)));
        var noAdditional=definition with {Row=definition.Row with {Additional=[]}};
        Check.Equal(1,noAdditional.CapacityOptions().Length);Check.Equal(2,noAdditional.CapacityOptions()[0].Count);
        var normalOnly=definition with {Row=definition.Row with {AdditionalGreatChance=0,AdditionalNormalChance=0}};
        Check.True(normalOnly.CapacityOptions().All(option=>option.GetValueOrDefault(10u)+option.GetValueOrDefault(11u)==2));
        var greatOnly=definition with {Row=definition.Row with {AdditionalGreatChance=100,NormalDivisor=1}};
        Check.True(greatOnly.CapacityOptions().All(option=>option.GetValueOrDefault(10u)+option.GetValueOrDefault(11u)==5));
        var noSoulChance=definition with {Row=definition.Row with {SoulNormalChance=0}};
        Check.True(noSoulChance.CapacityOptions().All(option=>!option.ContainsKey(12)));
        var noGreatSoul=definition with {Row=definition.Row with {SoulGreatChance=0}};
        Check.True(noGreatSoul.CapacityOptions().All(option=>option[12]==3));
        var sharedIdentity=definition with {Row=definition.Row with {Additional=[3037],SoulId=3037}};
        Check.Equal(84u,sharedIdentity.CapacityOptions()[0][3037]);Check.Equal(1,sharedIdentity.CapacityOptions()[0].Count);
        for(int seed=0;seed<20;seed++)
        {
            var first=definition.Roll(new Random(seed));var second=definition.Roll(new Random(seed));
            Check.True(first.Count==second.Count && first.All(p=>second.GetValueOrDefault(p.Key)==p.Value));
            Check.True(options.Any(option=>first.All(pair=>option.GetValueOrDefault(pair.Key)>=pair.Value)));
        }
    }
    private static void DestructionRestrictions()
    {
        const string price="[rate]\n500 300 200\n";
        string specific="[particular item]\n[input index]\n100\n[output index]\n3333 1000 7\n[/particular item]\n";
        var fixedRule=LocalEquipmentCraftCatalog.ParseDestructionRules(DestructionText()+specific,price,PiecesText());
        var fixedDefinition=fixedRule.Prepare(Equipment(),"[value]\n10000\n");
        Check.Equal(7u,fixedDefinition.Roll(new Random(1))[3333]);
        Check.Equal(1,fixedDefinition.CapacityOptions().Length);Check.Equal(7u,fixedDefinition.CapacityOptions()[0][3333]);
        Check.Equal(1,fixedDefinition.CapacityOptions()[0].Count);
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseDestructionRules(DestructionText()+specific.Replace("1000 7","999 7"),price,PiecesText())
            .Prepare(Equipment(),"[value]\n10000\n"));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseDestructionRules(DestructionText(),price,PiecesText().Replace("999 900","100 900"))
            .Prepare(Equipment(),"[value]\n10000\n"));
        foreach(string invalid in new[]{DestructionText().Replace("3037 3037 3037","3038 3037 3037"),
            DestructionText().Replace("[cube creation const]\n100","[cube creation const]\n0"),
            DestructionText().Replace("[additional result]\n","[additional result]\n1 "),
            DestructionText().Replace("20 50 25 20","20 50 101 20"),
            DestructionText()+specific.Replace("[/particular item]","")})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseDestructionRules(invalid,price,PiecesText()));
    }
    private sealed class SequenceRandom(int[] values):Random
    {
        private int _at;internal List<int> Bounds{get;}=[];
        public override int Next(int maximum){Bounds.Add(maximum);int value=values[_at++];Check.True(value>=0 && value<maximum);return value;}
    }
    private static string PiecesText()=>"[equipment piece drop info]\n[piece list]\n999 900\n[/piece list]\n[/equipment piece drop info]\n";
    private static string DestructionText()=>"[cube index]\n`[no element]` 3037 3037 3037 3037 3037 3037 3037 3037 3037 3037\n"+
        "[cube creation const]\n100 1.5 1.5 1.5 1.5 1.5 1.5 1.5 1.5\n[additional result]\n0 0 0 0 0 0 2 10 11 0\n"+
        "[additional result const]\n0 0 0 0 0 0 20 50 25 20 0\n[additional result expand]\n0 0 0 0 0 0 1 12 0\n"+
        "[additional result expand const]\n0 0 0 0 0 0 40 10 50 0\n[exclude additional result expand]\n[event result]\n";

    private static string Row(int index)
    {
        string[] values=Enumerable.Repeat("0",24).ToArray();
        values[0]="0.125";values[8]=((index+1)*1000).ToString(CultureInfo.InvariantCulture);
        values[9]=((index+1)*2000).ToString(CultureInfo.InvariantCulture);
        values[10]="2";values[11]="3";values[12]="3";values[13]="0";
        values[14]="3037";values[15]=((index+1)*10).ToString(CultureInfo.InvariantCulture);
        return string.Join(' ',values);
    }
    internal static string UpgradeText()=>"[table]\n[table type]\n`normal` "+string.Join(' ',Enumerable.Range(0,31).Select(Row))+"\n[/table]\n"+
        "[notice]\n12\n[cost weights by rarity]\n1 1 1 1 1.3 1 1 1\n[cost weights by rarity 100lv]\n1 1 1 1 1.4 1 1 1\n"+
        "[type]\n1.2 0 1 1 1 1 1 1 1 1 1 1 1\n[cost]\n0 2 3\n[cost 100lv]\n4 4 4 4 4\n"+
        "[destroy level by rarity]\n`common` 8\n[disjoint bonus item]\n3243\n[equip level const]\n2\n"+
        "[upgrade failed bonus weight by rarity]\n`epic` 1.42\n[upgrade const for bonus item count]\n1\n[correction grade by rarity]\n`epic` 1\n"+
        "[cost weight by upgrade level]\n0 1.1 1.3 18 16 16\n";
    internal static string ForgeText()=>"[table]\n2 1 10000 1 3 2 5000 1.11 4 3 5000 1.21 6 4 3000 1.32 8 5 3000 1.42 13 9 1500 1.53 18 12 1500 1.63 25 18 2500 1.74\n"+
        "[separate upgrade max]\n8\n[level]\n8\n[item weights by grade]\n1 3326 1 50 3326 40\n"+
        "[item weights by grade 100lv]\n96 3326 51 100 3326 51\n[item weights by rarity]\n0.4 0.7 1 1.25 1.4 1.1 1.3 1.4\n"+
        "[item weights by rarity 100lv]\n0.4 0.7 1 1.4 1.4 1.1 1.4 1.4\n";
}
