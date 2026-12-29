using System.Globalization;

namespace Serve100.Game;

// Character-owned daily collection cycle. UTC+8 06:00 is a confirmed game rule
// and uses the existing game-day calculation. Legacy-save migration is separate.
public static class LocalDailyQuestRules
{
    public static bool Supported(LocalQuestDefinition q)=>q.UnsupportedReason is null
        &&(q.Grade=="daily mission"&&q.Kind is LocalQuestKind.Seeking or LocalQuestKind.HuntEnemy or LocalQuestKind.HuntMonster
            ||q.Grade=="auto daily mission"&&q.Kind==LocalQuestKind.HuntMonster
            ||q.Grade=="daily mission"&&q.Id==8746&&q.Kind==LocalQuestKind.RaidClear
            ||q.Grade=="daily mission"&&q.Id is 6117 or 8926&&q.Kind is LocalQuestKind.HuntMonster or LocalQuestKind.ClearCondition
            ||q.Grade=="side"&&q.Id is >=6051 and <=6060)
        &&q.Parent==0&&q.Children.IsEmpty
        &&q.AwakeningAward is null&&q.AdvancementChain==0&&q.CascadeClear.IsEmpty;

    public static LocalGameplayProfile Refresh(LocalGameplayProfile profile,ILocalQuestCatalog quests,DateTimeOffset now,bool force=false)
    {
        var state=profile.Quests;long prior=state.DailyDay;
        if(prior!=0&&!DateOnly.TryParseExact(prior.ToString(CultureInfo.InvariantCulture),"yyyyMMdd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _))
            throw new InvalidDataException("Saved daily quest period is invalid");
        bool Relevant(ushort id)=>quests.Get(id) is {} q&&Supported(q);
        if(prior==0&&!force&&!state.Cleared.Keys.Any(Relevant)&&!state.Active.Keys.Any(Relevant))return profile;
        long day=LocalProgressionRules.DayKey(now);
        // A backward clock cannot reopen an already claimed period. Old saves
        // without a day keep their clear flags for this first observed day.
        if(day<=prior)return profile;
        var cleared=prior==0?state.Cleared:state.Cleared.RemoveRange(state.Cleared.Keys.Where(Relevant));
        return profile with {Quests=state with {DailyDay=day,Cleared=cleared}};
    }

    public static string CompletionKey(LocalGameplayProfile profile,LocalQuestDefinition q)
    {
        if(q.PetQuest?.Output!=null)return LocalPetQuestRules.CompletionKey(profile,q);
        // 放弃后可以重学同一副职业；凭据不可删除，所以用放弃次数区分每一轮。
        if(LocalExpertJobRules.Route(q.Id) is not null&&profile.ExpertJob is {Abandoned:>0} expert)
            return FormattableString.Invariant($"quest-expert:{q.Id}:{expert.Abandoned}");
        if(!Supported(q))return "quest:"+q.Id;
        if(profile.Quests.DailyDay==0)throw new InvalidDataException("Daily quest cycle was not prepared");
        return FormattableString.Invariant($"quest-daily:{q.Id}:{profile.Quests.DailyDay}");
    }
}
