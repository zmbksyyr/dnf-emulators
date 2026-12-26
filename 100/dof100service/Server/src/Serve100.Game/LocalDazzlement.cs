using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalDazzlementFloor(uint Dungeon,int Pool,int Weight,uint Start,uint End);
public sealed record LocalDazzlementPrize(uint Item,int Weight,uint Count);
public sealed record LocalDazzlementEntry(ushort Character,long Week,long Day,int Depth,uint Dungeon);
public sealed record LocalDazzlementClear(ushort Character,long Week,long Day,int Depth,uint Dungeon,uint Fixed,ImmutableArray<LocalValleyPrize> Items);
public sealed record LocalDazzlementPick(int Slot,int Index,uint Item,uint Count);
public sealed record LocalDazzlementClaim(ushort Character,long Week,uint Fixed,ImmutableArray<LocalDazzlementPick> Picks);

/// <summary>一周的贮藏箱。领取过的格子保留位置，客户端按下标选取。</summary>
public sealed record LocalDazzlementBox(long Week,int Depth,uint FixedTotal,uint Fixed,ImmutableArray<LocalValleyPrize> Items,
    ImmutableArray<LocalDazzlementPick> Picks,int Claims)
{
    public int Keys=>LocalDazzlementRules.Keys(Depth);
    public int Available=>Keys-Picks.Length;
    public bool Pending=>Fixed>0||Available>0;
}
public sealed record LocalDazzlementView(long Day,long Week,int Depth,bool ClearedToday,bool PreviousWeek,bool Collectible,LocalDazzlementBox Box,
    ImmutableArray<(string Name,bool Used)> Roster);

/// <summary>眩惑之塔：每周 7 层、每账号每周 5 个角色、每天通关一层；奖品先进贮藏箱，满 7 层或跨周后领取。</summary>
public static partial class LocalDazzlementRules
{
    public const int MaximumDepth=7,Seats=5;
    public const uint FixedItem=10307465,KeyItem=10307466;
    private const string EntryPrefix="valley-dazzle-entry:",ClearPrefix="valley-dazzle-clear:",ClaimPrefix="valley-dazzle-claim:";
    public static string EntryKey(long week,int depth)=>$"{EntryPrefix}{week}:{depth}";
    public static string ClearKey(long week,int depth)=>$"{ClearPrefix}{week}:{depth}";
    public static string ClaimKey(long week,int ordinal)=>$"{ClaimPrefix}{week}:{ordinal}";
    /// <summary>[open reward slot]：3、5、7 层各开一格。</summary>
    public static int Keys(int depth)=>depth switch {>=7=>3,>=5=>2,>=3=>1,_=>0};
    public static bool OpensSlot(int depth)=>Keys(depth)>Keys(depth-1);
    public static IEnumerable<uint> TemplateIds=>Pools.SelectMany(p=>p).Select(p=>p.Item).Append(FixedItem).Distinct();

    public static LocalDazzlementFloor Floor(uint dungeon)=>Floors.SingleOrDefault(f=>f.Dungeon==dungeon)
        ??throw new InvalidDataException("Unknown dazzlement variant");
    private static T Pick<T>(IReadOnlyList<T> rows,Func<T,int> weight,Random random)
    {
        int roll=random.Next(rows.Sum(weight));
        foreach(var row in rows)if((roll-=weight(row))<0)return row;
        throw new InvalidDataException("Dazzlement weights are empty");
    }
    public static LocalDazzlementFloor Roll(Random random)=>Pick(Floors,f=>f.Weight,random);
    public static (uint Fixed,ImmutableArray<LocalValleyPrize> Items) Draw(LocalDazzlementFloor floor,Random random)
        =>((uint)random.Next(4,7),Enumerable.Range(0,floor.Pool+1).Select(_=>Pick(Pools[floor.Pool],p=>p.Weight,random))
            .Select(p=>new LocalValleyPrize(p.Item,p.Count)).ToImmutableArray());

    public static LocalDungeonDefinition Definition(LocalDazzlementFloor floor)
    {
        LocalDungeonRoom Room(byte x,uint map)=>new(x,0,map,Rooms[map].Select(code=>new LocalDungeonMonster((uint)Math.Abs(code),95,
            (byte)(code<0||map==450106?3:0)){AiScriptIndex=map==450106?(byte)0:null}).ToImmutableArray());
        var start=Room(0,floor.Start);
        var rooms=floor.Start==floor.End?ImmutableArray.Create(start):[start,Room(1,floor.End)];
        return new(floor.Dungeon,LocalValleyTowerRules.DazzlementMinimumLevel,0,rooms[^1].X,0,start)
        {
            Rooms=rooms,BasisLevel=95,DisableDrops=true,DisableExperience=true,DisableClearReward=true,UsesOrdinaryRewards=false
        };
    }

    internal static IEnumerable<T> Read<T>(LocalAbaddonHistory history,string prefix)
    {
        foreach(var row in history.Receipts.Values.Where(r=>r.Key.StartsWith(prefix,StringComparison.Ordinal)))
        {
            T? value;
            try{value=JsonSerializer.Deserialize<T>(row.Input);}
            catch(JsonException error){throw new InvalidDataException("Valley tower receipt is malformed",error);}
            yield return value??throw new InvalidDataException("Valley tower receipt is absent");
        }
    }
    public static ImmutableArray<LocalDazzlementClear> Clears(LocalAbaddonHistory history)
        =>Read<LocalDazzlementClear>(history,ClearPrefix).OrderBy(c=>c.Week).ThenBy(c=>c.Depth).ToImmutableArray();
    public static LocalDazzlementBox Box(LocalAbaddonHistory history,long week)
    {
        var clears=Clears(history).Where(c=>c.Week==week).ToArray();
        var claims=Read<LocalDazzlementClaim>(history,ClaimPrefix).Where(c=>c.Week==week).ToArray();
        uint total=(uint)clears.Sum(c=>c.Fixed),taken=(uint)claims.Sum(c=>c.Fixed);
        if(taken>total)throw new InvalidDataException("Dazzlement box paid more than it held");
        return new(week,clears.Length,total,total-taken,clears.SelectMany(c=>c.Items).ToImmutableArray(),
            claims.SelectMany(c=>c.Picks).ToImmutableArray(),claims.Length);
    }
    public static bool Collectible(LocalDazzlementBox box,long week)=>box.Week<week||box.Depth==MaximumDepth;
    public static LocalDazzlementView View(IEnumerable<LocalAbaddonHistory> all,ushort character,DateTimeOffset now)
    {
        var (day,week)=LocalOculusEntryRules.Periods(now);
        var histories=all.ToArray();
        var own=histories.Single(h=>h.Character==character);
        var clears=Clears(own);
        // 往周没领完的箱子先显示，领完才轮到本周。
        var box=clears.Where(c=>c.Week<week).Select(c=>c.Week).Distinct().Order().Select(w=>Box(own,w)).FirstOrDefault(b=>b.Pending)??Box(own,week);
        var roster=ImmutableArray.CreateBuilder<(string,bool)>();
        foreach(var history in histories)
        {
            var entries=Read<LocalDazzlementEntry>(history,EntryPrefix).Where(e=>e.Week==week).ToArray();
            if(entries.Length>0)roster.Add((history.Name,entries.Any(e=>e.Day==day)||Clears(history).Any(c=>c.Day==day)));
        }
        return new(day,week,clears.Count(c=>c.Week==week),clears.Any(c=>c.Day>=day),box.Week<week,Collectible(box,week),box,
            roster.Take(Seats).ToImmutableArray());
    }

    /// <summary>同一层在通关前保持同一个变体，退出重进不会重抽。</summary>
    public static (LocalDazzlementEntry Entry,bool Fresh) Enter(ImmutableArray<LocalAbaddonHistory> all,ushort character,DateTimeOffset now,Random random)
    {
        var (day,week)=LocalOculusEntryRules.Periods(now);
        var own=all.Single(h=>h.Character==character);
        var clears=Clears(own);
        int depth=clears.Count(c=>c.Week==week)+1;
        if(depth>MaximumDepth)throw new InvalidDataException("眩惑之塔本周 7 层已经全部通关，周四早上 6 点重置。");
        if(!LocalPlayPolicy.Current.UnlimitedEntries&&clears.Any(c=>c.Day>=day))
            throw new InvalidDataException("眩惑之塔每天只能通关一层，早上 6 点重置。");
        if(own.Receipts.ContainsKey(EntryKey(week,depth)))
            return (Read<LocalDazzlementEntry>(own,EntryPrefix).Single(e=>e.Week==week&&e.Depth==depth),false);
        bool seated=Read<LocalDazzlementEntry>(own,EntryPrefix).Any(e=>e.Week==week);
        if(!seated&&all.Count(h=>h.Character!=character&&Read<LocalDazzlementEntry>(h,EntryPrefix).Any(e=>e.Week==week))>=Seats)
            throw new InvalidDataException("本账号本周已有 5 个角色进入过眩惑之塔。");
        return (new(character,week,day,depth,Roll(random).Dungeon),true);
    }

    /// <summary>四组 (下标, 物品)：第 0 组是固定奖励，后三组是死神之钥开的格子。</summary>
    public static (LocalDazzlementClaim Claim,ImmutableArray<LocalValleyPrize> Rewards) Take(LocalDazzlementBox box,long week,ushort character,
        ImmutableArray<(int Index,int Item)> request)
    {
        if(request.Length!=4)throw new InvalidDataException("贮藏箱内容已更新，请重新选择。");
        if(!Collectible(box,week))throw new InvalidDataException("请在通关第 7 层或周四早上 6 点后领取。");
        var picks=ImmutableArray.CreateBuilder<LocalDazzlementPick>();
        var rewards=ImmutableArray.CreateBuilder<LocalValleyPrize>();
        uint fixedCount=0;
        for(int slot=0;slot<4;slot++)
        {
            var (index,item)=request[slot];
            if(index==-1&&item is 0 or -1)continue;
            if(slot==0)
            {
                if(index is not (0 or -1)||item!=(int)FixedItem)throw new InvalidDataException("贮藏箱内容已更新，请重新选择。");
                if(box.Fixed==0)continue;
                fixedCount=box.Fixed;rewards.Add(new(FixedItem,fixedCount));continue;
            }
            // 已领取的格子由客户端原样带回。
            if(box.Picks.Any(p=>p.Slot==slot))continue;
            if(slot>box.Keys||index<0||index>=box.Items.Length||box.Items[index].Item!=(uint)item
                ||box.Picks.Concat(picks).Any(p=>p.Index==index))
                throw new InvalidDataException("贮藏箱内容已更新，请重新选择。");
            picks.Add(new(slot,index,box.Items[index].Item,box.Items[index].Count));
            rewards.Add(box.Items[index]);
        }
        if(rewards.Count==0)throw new InvalidDataException("没有新的可领取奖励，请检查钥匙和所选物品。");
        return (new(character,box.Week,fixedCount,picks.ToImmutable()),rewards.ToImmutable());
    }
}
