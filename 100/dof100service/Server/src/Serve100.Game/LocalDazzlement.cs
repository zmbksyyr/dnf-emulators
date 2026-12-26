using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalDazzlementDrop(uint Item,int Weight,uint Count);
public sealed record LocalDazzlementFloor(LocalDungeonDefinition Dungeon,int Weight,int Draws,ImmutableArray<LocalDazzlementDrop> Drops);
public sealed record LocalDazzlementTable(ImmutableArray<LocalDazzlementDrop> Basic,ImmutableArray<LocalDazzlementFloor> Floors);
public sealed record LocalDazzlementPrize(uint Item,uint Count,int ClaimedSlot=0);
public sealed record LocalDazzlementEntry(Guid Run,int Day,int Depth,uint Dungeon,uint Fixed,ImmutableArray<LocalDazzlementPrize> Prizes);
public readonly record struct LocalDazzlementChoice(int Index,uint Item);
public sealed record LocalDazzlementSeat(ushort Id,string Name,int Day,uint Dungeon);
public sealed record LocalDazzlementBox(int Week,int Depth,uint Fixed,ImmutableArray<LocalDazzlementPrize> Items)
{
    public int Keys=>LocalDazzlement.Keys(Depth);
    public int Available=>Keys-Items.Count(i=>i.ClaimedSlot!=0);
    public bool Pending=>Fixed>0||Available>0;
    public bool CanTake(int day)=>Pending&&(Depth==7||Week<LocalDazzlement.Week(day));
}
public sealed record LocalDazzlementPage(ushort Character,LocalDazzlementBoard View):IModuleState
{
    public bool Matches(ushort id,LocalDazzlementBoard current)=>id==Character&&View.Day==current.Day&&
        View.Box.Week==current.Box.Week&&View.Box.Depth==current.Box.Depth&&View.Box.Fixed==current.Box.Fixed&&
        View.Box.Items.SequenceEqual(current.Box.Items);
}
public sealed record LocalDazzlementBoard(int Day,ImmutableArray<LocalDazzlementSeat> Seats,int CurrentDepth,bool ClearedToday,LocalDazzlementBox Box)
{
    public LocalDazzlementPage Page(ushort id)=>new(id,this);
}

// 入场只占周名额，不扣当天通关次数。胜利和领取各写一张收据，均与对应击杀或背包同事务。
public static class LocalDazzlement
{
    public const uint Material=10307465,Key=10307466;
    public const string Prefix="dazzle-";
    public static int Day(DateTimeOffset now)=>DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).Date).DayNumber;
    public static int Week(int day)=>(day-3)/7;
    public static int Keys(int depth)=>depth>=7?3:depth>=5?2:depth>=3?1:0;
    public static string EntryKey(int day)=>$"dazzle-entry:{day}";
    public static string ClearKey(int day)=>$"dazzle-clear:{day}";
    private static string ClaimPrefix(int week)=>$"dazzle-claim:{week}:";
    private static LocalDazzlementEntry Read(LocalRewardReceipt r)=>JsonSerializer.Deserialize<LocalDazzlementEntry>(r.Input)!;
    private static T Pick<T>(ImmutableArray<T> rows,Func<T,int> weight,Func<int,int> roll)
    {
        int n=roll(rows.Sum(weight));
        foreach(var r in rows)if((n-=weight(r))<0)return r;
        throw new InvalidDataException("眩惑之塔随机表为空");
    }

    private static ImmutableArray<LocalDazzlementSeat> Seats(ImmutableArray<LocalAbaddonHistory> history,int day)
    {
        var list=ImmutableArray.CreateBuilder<LocalDazzlementSeat>();
        int thursday=Week(day)*7+3;
        foreach(var c in history)
            for(int d=day;d>=thursday;d--)
                if(c.Receipts.TryGetValue(EntryKey(d),out var r))
                {
                    list.Add(new(c.Character,c.Name,d,Read(r).Dungeon));
                    break;
                }
        return list.ToImmutable();
    }

    public static LocalDazzlementBoard Board(ImmutableArray<LocalAbaddonHistory> history,ushort character,int day)
    {
        var receipts=history.Single(x=>x.Character==character).Receipts;
        int current=Week(day);
        var cleared=receipts.Values.Where(r=>r.Key.StartsWith("dazzle-clear:",StringComparison.Ordinal))
            .Select(Read).OrderBy(x=>x.Day).GroupBy(x=>Week(x.Day)).ToArray();
        int depth=cleared.FirstOrDefault(g=>g.Key==current)?.Count()??0;
        LocalDazzlementBox box=new(current,0,0,[]);
        foreach(var group in cleared)
        {
            var list=group.SelectMany(e=>e.Prizes).ToArray();
            uint basic=(uint)group.Sum(e=>(long)e.Fixed);
            for(int mask=1;mask<16;mask++)
            {
                if(!receipts.TryGetValue(ClaimPrefix(group.Key)+mask,out var receipt))continue;
                var indices=JsonSerializer.Deserialize<int[]>(receipt.Input)!;
                if((mask&1)!=0)basic=0;
                for(int i=1;i<=3;i++)
                    if((mask&(1<<i))!=0)list[indices[i]]=list[indices[i]] with {ClaimedSlot=i};
            }
            var candidate=new LocalDazzlementBox(group.Key,group.Count(),basic,[..list]);
            if(group.Key==current||candidate.Pending){box=candidate;break;}
        }
        return new(day,Seats(history,day),depth,receipts.ContainsKey(ClearKey(day)),box);
    }

    public static (LocalDazzlementEntry Entry,LocalDungeonDefinition Definition) Enter(LocalDazzlementTable table,
        ImmutableArray<LocalAbaddonHistory> history,ushort id,int day,Guid run,Func<int,int> roll)
    {
        var board=Board(history,id,day);
        var receipts=history.Single(c=>c.Character==id).Receipts;
        if(board.ClearedToday||board.CurrentDepth>=7)throw new InvalidDataException("眩惑之塔今日已通关");
        if(receipts.TryGetValue(EntryKey(day),out var earlier))
        {
            var retry=Read(earlier);
            return (retry with {Run=run},table.Floors.Single(f=>f.Dungeon.Id==retry.Dungeon).Dungeon);
        }
        if(board.Seats.Length>=5&&!board.Seats.Any(s=>s.Id==id))throw new InvalidDataException("眩惑之塔本周已绑定五个角色");
        var floor=Pick(table.Floors,x=>x.Weight,roll);
        var basic=Pick(table.Basic,x=>x.Weight,roll);
        var prizes=ImmutableArray.CreateBuilder<LocalDazzlementPrize>(floor.Draws);
        for(int i=0;i<floor.Draws;i++)
        {
            var pick=Pick(floor.Drops,x=>x.Weight,roll);
            prizes.Add(new(pick.Item,pick.Count));
        }
        return (new(run,day,board.CurrentDepth+1,floor.Dungeon.Id,basic.Count,prizes.MoveToImmutable()),floor.Dungeon);
    }

    public static LocalAssetsSnapshot AttachClear(LocalAssetsSnapshot assets,LocalDungeonState run,string death)
    {
        var entry=run.DazzlementEntry!;
        if(!run.DungeonCleared||entry.Run!=run.RunId||entry.Dungeon!=run.Definition!.Id||!assets.Receipts.ContainsKey(death)
            ||!assets.Receipts.TryGetValue(EntryKey(entry.Day),out var ticket)||Read(ticket).Dungeon!=entry.Dungeon)
            throw new InvalidDataException("眩惑之塔通关与入场记录不符");
        var key=ClearKey(entry.Day);
        return assets with {Receipts=assets.Receipts.Add(key,new(key,JsonSerializer.Serialize(entry),death))};
    }

    public static ushort Terminal(LocalAssetsSnapshot assets,LocalDazzlementEntry entry)
    {
        var clear=assets.Receipts[ClearKey(entry.Day)];
        var death=assets.Receipts[clear.Result];
        return JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(death.Result)!.Actor;
    }

    public static LocalRewardReceipt Select(LocalDazzlementBoard board,ImmutableArray<LocalDazzlementChoice> slots,out ImmutableArray<LocalDazzlementPrize> rewards)
    {
        var box=board.Box;
        if(slots.Length!=4||!box.CanTake(board.Day))throw new InvalidDataException("请在通关第七层或周四早上六点后领取");
        var grants=ImmutableArray.CreateBuilder<LocalDazzlementPrize>();
        int mask=0;
        for(int i=0;i<4;i++)
        {
            var (index,item)=slots[i];
            if(index==-1&&item is 0 or uint.MaxValue)continue;
            if(i==0)
            {
                if(index==-1&&item==Material&&box.Fixed==0)continue;
                if(index is not (0 or -1)||item!=Material||box.Fixed==0)throw new InvalidDataException("眩惑邪念体不可领取");
                grants.Add(new(Material,box.Fixed));
            }
            else
            {
                if(index==-1&&box.Items.Any(x=>x.ClaimedSlot==i&&x.Item==item))continue;
                if(i>box.Keys||box.Items.Any(x=>x.ClaimedSlot==i)||(uint)index>=box.Items.Length||
                    box.Items[index].ClaimedSlot!=0||box.Items[index].Item!=item||
                    slots.Skip(1).Take(i-1).Any(s=>s.Index==index))throw new InvalidDataException("钥匙或所选贮藏箱物品不符");
                grants.Add(box.Items[index]);
            }
            mask|=1<<i;
        }
        if(mask==0)throw new InvalidDataException("没有选择新的奖励");
        rewards=grants.ToImmutable();
        return new(ClaimPrefix(box.Week)+mask,JsonSerializer.Serialize(slots.Select(x=>x.Index)),"claimed");
    }
}
