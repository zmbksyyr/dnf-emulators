using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalAdvancementBranch(byte Id,string Name,ImmutableArray<int> Awakenings);

/// <summary>Offline GM changes rebuild the selected profession's free skills without completing quests.</summary>
public static class LocalGmAdvancement
{
    public static string? QuestIssue(IEnumerable<ushort> active,ILocalQuestCatalog quests)
    {
        foreach(ushort id in active)
        {
            var quest=quests.Get(id);
            if(quest is null)return $"无法核对进行中的任务 {id}，暂不能转职或觉醒。";
            if(quest.AdvancementChain!=0||quest.AwakeningAward!=null)
                return $"请先完成或放弃进行中的觉醒任务 {id}，再修改转职或觉醒。";
        }
        return null;
    }

    public static LocalGameplayProfile Plan(byte job,byte level,LocalGameplayProfile before,long branch,long stage,
        ImmutableArray<LocalAdvancementBranch> branches,ILocalSkillCatalog skills,ILocalProgressionCatalog growth,
        int bonusSp,int bonusTp)
    {
        if(!before.Initialized||job>15||level is 0 or >LocalProgressionRules.MaximumLevel)
            throw new InvalidDataException("角色成长数据未就绪，无法修改职业。");
        if(branch is <0 or >5||stage is <0 or >3||(job is 9 or 10?branch!=0:branch==0)
            ||!branches.Any(b=>b.Id==branch&&b.Awakenings.Contains((int)stage)))
            throw new InvalidDataException("当前职业不支持该转职分支或觉醒阶段。");
        int minimum=stage switch {1=>50,2=>75,3=>100,_=>1};
        if(level<minimum)throw new InvalidDataException($"该觉醒阶段需要达到 Lv.{minimum}。");
        byte grow=(byte)(branch|(stage<<4));
        if(before.Progression.GrowType==grow)
            throw new InvalidDataException("转职分支和觉醒阶段没有变化，已保留当前技能。");

        // Use the same level budget as native skill restoration, plus the saved GM bonuses.
        long sp=bonusSp,tp=bonusTp;
        for(byte n=2;n<=level;n++)
        {
            sp+=growth.SkillPointsAtLevel(n);
            tp+=growth.TraitPointsAtLevel(n);
        }
        if(bonusSp<0||bonusTp<0||sp>ushort.MaxValue||tp>ushort.MaxValue)
            throw new InvalidDataException("重置后的 SP 或 TP 超出范围，请先调整技能点加成。");
        var clean=before with {Skills=skills.Initial(job),SkillStyles=null,DuelSkills=null,
            Progression=before.Progression with {Sp=(ushort)sp,Tp=(ushort)tp}};
        var target=LocalSkillsRules.Advance(job,level,clean,grow,skills);
        var page=LocalSkillStyles.CapturePage(target);
        var result=target with {
            SkillStyles=before.SkillStyles is {} styles?styles with {Other=page with {SkillSwitches=styles.Other.SkillSwitches}}:null,
        };
        if(before.DuelSkills is {} duel)result=LocalSkillBuilds.InitializeDuel(job,level,result with {DuelSkills=duel with {SpBudget=0}},skills);
        LocalSkillBuilds.Validate(result);
        LocalSkillStyles.Validate(result);
        return result;
    }
}
