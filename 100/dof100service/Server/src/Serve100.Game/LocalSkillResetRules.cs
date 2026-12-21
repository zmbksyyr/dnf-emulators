using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>Plans a reset from saved ranks and balances; it never rebuilds a lifetime SP allowance.</summary>
public static class LocalSkillResetRules
{
    public static LocalSkillTrainingPlan Reset(byte job,byte level,LocalGameplayProfile profile,byte tree,ILocalSkillCatalog catalog,bool skillMaster=false)
    {
        LocalSkillStyles.RequireSelected(profile,tree);
        if(tree is not (0 or 1) || !profile.Initialized || job>15 || level==0
            || profile.Progression.GrowType>0x3f || (profile.Progression.GrowType&15)>5)
            throw new LocalSkillRuleException("Unsupported reset tree or uninitialized character gameplay",7);
        LocalSkillsRules.Validate(profile.Skills);
        var initial=catalog.Initial(job);
        LocalSkillsRules.Validate(initial);
        var initialLevels=initial.ToDictionary(s=>s.Id,s=>s.Level);
        var grants=catalog.AdvancementGrants(job,level,profile.Progression.GrowType).ToDictionary(g=>g.Id,g=>g.Level);
        var refunds=ImmutableArray.CreateBuilder<LocalSkillTrainingEntry>();
        foreach(var saved in profile.Skills)
        {
            var definition=catalog.Get(job,saved.Id);
            // No provenance means no refund. Train's final-set validation also
            // rejects unknown retained skills when other ranks would change.
            if(definition is null || !definition.Purchasable)continue;
            LocalSkillsRules.ValidateDefinition(definition);
            int free=Math.Max(definition.FreeLevel,Math.Max(initialLevels.GetValueOrDefault(saved.Id),grants.GetValueOrDefault(saved.Id)));
            free=Math.Max(free,LocalAwakeningSkills.FreeRank(definition,level,profile,skillMaster));
            if(saved.Level>free)refunds.Add(new(saved.Id,checked((byte)(saved.Level-free)),true));
        }
        if(refunds.Count==0)
            return new(profile.Skills,profile.Progression.Sp,profile.Progression.Tp,[],tree,0);
        // One final-set batch retains prerequisites or rejects the whole reset;
        // the existing refund path applies per-rank quest discounts and separate SP/TP bounds.
        return LocalSkillsRules.Train(job,level,profile,new(tree,0,refunds.ToImmutable()),catalog,skillMaster);
    }
}
