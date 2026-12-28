using System.Collections.Immutable;

namespace Serve100.Game;

// Only the native scene consumes this exception. The durable quest ledger, rewards and raid access stay intact.
public sealed record LocalQuestConversationScene(ushort Town,ushort Area,ushort HiddenBy,
    bool ShowsOnAccept,ImmutableArray<ushort> ShowsOnClear)
{
    public bool VisibleByDefault {get;init;}
    public bool Here(LocalCharacter c)=>c.Town==Town&&c.Area==Area;

    public static ushort? HiddenFlag(LocalCharacter? character,ILocalQuestCatalog? catalog)
    {
        if(character is not {} c||catalog is null)return null;
        var ledger=c.Gameplay.Quests;
        foreach(var (id,active) in ledger.Active)
        {
            if(catalog.Get(id) is not {ConversationScene:{} scene,UnsupportedReason:null} quest
                ||!scene.Here(c)||active.ObjectiveHash!=quest.Hash||active.Remaining is not [0 or 1]
                ||ledger.Cleared.ContainsKey(id)||ledger.Cleared.GetValueOrDefault(scene.HiddenBy)==0)continue;
            if(scene.VisibleByDefault||scene.ShowsOnAccept||scene.ShowsOnClear.Any(q=>ledger.Cleared.GetValueOrDefault(q)!=0))
                return scene.HiddenBy;
        }
        return null;
    }
}
