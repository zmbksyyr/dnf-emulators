using System.Text.Json;

namespace Serve100.Game;

// 客户端可能只提交父任务。以 PVF 的两个有序子目标决定是否联合交付。
public static class LocalQuestTownHandInParent
{
    public static bool Supported(LocalQuestDefinition q,ILocalQuestCatalog catalog)
    {
        if(q is not {Parent:0,Grade:"epic",Kind:LocalQuestKind.QuestClear,Subtype:2,UnsupportedReason:null,AwakeningAward:null}
            ||!q.Materials.IsEmpty||q.Children is not [var firstId,var lastId]||firstId==lastId
            ||q.Data.Length!=2||q.Data[0]!=firstId||q.Data[1]!=lastId
            ||catalog.Get(firstId) is not {} first||!Child(first,q.Id,firstId)
            ||catalog.Get(lastId) is not {} last||!Child(last,q.Id,lastId)
            ||!last.DestinationDungeons.IsEmpty)return false;

        if(last.Kind==LocalQuestKind.ReachRange)
        {
            if(!LocalQuestChildNpcRanges.Supported(last)||!last.Materials.IsEmpty
                ||last.ChildRangeBinding is not {} binding
                ||binding.Parent!=q.Id||binding.ParentHash!=q.Hash||binding.PreviousChild!=firstId)return false;
        }
        else if(!Dialogue(last))return false;

        if(first.Kind==LocalQuestKind.ClearMap)
            return first.Subtype==-1&&first.Materials.IsEmpty&&first.Data is [>0]
                &&q.DestinationDungeons is [>0]&&first.DestinationDungeons.SequenceEqual(q.DestinationDungeons);
        return q.DestinationDungeons.IsEmpty&&first.DestinationDungeons.IsEmpty&&Dialogue(first);
    }

    private static bool Child(LocalQuestDefinition child,ushort parent,ushort id)=>child.Id==id&&child.Parent==parent
        &&child.Grade=="sub"&&child.Children.IsEmpty&&child.UnsupportedReason is null&&child.AwakeningAward is null;

    private static bool Dialogue(LocalQuestDefinition q)
    {
        if(q.Subtype!=-1)return false;
        if(q.Kind==LocalQuestKind.MeetNpc)return q.Materials.IsEmpty&&q.Data is [>0];
        if(q.Kind!=LocalQuestKind.SeekAndMeetNpc||q.Data.Length<3||q.Data.Length%2!=1||q.Data[^1]<=0)return false;

        // [int data] 是若干道具、数量对和最后的 NPC。模板 0 的行单独计入金币。
        int index=0;uint gold=0;
        for(int i=0;i<q.Data.Length-1;i+=2)
        {
            int template=q.Data[i],count=q.Data[i+1];
            if(template<0||count<=0)return false;
            if(template==0)
            {
                if(gold!=0)return false;
                gold=(uint)count;
                continue;
            }
            if(index>=q.Materials.Length||q.Materials[index].Template!=template||q.Materials[index].Count!=count)return false;
            index++;
        }
        return index==q.Materials.Length&&gold==q.GoldRequirement;
    }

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
        var first=catalog.Get(q.Children[0])!;
        if(first.Kind==LocalQuestKind.ClearMap)RequireDungeonReceipt(c,assets,first);
        else RequireReceipt(c,assets,first);
        var last=catalog.Get(q.Children[^1])!;
        if(c.Gameplay.Quests.Cleared.GetValueOrDefault(last.Id)!=0)
        {RequireReceipt(c,assets,last);return null;}
        if(LocalQuestsRules.AcceptanceIssue(c,last,catalog) is {} issue)throw new InvalidDataException(issue);
        if(assets.Gold<last.GoldRequirement||LocalQuestsRules.Remaining(c,assets,last,catalog)!=0)
            throw new InvalidDataException("Town hand-in terminal objective is not complete");
        return last;
    }

    private static void RequireReceipt(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition child)
    {
        if(LocalQuestsRules.ChildCompletion(c,assets,child) is not {DungeonRunId:var run}||run!=Guid.Empty)
            throw new InvalidDataException("Town hand-in child has no matching permanent completion receipt");
    }

    // 副本首子（如 3852 ClearMap 70486）的完成回执必须带 run id，并且该 run 里存在
    // 命中子目标 map 的已提交房间清空死亡收据，证明它是副本清图推进而不是客户端伪造。
    private static void RequireDungeonReceipt(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition child)
    {
        var receipt=LocalQuestsRules.ChildCompletion(c,assets,child);
        if(receipt is null||receipt.DungeonRunId==Guid.Empty||child.Kind!=LocalQuestKind.ClearMap
            ||child.Data.Length!=1||child.DestinationDungeons.Length!=1)
            throw new InvalidDataException("Town hand-in dungeon child has no matching run completion source");
        Guid runId=receipt.DungeonRunId;
        string prefix="dungeon-death:"+runId.ToString("N")+":";
        uint dungeon=checked((uint)child.DestinationDungeons[0]),map=checked((uint)child.Data[0]);
        foreach(var pair in assets.Receipts)
        {
            if(!pair.Key.StartsWith(prefix,StringComparison.Ordinal))continue;
            try
            {
                using var input=JsonDocument.Parse(pair.Value.Input);
                var root=input.RootElement;
                if(!root.TryGetProperty("RunId",out var gotRun)||gotRun.ValueKind!=JsonValueKind.String
                    ||gotRun.GetGuid()!=runId)continue;
                if(!root.TryGetProperty("Dungeon",out var gotDungeon)||gotDungeon.ValueKind!=JsonValueKind.Number
                    ||gotDungeon.GetUInt32()!=dungeon)continue;
                if(!root.TryGetProperty("Maps",out var maps)||maps.ValueKind!=JsonValueKind.Array
                    ||!maps.EnumerateArray().Any(e=>e.ValueKind==JsonValueKind.Number&&e.GetUInt32()==map))continue;
                using var result=JsonDocument.Parse(pair.Value.Result);
                if(!result.RootElement.TryGetProperty("RoomCleared",out var cleared)
                    ||cleared.ValueKind!=JsonValueKind.True)continue;
                return;
            }
            catch(JsonException){ }
        }
        throw new InvalidDataException("Town hand-in dungeon child lacks its committed room clear source");
    }
}
