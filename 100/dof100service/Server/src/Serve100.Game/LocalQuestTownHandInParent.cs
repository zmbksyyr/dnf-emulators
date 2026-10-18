namespace Serve100.Game;

// Native subtype-2 completion addresses the parent of its last child.
// Keep this town hand-in exception bound to the confirmed Queen Maya chain.
public static class LocalQuestTownHandInParent
{
    public static bool Supported(LocalQuestDefinition q,ILocalQuestCatalog catalog)=>q.Id==3249
        &&q.Parent==0&&q.Grade=="epic"&&q.Kind==LocalQuestKind.QuestClear&&q.Subtype==2
        &&q.UnsupportedReason is null&&q.Materials.IsEmpty&&q.AwakeningAward is null&&q.DestinationDungeons.IsEmpty
        &&q.Children.SequenceEqual(new ushort[]{3609,3610})&&q.Data.SequenceEqual(new[]{3609,3610})
        &&catalog.Get(3609) is { } first&&Child(first)&&first.Kind==LocalQuestKind.MeetNpc
        &&first.Data.SequenceEqual(new[]{303})&&first.Materials.IsEmpty
        &&catalog.Get(3610) is { } last&&Child(last)&&last.Kind==LocalQuestKind.SeekAndMeetNpc
        &&last.Data.SequenceEqual(new[]{10164786,1,303})
        &&last.Materials.SequenceEqual(new[]{new LocalQuestItemRequirement(10164786,1)});

    private static bool Child(LocalQuestDefinition q)=>q.Parent==3249&&q.Grade=="sub"&&q.Subtype==-1
        &&q.UnsupportedReason is null&&q.AwakeningAward is null&&q.DestinationDungeons.IsEmpty;

    public static bool Ready(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,ILocalQuestCatalog catalog)
    {
        try{RequireCompleted(c,assets,q,catalog);return true;}
        catch(InvalidDataException){return false;}
    }

    public static LocalQuestDefinition? RequireCompleted(LocalCharacter c,LocalAssetsSnapshot assets,
        LocalQuestDefinition q,ILocalQuestCatalog catalog)
    {
        if(!Supported(q,catalog)||!c.Gameplay.Quests.Active.TryGetValue(q.Id,out var active))
            throw new InvalidDataException("Town hand-in parent has no supported active chain");
        LocalQuestsRules.ValidateActive(q,active);
        RequireReceipt(c,assets,catalog.Get(3609)!);
        var last=catalog.Get(3610)!;
        if(c.Gameplay.Quests.Cleared.GetValueOrDefault(last.Id)!=0)
        {RequireReceipt(c,assets,last);return null;}
        if(LocalQuestsRules.AcceptanceIssue(c,last,catalog) is {} issue)throw new InvalidDataException(issue);
        if(LocalQuestsRules.Remaining(c,assets,last,catalog)!=0)
            throw new InvalidDataException("Town hand-in terminal objective is not complete");
        return last;
    }

    private static void RequireReceipt(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition child)
    {
        if(LocalQuestsRules.ChildCompletion(c,assets,child) is not {DungeonRunId:var run}||run!=Guid.Empty)
            throw new InvalidDataException("Town hand-in child has no matching permanent completion receipt");
    }
}
