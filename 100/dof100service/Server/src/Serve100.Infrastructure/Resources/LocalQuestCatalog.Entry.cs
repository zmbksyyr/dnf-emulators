using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalQuestCatalog
{
    private ImmutableArray<long> _levelThresholds;
    private ImmutableDictionary<uint,LocalDungeonQuestOffers> _entryOffers=ImmutableDictionary<uint,LocalDungeonQuestOffers>.Empty;
    public LocalDungeonQuestOffers? EntryOffers(uint dungeon)=>_entryOffers.GetValueOrDefault(dungeon);
    private void PrepareEntryOffers()
    {
        var entries=new Dictionary<uint,HashSet<ushort>>();
        var pools=new Dictionary<uint,ImmutableArray<ushort>>();
        void Assign(uint dungeon,ushort id)
        {
            if(!entries.TryGetValue(dungeon,out var ids))entries.Add(dungeon,ids=[]);
            ids.Add(id);
        }
        foreach(var quest in _quests.Values)
        {
            if(quest.LevelExperiencePercent>0)Assign((uint)quest.Data[0],quest.Id);
            if(quest.Grade=="auto daily mission")
                foreach(var dungeon in quest.DestinationDungeons)Assign((uint)dungeon,quest.Id);
        }
        if(_quests.Values.Any(q=>q.LevelExperiencePercent>0))
            _levelThresholds=LocalProgressionCatalog.ValidateThresholds(resources.ReadExperienceThresholds(1024*1024));
        // 区域委托按任务的 dungeon info；其余来自入场表。表里包含已退役的任务，不能据此创建任务。
        var text=resources.ReadText("n_quest/autoacceptquest.etc",1024*1024);
        foreach(var block in LocalGameplayResourceText.Blocks(text,"auto accept info"))
        {
            ImmutableArray<int> Rows(string key)=>LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(block,key));
            var assigned=Rows("quest").Where(Supported).Select(i=>(ushort)i).ToArray();
            var pool=Rows("exp quest").Where(Supported).Select(i=>(ushort)i).Distinct().ToImmutableArray();
            foreach(int dungeon in Rows("dungeon").Where(d=>d>0))
            {
                foreach(var id in assigned)Assign((uint)dungeon,id);
                if(!pool.IsEmpty)pools.Add((uint)dungeon,pool);
            }
        }
        _entryOffers=entries.Keys.Union(pools.Keys).ToImmutableDictionary(d=>d,d=>new LocalDungeonQuestOffers(
            entries.TryGetValue(d,out var ids)?ids.Order().ToImmutableArray():[],pools.GetValueOrDefault(d,[])));
        bool Supported(int id)=>id is >0 and <30000&&Get((ushort)id) is {UnsupportedReason:null};
    }
}
