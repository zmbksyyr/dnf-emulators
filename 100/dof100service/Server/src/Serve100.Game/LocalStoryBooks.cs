using System.Collections.Immutable;

namespace Serve100.Game;

// The current selection supersedes its older roster row. Keep the original
// volume on its owner, and use the account view for offers and notifications.
public readonly record struct LocalStoryChapter(ushort Quest,bool Completed,bool ActiveElsewhere);

public static class LocalStoryBooks
{
    // Offline roster deletion has no PVF loader. This is the inverse of the 53
    // verified [story book] actions, checked against the live catalog in tests.
    public static uint BookFor(ushort quest)=>quest switch
    {
        >=2905 and <=2907=>10160467u+quest-2905,
        3100=>10149056,3101=>10149057,3102=>10149055,3103=>10149053,
        >=3104 and <=3112=>10149044u+quest-3104,3113=>10149054,
        >=3114 and <=3144=>10149058u+quest-3114,
        >=6141 and <=6144=>10162995u+quest-6141,6157=>10317368,
        _=>0
    };
    public static LocalStoryChapter? Find(LocalAccountSnapshot account,LocalCharacter selected,ushort id)
    {
        if(id is 0 or >=30000)return null;
        bool archived=account.AccountStoryBooks.TryGetValue(id,out bool done);
        done|=selected.Gameplay.Quests.Cleared.GetValueOrDefault(id)!=0;
        bool known=archived||selected.Gameplay.StoryVolumes.Contains(id)||selected.Gameplay.Quests.Active.ContainsKey(id);
        bool elsewhere=false;
        foreach(var other in account.Characters)
        {
            if(other.Id==selected.Id)continue;
            done|=other.Gameplay.Quests.Cleared.GetValueOrDefault(id)!=0;
            known|=other.Gameplay.StoryVolumes.Contains(id);
            elsewhere|=other.Gameplay.Quests.Active.ContainsKey(id);
        }
        return known||done||elsewhere?new(id,done,elsewhere):null;
    }

    public static LocalStoryChapter[] Read(LocalAccountSnapshot account,LocalCharacter selected,IEnumerable<ushort> ids)
        =>ids.Distinct().Order().Select(id=>Find(account,selected,id)).OfType<LocalStoryChapter>().ToArray();

    // Never pass the offer view to the character store. The only writer of
    // StoryVolumes is the verified inventory debit for the source book.
    public static LocalCharacter ForOffers(LocalCharacter selected,IEnumerable<LocalStoryChapter> chapters)
    {
        var offers=chapters.Where(c=>!c.Completed&&!c.ActiveElsewhere).Select(c=>c.Quest).ToImmutableHashSet();
        return selected.Gameplay.StoryVolumes.SetEquals(offers)?selected:
            selected with {Gameplay=selected.Gameplay with {StoryVolumes=offers}};
    }
}
