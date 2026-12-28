using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalAwakeningRecovery(DateTimeOffset CheckedAt,bool InitializeDuel,ILocalQuestCatalog? Quests);

// After 6413 the client locks the fully discounted second awakening. Its
// learned rank must therefore be present in the saved page and in N19.
public static class LocalAwakeningSkills
{
    private const ushort UpperQuest=6413;

    public static int FreeRank(LocalSkillDefinition skill,byte level,LocalGameplayProfile profile,bool skillMaster=false)
    {
        int grow=profile.Progression.GrowType&15,stage=profile.Progression.GrowType>>4;
        if(!skill.SecondAwakening||!skill.Active||!skill.OrdinarySp||skill.UsesTp
            ||skill.QuestDiscount is not {QuestId:UpperQuest} discount||profile.Quests.Cleared.GetValueOrDefault(UpperQuest)==0
            ||skill.Costs.IsDefaultOrEmpty||skill.Costs[0]<=0||!skill.Costs.SequenceEqual(discount.Amounts)
            ||stage is not (2 or 3)||grow>5||skill.SecondMaximum.Length!=18||!skill.Available(profile))return 0;
        // Some skills omit the ordinary growtype table. Cap alone then also
        // accepts other branches (e.g. job 0 / 303). Require a positive entry
        // for this exact branch and stage in the awakening table.
        int maximum=skill.SecondMaximum[grow*3+stage-1];
        return Math.Min(maximum,skill.Cap(level,profile.Progression.GrowType,skillMaster));
    }

    internal static LocalGameplayProfile GrantPage(byte job,byte level,LocalGameplayProfile profile,
        ILocalSkillCatalog catalog,bool skillMaster=false,bool recovering=false)
    {
        if(!profile.Initialized||profile.Quests.Cleared.GetValueOrDefault(UpperQuest)==0)return profile;
        var rows=profile.Skills;
        foreach(var skill in catalog.SecondAwakenings(job))
        {
            int rank=FreeRank(skill,level,profile,skillMaster);
            if(rank==0||skill.Prerequisites.Any(p=>!rows.Any(s=>s.Id==p.Id&&s.Level>=p.Level)))continue;
            var saved=rows.SingleOrDefault(s=>s.Id==skill.Id);
            if(saved is not null)
            {
                if(saved.Level<rank)rows=rows.Replace(saved,saved with {Level=checked((byte)rank)});
                continue;
            }
            // Never move shortcut keys just because an existing save is opened.
            ushort slot=102;
            while(slot<=254&&rows.Any(s=>s.Slot==slot))slot++;
            if(slot>254)
            {
                if(recovering)continue;
                throw new LocalSkillRuleException("No learned skill slot is available for second awakening",7);
            }
            rows=rows.Add(new(skill.Id,checked((byte)rank),slot));
        }
        if(rows==profile.Skills)return profile;
        LocalSkillsRules.Validate(rows);
        return profile with {Skills=rows.OrderBy(s=>s.Id).ToImmutableArray()};
    }

    // Legacy pages already cleared the quest. Never replay its reward, refund
    // historical SP, or create a new style or duel entitlement on reconnect.
    public static LocalGameplayProfile Recover(LocalCharacter character,LocalAccountPremium premium,
        ILocalSkillCatalog catalog,DateTimeOffset now)
    {
        var before=character.Gameplay;
        if(!before.Initialized||before.Quests.Cleared.GetValueOrDefault(UpperQuest)==0)return before;
        bool master=LocalPremiumRules.Remaining(premium,LocalPremiumRules.SkillMaster,now)>0;
        LocalGameplayProfile Page(LocalGameplayProfile profile,bool bonus)=>
            GrantPage(character.Job,character.Level,profile,catalog,bonus,recovering:true);
        var result=Page(before,master);
        if(before.SkillStyles is {} style)
        {
            var other=LocalSkillStyles.Other(before);
            var repaired=Page(other,master);
            if(!ReferenceEquals(other,repaired))result=result with {SkillStyles=style with {Other=LocalSkillStyles.CapturePage(repaired)}};
        }
        if(before.DuelSkills is not null)
        {
            var duel=LocalSkillBuilds.ForDuel(before);
            var repaired=Page(duel,false);
            if(!ReferenceEquals(duel,repaired))result=LocalSkillBuilds.SaveDuel(result,repaired);
        }
        return result;
    }

    public static void ValidateRecovery(LocalAccountSnapshot account,LocalCharacter next,ILocalSkillCatalog catalog,LocalAwakeningRecovery recovery)
    {
        if(account.Selected is not {} original||original.Gameplay.SkillStyles is not {} old)
            throw new InvalidDataException("Second awakening recovery requires an existing inactive page");
        var initialized=LocalGameplayInitialization.RepairComboSlots(original.Job,original.Gameplay,catalog);
        var expected=Recover(original with {Gameplay=initialized},account.Premium,catalog,recovery.CheckedAt);
        // Replay the rest of the same initialization command, including a
        // possible day rollover. A generic update cannot copy an inactive page.
        expected=LocalGameplayInitialization.RefreshDay(expected,recovery.Quests,recovery.CheckedAt,account.Premium);
        if(recovery.InitializeDuel)expected=LocalSkillBuilds.InitializeDuel(original.Job,original.Level,expected,catalog);
        if(ReferenceEquals(expected.SkillStyles,old)||!LocalAssetsRules.SameAccountFacts(
            account with {Selected=original with {Gameplay=expected}},account with {Selected=next}))
            throw new InvalidDataException("Second awakening recovery must exactly match the initialized character");
    }
}
