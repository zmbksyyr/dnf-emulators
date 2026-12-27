using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalDungeonQuestOffers(ImmutableArray<ushort> Assigned,ImmutableArray<ushort> Draw);

public interface ILocalDungeonEntryQuestCatalog
{
    LocalDungeonQuestOffers? EntryOffers(uint dungeon);
}

// 选图和预览都不接任务。只在入场条件与费用已核定后，和本次入场共同提交。
public static class LocalDungeonEntryQuests
{
    public static bool EntryOnly(LocalQuestDefinition q)=>q.Grade is "automission" or "auto daily mission"
        ||q.Id is >=6051 and <=6060;

    internal static bool LateOffer(LocalQuestState state,LocalQuestDefinition q,bool entry)
    {
        // 部分地区的正常主线会在超过委托等级上限后才解锁。离开这一章后不再补接。
        if(q.Id!=6250&&(!entry||q.Grade!="auto daily mission"))return false;
        var (open,end)=q.Id switch
        {
            6250=>(3944,3989),13031=>(3280,3332),13033=>(3332,3428),13036=>(3428,3449),
            13037=>(3449,3478),13040=>(3478,3515),13044=>(3554,3622),13047=>(3622,3697),
            13050=>(3697,3757),13053=>(3779,3944),_=>(0,0)
        };
        return open!=0&&state.Cleared.GetValueOrDefault((ushort)open)!=0&&state.Cleared.GetValueOrDefault((ushort)end)==0;
    }

    public static LocalCharacter Apply(LocalCharacter character,ILocalQuestCatalog? quests,uint dungeon,
        byte difficulty,uint seed,DateTimeOffset now)
    {
        if(quests is not ILocalDungeonEntryQuestCatalog catalog||catalog.EntryOffers(dungeon) is not {} offers)return character;
        if(offers.Assigned.Concat(offers.Draw).Any(id=>quests.Get(id) is {} q&&LocalDailyQuestRules.Supported(q)))
        {
            var refreshed=LocalDailyQuestRules.Refresh(character.Gameplay,quests,now,true);
            if(!ReferenceEquals(refreshed,character.Gameplay))character=character with {Gameplay=refreshed};
        }
        foreach(var id in offers.Assigned)if(Eligible(id))Add(id);
        // 一个角色同时只持有同池的一条；沿用局种子，不因重放抽到第二条。
        if(!offers.Draw.IsEmpty&&!offers.Draw.Any(character.Gameplay.Quests.Active.ContainsKey))
        {
            var choices=offers.Draw.Where(Eligible).ToArray();
            if(choices.Length!=0)Add(choices[seed%(uint)choices.Length]);
        }
        return character;

        bool Eligible(ushort id)
        {
            var state=character.Gameplay.Quests;
            return state.Active.Count<20&&!state.Active.ContainsKey(id)&&quests.Get(id) is
                {UnsupportedReason:null,Parent:0,AcceptItems.IsEmpty:true} q
                &&(q.Grade!="automission"||q.Data[0]==dungeon&&difficulty>=q.Data[1])
                &&LocalQuestsRules.AcceptanceIssue(character,q,quests,true) is null;
        }
        void Add(ushort id)
        {
            var state=character.Gameplay.Quests;
            var active=state.Active.Add(id,LocalQuestsRules.InitialActive(quests.Get(id)!));
            character=character with {Gameplay=character.Gameplay with {Quests=state with {Active=active}}};
        }
    }
}
