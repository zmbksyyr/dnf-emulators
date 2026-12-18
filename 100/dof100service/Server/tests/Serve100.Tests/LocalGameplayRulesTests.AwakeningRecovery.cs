using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    private sealed class AwakeningCatalog(LocalSkillDefinition skill):ILocalSkillCatalog
    {
        public LocalSkillDefinition? Get(byte job,ushort id)=>job==0&&id==skill.Id?skill:null;
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[];
        public ImmutableArray<LocalSkillDefinition> SecondAwakenings(byte job)=>job==0?[skill]:[];
    }

    private static async Task AwakeningRecovery()
    {
        // Deliberately omit the ordinary branch cap. Cap alone could select
        // this skill for any branch, but only branch 3 owns this awakening.
        const string source="[type]\n`[active]`\n[awakening]\n2\n[required level]\n85\n[required level range]\n5\n"
            +"[maximum level]\n40\n[awakening maximum level]\n0 0 0 30 0 0 0 0 0 30 0 0 0 0 0 30 0 0\n[/awakening maximum level]\n"
            +"[purchase cost]\n200 100\n[sp discount quest]\n6413 200 100\n[/sp discount quest]\n";
        var skill=LocalSkillCatalog.Parse(238,source);
        var catalog=new AwakeningCatalog(skill);
        var original=Profile(17) with {Skills=[],Progression=Profile(17).Progression with {GrowType=0x23}};
        var cleared=original with {Quests=original.Quests with {Cleared=original.Quests.Cleared.Add(6413,1)}};
        Check.Equal(0,LocalAwakeningSkills.FreeRank(skill,100,original));
        Check.Equal(0,LocalAwakeningSkills.FreeRank(skill,84,cleared));
        Check.Equal(1,LocalAwakeningSkills.FreeRank(skill,85,cleared));
        Check.Equal(4,LocalAwakeningSkills.FreeRank(skill,100,cleared));
        Check.Equal(5,LocalAwakeningSkills.FreeRank(skill,100,cleared,true));
        foreach(byte grow in new byte[]{0x13,0x21,0x35})
            Check.True(LocalSkillsRules.Advance(0,100,cleared,grow,catalog).Skills.IsEmpty);
        foreach(var excluded in new[]{skill with {SecondAwakening=false},skill with {Active=false},
            skill with {QuestDiscount=new(6413,[200,90])},skill with {Costs=[0],QuestDiscount=new(6413,[0])},
            skill with {Prerequisites=[new(10,1)]}})
            Check.True(LocalSkillsRules.Advance(0,100,cleared,0x23,new AwakeningCatalog(excluded)).Skills.IsEmpty);
        ImmutableArray<LocalSkillQuestEffect> effects=[new(0,238,true,false)];
        var granted=LocalSkillsRules.ApplyQuestEffects(0,100,original,cleared,effects,catalog);
        Check.Equal(new LocalLearnedSkill(238,4,102),granted.Skills.Single());
        Check.Equal((ushort)17,granted.Progression.Sp);
        var paid=original with {Skills=[new(238,2,5)]};
        var settled=LocalSkillsRules.ApplyQuestEffects(0,100,paid,cleared with {Skills=paid.Skills},effects,catalog,true);
        Check.Equal(new LocalLearnedSkill(238,5,5),settled.Skills.Single());
        Check.Equal((ushort)317,settled.Progression.Sp);
        Check.Equal((ushort)317,LocalSkillsRules.ApplyQuestEffects(0,100,settled,settled,effects,catalog,true).Progression.Sp);
        Check.Equal((byte)5,LocalSkillResetRules.Reset(0,100,settled,0,catalog,true).Skills.Single().Level);
        SkillError(18,()=>LocalSkillsRules.Train(0,100,granted,new(0,0,[new(238,1,true)]),catalog));

        // An isolated fixture models a legacy owner with two ordinary pages
        // and an existing duel page. The generic writer must stay restrictive.
        var fixture=await QuestCinematicTests.Fixture.Create("awakening-recovery");
        var legacy=cleared with {Progression=cleared.Progression with {GrowType=0x33},Skills=[new(100,2,102)],
            SkillStyles=new(1,new([new(238,1,7)],37,9)),DuelSkills=new([],19,4)};
        fixture.Sql($"UPDATE local_entry_characters SET level=100,gameplay_json='{JsonSerializer.Serialize(legacy)}'");
        await fixture.Reconnect(Guid.NewGuid());
        var now=DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var actor=fixture.Account.Selected!;
        var repaired=LocalAwakeningSkills.Recover(actor,fixture.Account.Premium,catalog,now);
        Check.Equal(new LocalLearnedSkill(238,4,103),repaired.Skills.Single(s=>s.Id==238));
        Check.Equal(new LocalLearnedSkill(238,4,7),repaired.SkillStyles!.Other.Skills.Single());
        Check.Equal((ushort)37,repaired.SkillStyles.Other.Sp);Check.Equal((ushort)9,repaired.SkillStyles.Other.Tp);
        Check.Equal((byte)4,repaired.DuelSkills!.Skills.Single().Level);
        Check.Equal((ushort)19,repaired.DuelSkills.Sp);
        var bonus=LocalAwakeningSkills.Recover(actor,new(0,now.ToUnixTimeSeconds()+10),catalog,now);
        Check.Equal((byte)5,bonus.SkillStyles!.Other.Skills.Single().Level);
        Check.Equal((byte)4,bonus.DuelSkills!.Skills.Single().Level);
        Check.Throws<InvalidDataException>(()=>LocalSkillStyles.ValidateTransition(actor.Gameplay,repaired));
        var initialized=repaired with {Progression=LocalProgressionRules.RefreshFatigue(repaired.Progression,now)};
        var forged=initialized with {SkillStyles=repaired.SkillStyles with {Other=repaired.SkillStyles.Other with {Sp=38}}};
        LocalAwakeningSkills.ValidateRecovery(fixture.Account,actor with {Gameplay=initialized},catalog,new(now,false,null));
        Check.Throws<InvalidDataException>(()=>LocalAwakeningSkills.ValidateRecovery(fixture.Account,actor with {Gameplay=forged},catalog,new(now,false,null)));
        var executor=new LocalSkillsExecutor(fixture.Store,catalog,new ProgressionCatalog(),new FoundationExecutor(),()=>now);
        string pending=fixture.Facts();
        using(var rollback=(await executor.ExecuteAsync(new LocalGameplayInitializeCommand(),fixture.Context(),default)).Prepared)
            Check.True(rollback is not null);
        Check.Equal(pending,fixture.Facts());
        using(var write=(await executor.ExecuteAsync(new LocalGameplayInitializeCommand(),fixture.Context(),default)).Prepared)
            Check.True(write is not null&&write.Commit() is null);
        await fixture.Reconnect(Guid.NewGuid());
        var saved=fixture.Account.Selected!.Gameplay;
        Check.True(saved.Skills.SequenceEqual(repaired.Skills)&&saved.SkillStyles!.Other.Skills.SequenceEqual(repaired.SkillStyles.Other.Skills));
        Check.Equal((ushort)17,saved.Progression.Sp);Check.Equal((byte)1,saved.SkillStyles!.Active);
        Check.True(saved.DuelSkills!.Skills.SequenceEqual(repaired.DuelSkills.Skills));
        var replay=await executor.ExecuteAsync(new LocalGameplayInitializeCommand(),fixture.Context(),default);
        Check.True(replay.Prepared is null&&replay.Outcome is LocalGameplayOutcome {Result:LocalGameplayStatus.Unchanged});
    }
}
