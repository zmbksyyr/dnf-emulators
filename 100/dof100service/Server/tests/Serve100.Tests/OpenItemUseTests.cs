using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

/// <summary>道具使用不设字段清单：只有效果无人执行时才拒绝。</summary>
internal static class OpenItemUseTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Consumables ignore unknown metadata and keep unlimited, dungeon scope and summon rules",Consumables);
        yield return("Growth, fatigue, capsule and level tickets read only their effect fields",Dedicated);
        yield return("Item use failures always show Chinese text",Notices);
    }
    private static LocalPotionDefinition? Get(string text)
    {
        var catalog=new LocalPvfPotionCatalog();
        return catalog.Prepare(PotionTests.Template(9),text)?catalog.GetPotion(9):null;
    }
    private static Task Consumables()
    {
        string basic=PotionTests.Text();
        Check.True(Get(basic+"[some new field]\n1\n[limit dungeon]\n3\n[string data]\n`x`\n")?.Hp is not null);
        Check.True(Get(basic+"[impossible contents]\n`raid dungeon`\n[/impossible contents]\n[item category]\n`pc room`\n[/item category]\n") is not null);
        Check.Equal(5000u,Get(basic+"[unknown]\n1\n[cool time]\n5000\n")!.CooldownMilliseconds);
        var unlimited=Get(basic.Replace("`[waste]` 4","`[unlimited waste]` 0"))!;
        Check.True(unlimited.Unlimited);Check.True(!Get(basic)!.Unlimited);
        Check.True(Get(basic+"[action usable place]\n`[dungeon]`\n[/action usable place]\n")!.DungeonOnly);
        Check.True(!Get(basic+"[action usable place]\n`[dungeon]` `[village]`\n[/action usable place]\n")!.DungeonOnly);
        Check.Equal(new LocalPotionNativeApcSummon(777,33,120000,1),
            Get(PotionTests.Text("[summon apc]\n777 33 33 120000 1\n"))!.NativeApcSummon!);
        // 效果要写进存档而功能还没有的，不能白扣道具。
        Check.True(Get(basic+"[action type]\n`[add raid weekly count]` 1\n[/action type]\n") is null);
        Check.True(Get(basic+"[action type]\n`[riding]` 1\n[/action type]\n") is not null);
        Check.True(Get(PotionTests.Text("")) is null);
        return Task.CompletedTask;
    }
    private static Task Dedicated()
    {
        var item=PotionTests.Template(9);const string extra="[some new field]\n1\n[name]\n`again`\n";
        string Etc(string effect,string type="`[etc]` 0")=>"[name]\n`x`\n[stackable type]\n"+type+"\n[maximum level]\n99\n"+effect+extra;
        Check.Equal(500u,LocalExperienceItemResources.Parse(item,Etc("[increase status type]\n`[expUp]` 500\n[/increase status type]\n")).Value);
        var quest=LocalExperienceItemResources.Parse(item,Etc("[quest exp bonus rate]\n0.3\n[stat change duration]\n600000 `myself`\n"));
        Check.True(quest is {Kind:LocalExperienceItemKind.QuestGrowth,Value:30,DurationMilliseconds:600000});
        Check.Equal((ushort)20,LocalFatigueItemResources.Parse(item,Etc("[action type]\n`[add fatigue]` 20\n[/action type]\n","`[waste]` 0")).Amount);
        var capsule=LocalLevel100CapsuleResources.Parse(item,Etc("[action type]\n`[jumping lv]`\n[/action type]\n[increase status type]\n`[levelUpByTable]` 1 80 90\n[/increase status type]\n"));
        Check.Equal((byte)90,capsule.TargetLevel);Check.Equal((byte)89,capsule.MaximumLevel);
        Check.Equal((byte)99,LocalLevelTicketResources.Parse(item,Etc("[action type]\n`[level up ticket]`\n[/action type]\n")).MaximumLevel);
        return Task.CompletedTask;
    }
    private static Task Notices()
    {
        Check.Equal("道具已过期。",LocalUseItemRules.Notice("道具已过期。"));
        foreach(string? raw in new[]{null,"","Potion request is not qualified"})Check.Equal("暂时无法使用该道具，道具已保留。",LocalUseItemRules.Notice(raw));
        return Task.CompletedTask;
    }
}
