namespace Serve100.Game;

// Native subtype-2 completion addresses the parent of its last child.
// Keep these town completions bound to the confirmed resource chains.
public static class LocalQuestTownHandInParent
{
    public static bool Supported(LocalQuestDefinition q,ILocalQuestCatalog catalog)=>q.Parent==0&&q.Grade=="epic"&&q.Kind==LocalQuestKind.QuestClear&&q.Subtype==2
        &&q.UnsupportedReason is null&&q.Materials.IsEmpty&&q.AwakeningAward is null&&q.DestinationDungeons.IsEmpty
        &&q.Children.Length==2&&q.Data.SequenceEqual(q.Children.Select(id=>(int)id))
        &&catalog.Get(q.Children[0]) is {} first&&Child(first,q.Id)
        &&catalog.Get(q.Children[1]) is {} last&&Child(last,q.Id)
        &&(q.Id==3249&&q.Children.SequenceEqual(new ushort[]{3609,3610})
            &&first.Kind==LocalQuestKind.MeetNpc&&first.Materials.IsEmpty&&first.Data.SequenceEqual(new[]{303})
            &&last.Kind==LocalQuestKind.SeekAndMeetNpc&&last.Data.SequenceEqual(new[]{10164786,1,303})
            &&last.Materials.SequenceEqual(new[]{new LocalQuestItemRequirement(10164786,1)})
            ||q.Id==3286&&q.Children.SequenceEqual(new ushort[]{3613,3614})
            &&first.Kind==LocalQuestKind.MeetNpc&&first.Materials.IsEmpty&&first.Data.SequenceEqual(new[]{41})
            &&last.Kind==LocalQuestKind.MeetNpc&&last.Data.SequenceEqual(new[]{40})&&last.Materials.IsEmpty
            // 3698「前往斯曼工业基地」：先拜访尼贝尔(59)，再走到斯曼工业基地的
            // 指定坐标(78 50 50)；后者是由本地存档位置冻结的 ReachRange subtype=0 到达目标。
            ||q.Id==3698&&q.Children.SequenceEqual(new ushort[]{3758,3759})
            &&first.Kind==LocalQuestKind.MeetNpc&&first.Data.SequenceEqual(new[]{59})&&first.Materials.IsEmpty
            &&last.Kind==LocalQuestKind.ReachRange&&last.Data.SequenceEqual(new[]{78,50,50})&&last.Materials.IsEmpty
            // 3699「斯曼工业基地的人们」：拜访尼贝尔(76) -> 佩拉·维恩(77)，两个子任务都是MeetNpc；
            // 父任务带按职业/成长档发放的奖励行，完成事务沿用通用 Rewards 发放。
            ||q.Id==3699&&q.Children.SequenceEqual(new ushort[]{3760,3761})
            &&first.Kind==LocalQuestKind.MeetNpc&&first.Data.SequenceEqual(new[]{76})&&first.Materials.IsEmpty
            &&last.Kind==LocalQuestKind.MeetNpc&&last.Data.SequenceEqual(new[]{77})&&last.Materials.IsEmpty
            // 3729「危险的研究」：拜访马蒂亚斯(76→79)后交 4 种晶块各200；
            // 客户端在 NPC 处只发 trigger=0x10 交付确认，父任务完成时联合结算并扣材料。
            ||q.Id==3729&&q.Children.SequenceEqual(new ushort[]{3762,3763})
            &&first.Kind==LocalQuestKind.MeetNpc&&first.Data.SequenceEqual(new[]{79})&&first.Materials.IsEmpty
            &&last.Kind==LocalQuestKind.SeekAndMeetNpc&&last.Data.SequenceEqual(new[]{3033,200,3034,200,3035,200,3036,200,79})
            &&last.Materials.SequenceEqual(new[]{new LocalQuestItemRequirement(3033,200),new LocalQuestItemRequirement(3034,200),new LocalQuestItemRequirement(3035,200),new LocalQuestItemRequirement(3036,200)})
            // 3736「转交魔刹石」：先把50个研究用魔刹石交给贝伦·博内哥特(136)，
            // 再拜访尼贝尔(76)。客户端在尼贝尔处先发父任务 trigger=0 确认，
            // 白名单通过后才会继续发父任务完成；缺这条会卡在“点完成没反应”。
            ||q.Id==3736&&q.Children.SequenceEqual(new ushort[]{3764,3765})
            &&first.Kind==LocalQuestKind.SeekAndMeetNpc&&first.Data.SequenceEqual(new[]{10164801,50,136})
            &&first.Materials.SequenceEqual(new[]{new LocalQuestItemRequirement(10164801,50)})
            &&last.Kind==LocalQuestKind.MeetNpc&&last.Data.SequenceEqual(new[]{76})&&last.Materials.IsEmpty);

    // 3759 是 3698 的第二个子任务：ReachRange subtype=0（到达斯曼工业基地 NPC 范围），
    // 其余城镇交任务子目标仍必须是普通 subtype=-1。
    private static bool Child(LocalQuestDefinition q,ushort parent)=>q.Parent==parent&&q.Grade=="sub"
        &&(q.Subtype==-1||q.Id==3759&&q.Kind==LocalQuestKind.ReachRange&&q.Subtype==0)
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
        RequireReceipt(c,assets,catalog.Get(q.Children[0])!);
        var last=catalog.Get(q.Children[^1])!;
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
