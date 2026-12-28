using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    // 决斗页是独立的一页；这里只造一页已有内容，不经过进决斗频道的重置。
    internal static LocalGameplayProfile CopyDuel(LocalGameplayProfile profile)=>profile with {DuelSkills=LocalSkillBuilds.Capture(profile)};
    private static Task DuelBuildFixedBudget()
    {
        var catalog=new TpSkillsCatalog();
        var rich=TpProfile() with {Progression=TpProfile().Progression with {Sp=40000}};
        var opened=LocalSkillBuilds.InitializeDuel(0,100,rich,catalog);
        Check.Equal((ushort)10770,opened.DuelSkills!.Sp);Check.Equal((ushort)51,opened.DuelSkills.Tp);
        Check.Equal(LocalSkillBuilds.DuelSpBudget,opened.DuelSkills.SpBudget);
        Check.Equal((ushort)40000,opened.Progression.Sp);Check.True(opened.Skills.SequenceEqual(rich.Skills));
        // 已按独立预算建好的页不再重置，旧的复制页重置一次。
        Check.True(ReferenceEquals(opened,LocalSkillBuilds.InitializeDuel(0,100,opened,catalog)));
        Check.Equal((ushort)10770,LocalSkillBuilds.InitializeDuel(0,100,CopyDuel(rich),catalog).DuelSkills!.Sp);
        var restored=JsonSerializer.Deserialize<LocalGameplayProfile>(JsonSerializer.Serialize(opened))!;
        Check.Equal(LocalSkillBuilds.DuelSpBudget,restored.DuelSkills!.SpBudget);
        var planned=LocalSkillBuilds.ForDuel(opened);
        Check.Equal(LocalSkillBuilds.DuelSpBudget,LocalSkillBuilds.SaveDuel(opened,planned with {Progression=planned.Progression with {Sp=9}}).DuelSkills!.SpBudget);
        // 升级得到的 SP 不进决斗页。
        Check.Equal((ushort)10770,LocalSkillBuilds.ApplyProgression(opened,opened.Progression with {Sp=41000}).DuelSkills!.Sp);
        return Task.CompletedTask;
    }
    private static Task DuelBuildBalances()
    {
        var catalog=new TpSkillsCatalog();var legacy=TpProfile();
        string json=JsonSerializer.Serialize(legacy);Check.True(!json.Contains("DuelSkills"));
        var loaded=JsonSerializer.Deserialize<LocalGameplayProfile>(json)!;
        Check.True(loaded.DuelSkills is null);
        var ordinary=ApplyTp(loaded,LocalSkillsRules.Train(0,100,loaded,new(0,0,[new(10,1,false),new(20,1,false)]),catalog));
        var copied=LocalGameplayRulesTests.CopyDuel(ordinary);
        Check.Equal((ushort)10,copied.DuelSkills!.Sp);Check.Equal((ushort)5,copied.DuelSkills.Tp);
        var planning=LocalSkillBuilds.ForDuel(copied);
        var paid=ApplyTp(planning,LocalSkillsRules.Train(0,100,planning,new(1,1,[new(10,1,false),new(20,1,false)]),catalog));
        var separate=LocalSkillBuilds.SaveDuel(copied,paid);
        Check.True(separate.Skills.SequenceEqual(ordinary.Skills));Check.Equal(ordinary.Progression,separate.Progression);
        Check.Equal((ushort)0,separate.DuelSkills!.Sp);Check.Equal((ushort)3,separate.DuelSkills.Tp);
        var reset=ApplyTp(separate,LocalSkillResetRules.Reset(0,100,separate,0,catalog));
        Check.Equal((ushort)20,reset.Progression.Sp);Check.Equal((ushort)6,reset.Progression.Tp);
        Check.Equal(separate.DuelSkills,reset.DuelSkills);
        var restored=JsonSerializer.Deserialize<LocalGameplayProfile>(JsonSerializer.Serialize(reset))!;
        Check.Equal((ushort)0,restored.DuelSkills!.Sp);Check.Equal((ushort)3,restored.DuelSkills.Tp);
        Check.Equal((byte)2,restored.DuelSkills.Skills.Single(s=>s.Id==20).Level);Check.True(restored.Skills.IsEmpty);
        var grown=LocalSkillBuilds.ApplyProgression(restored,restored.Progression with {Sp=37,Tp=8,Experience=999});
        Check.Equal((ushort)0,grown.DuelSkills!.Sp);Check.Equal((ushort)5,grown.DuelSkills.Tp);
        var replaced=LocalClassReplacementSkills.Replace(0,100,grown,2,catalog);
        Check.True(replaced.Skills.IsEmpty && replaced.DuelSkills!.Skills.IsEmpty);
        Check.Equal((ushort)37,replaced.Progression.Sp);Check.Equal((ushort)20,replaced.DuelSkills!.Sp);
        Check.Equal((ushort)8,replaced.Progression.Tp);Check.Equal((ushort)8,replaced.DuelSkills.Tp);
        var overflow=restored with {DuelSkills=restored.DuelSkills with {Tp=ushort.MaxValue}};
        Check.Throws<OverflowException>(()=>LocalSkillBuilds.ApplyProgression(overflow,overflow.Progression with {Tp=ushort.MaxValue}));
        Check.Throws<InvalidDataException>(()=>LocalSkillBuilds.Validate(restored with {DuelSkills=new([new(10,1,0),new(20,1,0)],0,0)}));
        return Task.CompletedTask;
    }
    private static Task DuelBuildSharedGrants()
    {
        var before=Profile(7) with {Skills=[new(30,2,1)],DuelSkills=new([new(30,1,13)],37,9)};
        var cleared=before with {Quests=before.Quests with {Cleared=before.Quests.Cleared.Add(400,1)}};
        var settled=LocalSkillsRules.ApplyQuestEffects(0,100,before,cleared,[new(0,30,true,false)],new ResetSkillsCatalog());
        Check.Equal((ushort)22,settled.Progression.Sp);Check.Equal((ushort)42,settled.DuelSkills!.Sp);
        Check.Equal((byte)2,settled.Skills.Single().Level);Check.Equal(new LocalLearnedSkill(30,1,13),settled.DuelSkills.Skills.Single());
        Check.Equal((ushort)9,settled.DuelSkills.Tp);
        var initial=Profile(100) with {Skills=[new(10,3,7)],DuelSkills=new([new(10,1,12)],120,9)};
        var advanced=LocalSkillsRules.Advance(0,100,initial,0x31,new AdvancementSkillsCatalog());
        Check.Equal(new LocalLearnedSkill(10,3,7),advanced.Skills.Single(s=>s.Id==10));
        Check.Equal(new LocalLearnedSkill(10,1,12),advanced.DuelSkills!.Skills.Single(s=>s.Id==10));
        foreach(ushort id in new ushort[]{11,12,13,14})
        {Check.Equal((byte)1,advanced.Skills.Single(s=>s.Id==id).Level);Check.Equal((byte)1,advanced.DuelSkills.Skills.Single(s=>s.Id==id).Level);}
        Check.Equal((ushort)100,advanced.Progression.Sp);Check.Equal((ushort)120,advanced.DuelSkills.Sp);
        Check.Equal((byte)0x31,LocalSkillBuilds.ForDuel(advanced).Progression.GrowType);
        return Task.CompletedTask;
    }
}
