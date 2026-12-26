using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalGraveRunEntry(Guid Run,ushort Character,long Week);
public sealed record LocalGraveRunFloor(Guid Run,ushort Character,long Week,int Floor,int Coins,int BonusCoins,int RankCoins,uint Jar,bool Bonus);
public sealed record LocalGraveRosterRow(ushort Character,string Name,int Best);
public sealed record LocalGraveRoster(ImmutableArray<LocalGraveRosterRow> Rows,int Total,int PreviousBest);

/// <summary>冥灵之塔：一局从入口房连续挑战到 100 层，每层 60 秒。奖励按层入账，结束后寄到本角色邮箱。</summary>
public static partial class LocalGraveRunRules
{
    public const uint Coin=490020926,BonusMonster=109012948,Opening=100003239,Summit=100003254,QuestObject=109079575;
    public const int TopFloor=100,WeeklyCoins=1500,BonusCoins=25,Seats=6;
    // [bonus stage probability] 与 [bonus reward] 都是 1000，表内没有写分母，这里按十万分之一千。
    private const int ChanceBase=100000,Chance=1000;
    private static readonly int[] RankCoins=[9,21,30,36,45,51];
    private const string EntryPrefix="valley-grave-entry:",FloorPrefix="valley-grave-floor:",MailPrefix="valley-grave-mail:";
    public static string EntryKey(Guid run)=>$"{EntryPrefix}{run:N}";
    public static string FloorKey(Guid run,int floor)=>$"{FloorPrefix}{run:N}:{floor}";
    public static string MailKey(Guid run)=>$"{MailPrefix}{run:N}";
    public static IEnumerable<uint> TemplateIds=>Jars.Append(Coin);

    /// <summary>12 个房间竖排：入口在 y=11，1 到 10 层向上，之后每 10 层循环使用同一批地图，100 层是塔顶。</summary>
    public static int RoomIndex(int floor)=>floor==0?0:floor==TopFloor?11:(floor-1)%10+1;
    public static LocalDungeonRoom Room(int floor,uint monster)
    {
        int index=RoomIndex(floor);
        ImmutableArray<LocalDungeonMonster> rows=floor==0?[]:[new(monster,135,(byte)((floor%10) switch {0=>3,3 or 6 or 9=>2,_=>0}))];
        return new(0,(byte)(11-index),index==11?Summit:Opening+(uint)index,rows);
    }
    public static uint RollMonster(bool bonus,Random random)=>bonus?BonusMonster:Monsters[random.Next(Monsters.Length)];
    public static bool RollBonus(Random random)=>random.Next(ChanceBase)<Chance;

    public static ImmutableArray<LocalGraveRunFloor> Floors(LocalAbaddonHistory history)
        =>LocalDazzlementRules.Read<LocalGraveRunFloor>(history,FloorPrefix).ToImmutableArray();
    private static int Best(IEnumerable<LocalGraveRunFloor> rows,long week)=>rows.Where(r=>r.Week==week).Select(r=>r.Floor).DefaultIfEmpty(0).Max();
    private static long PreviousWeek(long week)
    {
        var date=new DateOnly((int)(week/10000),(int)(week/100%100),(int)(week%100)).AddDays(-7);
        return date.Year*10000L+date.Month*100+date.Day;
    }
    public static LocalGraveRoster Roster(ImmutableArray<LocalAbaddonHistory> all,ushort character,long week)
    {
        var rows=ImmutableArray.CreateBuilder<LocalGraveRosterRow>();int total=0;
        foreach(var history in all)
        {
            var floors=Floors(history);
            total+=floors.Where(f=>f.Week==week).Sum(f=>f.Coins+f.BonusCoins+f.RankCoins);
            if(LocalDazzlementRules.Read<LocalGraveRunEntry>(history,EntryPrefix).Any(e=>e.Week==week))
                rows.Add(new(history.Character,history.Name,Best(floors,week)));
        }
        bool member=rows.Any(r=>r.Character==character);
        return new(rows.ToImmutable(),total,member?0:Best(Floors(all.Single(h=>h.Character==character)),PreviousWeek(week)));
    }
    public static void RequireSeat(LocalGraveRoster roster,ushort character)
    {
        if(roster.Rows.All(r=>r.Character!=character)&&roster.Rows.Length>=Seats)
            throw new InvalidDataException("本账号本周已有 6 个角色进入过冥灵之塔。");
    }
    /// <summary>硬币和名次奖励只在本周首次到达该层时发放，并受账号每周总量限制。</summary>
    public static LocalGraveRunFloor Clear(LocalValleySession run,LocalGraveRoster roster,Random random)
    {
        int left=Math.Max(0,WeeklyCoins-roster.Total);
        int Credit(int amount){int paid=Math.Min(left,amount);left-=paid;return paid;}
        bool fresh=run.Floor>(roster.Rows.FirstOrDefault(r=>r.Character==run.Character)?.Best??0);
        var choices=FloorCoins[run.Floor-1];
        int coins=fresh?Credit(choices[random.Next(choices.Length)]):0,bonus=run.Bonus?Credit(BonusCoins):0;
        uint jar=run.Bonus&&random.Next(ChanceBase)<Chance?Jars[random.Next(Jars.Length)]:0;
        int rank=run.Floor/10-1;
        int extra=fresh&&run.Floor%10==0&&rank<RankCoins.Length?Credit(RankCoins[rank]):0;
        return new(run.Run,run.Character,run.Week,run.Floor,coins,bonus,extra,jar,run.Bonus);
    }
    /// <summary>已入账但还没寄出的一局。中途断线的奖励在下次回到城镇时补寄。</summary>
    public static (Guid Run,ImmutableArray<LocalValleyPrize> Prizes)? Unpaid(LocalAbaddonHistory history)
    {
        foreach(var run in Floors(history).GroupBy(f=>f.Run))
        {
            if(history.Receipts.ContainsKey(MailKey(run.Key)))continue;
            uint coins=(uint)run.Sum(f=>f.Coins+f.BonusCoins+f.RankCoins);
            var prizes=run.Where(f=>f.Jar!=0).Select(f=>new LocalValleyPrize(f.Jar,1)).ToList();
            if(coins>0)prizes.Insert(0,new(Coin,coins));
            if(prizes.Count>0)return (run.Key,prizes.ToImmutableArray());
        }
        return null;
    }
}
