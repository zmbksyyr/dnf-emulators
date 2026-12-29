// DNF100CN-Perfect · FreshRoot f1a95c5ee4787c09cfabbfff4e4ba9382382cd46
// CompanionLearning.cs / FixedSkillLevels.cs. Costs and grants come from the active S9A1 PVF.
using System.Collections.Immutable;

namespace Serve100.Game;

public static partial class LocalCompanionRoster
{
    private const int BasicAttack=174;

    public static ImmutableArray<LocalLearnedSkill> Skills(int id,int level,ILocalSkillCatalog catalog,
        ILocalProgressionCatalog progression,LocalCompanionSituation situation=default)
    {
        if(level is <1 or >100)throw new ArgumentOutOfRangeException(nameof(level));
        var profile=Profile(id);
        byte grow=Career(id,level);
        var learned=Learn(profile,(byte)level,grow,catalog,progression);
        var selected=Select(profile with {Grow=grow},level,learned,situation,catalog);
        return [..selected.OrderBy(s=>s.Key).Select(s=>new LocalLearnedSkill(
            checked((ushort)s.Key),checked((byte)s.Value.Level),checked((ushort)s.Value.Slot)))];
    }

    private static Dictionary<int,(int Level,int Slot)> Learn(LocalCompanionProfile profile,byte level,
        byte grow,ILocalSkillCatalog catalog,ILocalProgressionCatalog progression)
    {
        byte job=profile.Job;
        var plan=Plans[(job,profile.Grow)];
        var initial=LocalGameplayProfile.Empty with {Skills=catalog.Initial(job),Initialized=true};
        // Player advancement requires a complete named .chr branch. A companion can
        // instead come from the AIC catalog (e.g. male gunner branch 5 is unnamed in
        // this client). Never use the placeholder .chr grants for such a companion.
        bool native=profile.Grow==0||catalog.SupportsBranch(job,profile.Grow);
        var advanced=native?LocalSkillsRules.Advance(job,level,initial,grow,catalog)
            :initial with {Progression=initial.Progression with {GrowType=grow}};
        int first=grow>=16?AwakeningSlots[profile.Id-1].First:0;
        var retired=grow>=48?Retired[job]:Array.Empty<int>();
        var learned=advanced.Skills.Where(s=>!retired.Contains(s.Id))
            .ToDictionary(s=>(int)s.Id,s=>(Level:(int)s.Level,Slot:(int)s.Slot));
        if(!native)
        {
            // CharStore.Branch.cs uses the template's own creation and awakening
            // grants. Only retain ranks with a matching local skill definition.
            foreach(var (skill,rank,required,stage) in CareerGrants[profile.Id-1])
            {
                if(required>level||stage>(grow>>4)||retired.Contains(skill))continue;
                if(rank==0){learned.Remove(skill);continue;}
                if(catalog.Get(job,skill) is not {} definition||!definition.Available(advanced))continue;
                int allowed=Math.Min((int)rank,definition.Cap(level,grow));
                if(allowed>learned.GetValueOrDefault((int)skill).Level)learned[skill]=(allowed,0);
            }
        }
        int sp=0,tp=0;
        for(byte current=1;current<=level;current++)
        {
            sp+=progression.SkillPointsAtLevel(current);
            tp+=progression.TraitPointsAtLevel(current);
        }

        // The fixed ranks apply to prerequisite checks and the temporary APC projection only.
        void FixedRank(int id,int rank)
        {
            if(id>0&&learned.TryGetValue(id,out var previous))learned[id]=(rank,previous.Slot);
        }
        FixedRank(BasicAttack,level);
        if(level>=50)FixedRank(first,1+(level-50)/5);

        var targets=new List<(int Id,int Limit,LocalSkillDefinition Rule)>(plan.Length);
        var minimum=new Dictionary<int,int>();
        foreach(var (id,target) in plan)
        {
            if(target<=0||id is <=0 or >=512 or BasicAttack or >=191 and <=194||id==first
                ||retired.Contains(id)||catalog.Get(job,(ushort)id) is not {Purchasable:true} rule
                ||!rule.Available(advanced))continue;
            int limit=Math.Min(target,rule.Cap(level,grow));
            if(limit<=learned.GetValueOrDefault(id).Level)continue;
            targets.Add((id,limit,rule));
            foreach(var prior in rule.Prerequisites)
                minimum[prior.Id]=Math.Max(minimum.GetValueOrDefault(prior.Id),(int)prior.Level);
        }

        // Selection remaps the bar after training. New entries need only their rank here.
        void Train(bool foundations)
        {
            bool changed;
            do
            {
                changed=false;
                foreach(var (id,limit,rule) in targets)
                {
                    int goal=foundations?Math.Min(limit,minimum.GetValueOrDefault(id,1)):limit;
                    var (rank,slot)=learned.GetValueOrDefault(id);
                    if(rank>=goal||rule.Prerequisites.Any(p=>learned.GetValueOrDefault((int)p.Id).Level<p.Level))continue;
                    while(rank<goal)
                    {
                        int cost=rule.UsesTp?rule.TpCost(rank+1):rule.Cost(rank+1);
                        if(cost<0||cost>(rule.UsesTp?tp:sp))break;
                        if(rule.UsesTp)tp-=cost;else sp-=cost;
                        learned[id]=(++rank,slot);
                        changed=true;
                    }
                }
            }while(changed);
        }
        Train(true);
        Train(false);
        return learned;
    }
}
