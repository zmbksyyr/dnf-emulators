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
        yield return("Operation Hope 6170 accepts only the expected NPC hand-in after 6045 at level 95",HopeIntroduction);
        yield return("Raid entrance NPC quests enforce level, prerequisites and exact gold rows",RaidEntrance);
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

    private static Task HopeIntroduction()
    {
        string text=LocalGameplayRulesTests.MeetNpc.Replace("[normal]","[side]",StringComparison.Ordinal)
            .Replace("[sub type]\n-1","[sub type]\n1",StringComparison.Ordinal)
            .Replace("100\n[/int data]","611\n[/int data]",StringComparison.Ordinal)
            .Replace("1 90","95 10000",StringComparison.Ordinal)
            +"[npc index]\n607\n[complete npc index]\n611\n[pre required quest]\n6045\n[/pre required quest]\n"
            +"[reward type]\n`[item]`\n[reward int data]\n0 0\n[/reward int data]\n";
        var hope=LocalQuestCatalog.Parse(6170,text);
        Check.True(hope is {Kind:LocalQuestKind.MeetNpc,Subtype:1,Grade:"side",MinimumLevel:95}&&hope.Rewards.IsEmpty);
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(6171,text));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(6170,text.Replace("6045","6044",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(6170,text.Replace("611","612",StringComparison.Ordinal)));
        var prior=LocalQuestCatalog.Parse(6045,LocalGameplayRulesTests.MeetNpc.Replace("[normal]","[epic]",StringComparison.Ordinal)
            .Replace("1 90","94 10000",StringComparison.Ordinal).Replace("100\n[/int data]","469\n[/int data]",StringComparison.Ordinal));
        var catalog=new LocalGameplayRulesTests.QuestCatalog(prior,hope);
        var actor=Character(1) with {Level=95};
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]);
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Accept(actor,assets,hope,catalog));
        actor=LocalQuestsRules.MarkCompleted(actor,prior);
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Accept(actor with {Level=94},assets,hope,catalog));
        var accepted=LocalQuestsRules.Accept(actor,assets,hope,catalog);
        Check.Equal(1U,LocalQuestsRules.Remaining(accepted,assets,hope,catalog));
        var met=LocalQuestsRules.Trigger(accepted,assets,hope,0,0,catalog);
        Check.Equal(0U,LocalQuestsRules.Remaining(met,assets,hope,catalog));
        var state=LocalQuestsRules.MarkCompleted(met,hope).Gameplay.Quests;
        Check.True(state.Cleared[6045]==1&&state.Cleared[6170]==1&&!state.Active.ContainsKey(6170));
        return Task.CompletedTask;
    }

    private static Task RaidEntrance()
    {
        string Intro(string grade,int npc,int complete,int target,int subtype,int previous,int gold)=>
            LocalGameplayRulesTests.MeetNpc.Replace("[normal]","["+grade+"]",StringComparison.Ordinal)
                .Replace("[sub type]\n-1","[sub type]\n"+subtype,StringComparison.Ordinal)
                .Replace("100\n[/int data]",target+"\n[/int data]",StringComparison.Ordinal)
                .Replace("1 90","95 10000",StringComparison.Ordinal)
                +$"[npc index]\n{npc}\n[complete npc index]\n{complete}\n"
                +(previous==0?"":$"[pre required quest]\n{previous}\n[/pre required quest]\n")
                +$"[reward type]\n`[item]`\n[reward int data]\n0 {gold}\n[/reward int data]\n";
        var fiend=LocalQuestCatalog.Parse(8672,Intro("side",28,618,618,1,0,0)+"[name]\n`[超时空漩涡]奔赴前线`\n");
        var prepare=LocalQuestCatalog.Parse(8925,Intro("mission",8001,-1,8001,-1,6211,100));
        var isys=LocalQuestCatalog.Parse(8935,Intro("side",8001,-1,8001,-1,8925,100));
        Check.True(fiend.Name=="[超时空漩涡]奔赴前线"&&fiend.GoldAward==0&&fiend.Required.IsEmpty);
        Check.True(prepare.GoldAward==100&&isys.GoldAward==100&&prepare.Rewards.IsEmpty&&isys.Rewards.IsEmpty);
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(8672,Intro("side",28,619,619,1,0,0)));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(8925,Intro("mission",8001,-1,8001,-1,6211,101)));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(8935,Intro("side",8001,-1,8001,-1,6211,100)));
        var prior=LocalQuestCatalog.Parse(6211,LocalGameplayRulesTests.MeetNpc);
        var catalog=new LocalGameplayRulesTests.QuestCatalog(prior,fiend,prepare,isys);
        var actor=Character(1) with {Level=95};
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]);
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Accept(actor with {Level=94},assets,fiend,catalog));
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Accept(actor,assets,prepare,catalog));
        actor=LocalQuestsRules.MarkCompleted(actor,prior);
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Accept(actor,assets,isys,catalog));
        foreach(var gate in new[]{fiend,prepare,isys})
        {
            actor=LocalQuestsRules.Accept(actor,assets,gate,catalog);
            Check.Equal(1u,LocalQuestsRules.Remaining(actor,assets,gate,catalog));
            actor=LocalQuestsRules.Trigger(actor,assets,gate,0,0,catalog);
            Check.Equal(0u,LocalQuestsRules.Remaining(actor,assets,gate,catalog));
            actor=LocalQuestsRules.MarkCompleted(actor,gate);
            Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Accept(actor,assets,gate,catalog));
        }
        return Task.CompletedTask;
    }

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
        string episode=LocalGameplayRulesTests.MeetNpc.Replace("[normal]","[episode]",StringComparison.Ordinal);
        foreach(ushort id in new ushort[]{6061,6229,12173,12408})
            Check.Equal(LocalQuestKind.MeetNpc,LocalQuestCatalog.Parse(id,episode).Kind);
        foreach(string flag in new[]{"[account quest]\n","[event]\n1\n","[exposed by npc]\n0\n"})
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(12173,episode+flag));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(6229,episode.Replace("[episode]","[daily]",StringComparison.Ordinal)));
        string introduction=episode.Replace("[sub type]\n-1","[sub type]\n1",StringComparison.Ordinal)
            .Replace("100\n[/int data]","100000320\n[/int data]",StringComparison.Ordinal)
            .Replace("1 90","100 10000",StringComparison.Ordinal)
            +"[npc index]\n100000327\n[complete npc index]\n100000320\n[pre required quest]\n12167\n[/pre required quest]\n[reward type]\n`[item]`\n[reward int data]\n0 0\n[/reward int data]\n";
        // Only this exact Oculus objective permits subtype1; ordinary episode
        // support does not weaken subtype or target validation.
        Check.Equal(LocalQuestKind.MeetNpc,LocalQuestCatalog.Parse(6225,introduction).Kind);
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(6226,introduction));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(6225,introduction.Replace("100000320","100000321",StringComparison.Ordinal)));
        return Task.CompletedTask;
    }
}
