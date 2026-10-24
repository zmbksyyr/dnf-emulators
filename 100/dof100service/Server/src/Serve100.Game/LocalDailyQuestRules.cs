using System.Globalization;

namespace Serve100.Game;

// Character-owned daily collection cycle. The six-o'clock boundary reuses the
// server's existing game day; it is a compatibility policy, not a proven N9 timer.
public static class LocalDailyQuestRules
{
    public static bool IsKnown(ushort id)=>id is 2683 or 2901 or 2902 or 4099 or 4100 or 8714 or 10019;
    public static bool Supported(LocalQuestDefinition q)=>IsKnown(q.Id)&&q.UnsupportedReason is null
        &&q.Grade=="daily mission"&&q.Kind==LocalQuestKind.Seeking&&q.Parent==0&&q.Children.IsEmpty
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
        if(!Supported(q))return "quest:"+q.Id;
        if(profile.Quests.DailyDay==0)throw new InvalidDataException("Daily quest cycle was not prepared");
        return FormattableString.Invariant($"quest-daily:{q.Id}:{profile.Quests.DailyDay}");
    }
}
