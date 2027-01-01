using System.Collections.Immutable;
using Serve100.Game;
using PvfText=Serve100.Infrastructure.Resources.LocalGameplayResourceText;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    private readonly Dictionary<(bool Prey,bool Single),LocalClassicPrize> _classicRewards=[];
    public LocalClassicPrize? ClassicPrize(bool prey,bool single)
    {
        lock(_classicRewards)
        {
            if(_classicRewards.TryGetValue((prey,single),out var value))return value;
            var raid=resources.ReadText(prey?"etc/raid/prey/prey.etc":"etc/raid/fiendwar_kr/fiendwar.etc",Budget);
            // [WEEKLY CLEAR COUNT] 决定本周可通关次数（当前 2），改表即可生效。
            LocalClassicRewards.SetWeeklyLimit(prey,Scalar(raid,"WEEKLY CLEAR COUNT",-1));
            // 普雷前一阶段没有终局奖励。只取对应模式的 squad_item，不混入队伍牌或网吧牌。
            var table=PvfText.Blocks(raid,single?"SINGLE RAID PHASE":"PHASE")
                .SelectMany(phase=>PvfText.Blocks(phase,"CLEAR REWARD ITEM")).Single();
            const string key="`squad_item`";
            var rows=new List<(int Box,int Weight)>();
            foreach(var row in PvfText.Blocks(table,"STATE REWARD").Where(r=>r.StartsWith(key,StringComparison.Ordinal)))
            {
                var fields=PvfText.Integers(row[key.Length..]);
                if(fields.Length!=(prey?5:4)||fields is not [-1,>0,>0,..])
                    throw new InvalidDataException("Invalid classic raid reward row");
                rows.Add((fields[2],fields[1]));
            }
            if(rows.Sum(r=>r.Weight)!=10000)throw new InvalidDataException("Incomplete classic raid reward weights");
            var pool=ReadRaidBoosters(table,rows,classic:true);
            var path=resources.ReadCommerceIndex("stackable").Entries[LocalNormalFiend.Song];
            var song=LocalPvfGiftItemTemplates.Parse(LocalNormalFiend.Song,false,resources.ReadText(path,Budget),resources.Probe(path).Sha256);
            var limits=ImmutableDictionary<uint,int>.Empty;
            if(!prey&&!single)
                limits=PvfText.Blocks(raid,"AREA INFO")
                    .Select(row=>(Id:PvfText.Scalar(row,"DUNGEON INDEX",0),Seconds:PvfText.Scalar(row,"DUNGEON LIMIT TIME",0)))
                    .Where(row=>row.Id>0&&row.Seconds>0).ToImmutableDictionary(row=>(uint)row.Id,row=>row.Seconds);
            return _classicRewards[(prey,single)]=new(prey,single,pool.Hash,pool.Boxes,song)
                {FieldSeconds=limits,TrophyPool=single?null:Trophies.Pools[new LocalClassicRaidRun(prey,false).Ticket]};
        }
    }
}
