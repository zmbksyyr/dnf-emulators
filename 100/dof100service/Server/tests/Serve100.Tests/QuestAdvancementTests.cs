using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class QuestAdvancementTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Quest advancement native grow-number index and ordered stages preserve branch and reject skips",Stages);
        yield return("Quest advancement resource alternatives preserve exact targets and unsupported reward effects",Resources);
    }

    private static string Resource(int chain,int stage,string target="")=>$"""
        [grade]
        `[achievement]`
        [level]
        75 10000
        [type]
        `[clear map]`
        [sub type]
        -1
        [int data]
        95264
        [/int data]
        [job]
        `[swordman]`
        [grow type]
        1
        [grow number]
        0
        [job change quest]
        {chain}
        [reward type]
        `[awakening type]`
        [reward int data]
        {stage}
        [/reward int data]
        {target}
        """;

    private static LocalCharacter Character(byte packed,byte job=0)=>new(1,0,"ADVANCEMENT",job,100,1,0,
        new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"SYNTHETIC")
        {Gameplay=new([],new(0,100,0,packed,156,156,0,100,100),LocalQuestState.Empty,true)};

    private static Task Stages()
    {
        Check.Bytes(Convert.FromHexString("011719000403020100020302085B000166EF000102085B000166EF0001"),
            LocalQuestsPackets.AwakeningCompleted(6423,0x01020304,3,[new(102,239,1),new(8,91,1)]));
        Check.Throws<ProtocolException>(()=>LocalQuestsPackets.AwakeningCompleted(6423,0,4,[]));
        for(byte stage=1;stage<=3;stage++)
        {
            var quest=LocalQuestCatalog.Parse((ushort)(4900+stage),Resource(stage+1,stage));
            var character=Character((byte)(1|((stage-1)<<4)));
            Check.True(LocalQuestAdvancement.AcceptanceIssue(character,quest) is null);
            Check.Equal((byte)(1|(stage<<4)),LocalQuestAdvancement.RewardGrowType(character,quest));
            foreach(byte other in new byte[]{0,1,2,3}.Where(value=>value!=stage-1))
                Check.Throws<InvalidDataException>(()=>LocalQuestAdvancement.RewardGrowType(Character((byte)(1|(other<<4))),quest));
            Check.Throws<InvalidDataException>(()=>LocalQuestAdvancement.RewardGrowType(Character((byte)(2|((stage-1)<<4))),quest));
            Check.Throws<InvalidDataException>(()=>LocalQuestAdvancement.RewardGrowType(character with {Job=1},quest));
        }
        var second=LocalQuestCatalog.Parse(4929,Resource(3,2));
        var catalog=new LocalGameplayRulesTests.QuestCatalog(second);
        Check.True(LocalQuestsRules.AcceptanceIssue(Character(0x11),second,catalog) is null,
            "Native grow number zero must not require awakening stage zero");
        Check.True(LocalQuestsRules.AcceptanceIssue(Character(0x01),second,catalog) is not null);
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(4929,Resource(3,1)));
        return Task.CompletedTask;
    }

    private static Task Resources()
    {
        string shared=Resource(2,1,"[target character]\n`[demonic swordman]` 0 0 `[creator mage]` 0 0\n[/target character]")
            .Replace("[job]\n`[swordman]`","[job]\n`[all]`",StringComparison.Ordinal)
            .Replace("[grow type]\n1","[grow type]\n-1",StringComparison.Ordinal);
        var special=LocalQuestCatalog.Parse(2680,shared);
        foreach(byte job in new byte[]{9,10})Check.Equal((byte)0x10,LocalQuestAdvancement.RewardGrowType(Character(0,job),special));
        Check.Throws<InvalidDataException>(()=>LocalQuestAdvancement.RewardGrowType(Character(1),special));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(6423,Resource(4,3)+"\n[check skill on clear]\n1\n[/check skill on clear]\n"));
        var effects=LocalQuestCatalog.Parse(6423,Resource(4,3)+"\n[check skill on clear]\n0 319 `maximum refund` 11 52 `sp discount`\n[/check skill on clear]\n[casecade clear]\n6413\n[/casecade clear]\n");
        Check.True(effects.CascadeClear.SequenceEqual(new ushort[]{6413}));
        Check.True(effects.SkillEffects.SequenceEqual(new[]{new LocalSkillQuestEffect(0,319,false,true),new LocalSkillQuestEffect(11,52,true,false)}));
        // First-awakening material steps remain ordinary inventory-owned tasks.
        string material=Resource(2,1).Replace("[clear map]","[seeking]",StringComparison.Ordinal)
            .Replace("95264","3052 10",StringComparison.Ordinal);
        var collection=LocalQuestCatalog.Parse(977,material);
        Check.True(collection.Materials.SequenceEqual(new[]{new LocalQuestItemRequirement(3052,10)}));
        Check.Equal((byte)0x11,LocalQuestAdvancement.RewardGrowType(Character(1),collection));
        return Task.CompletedTask;
    }
}
