using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>
/// 冒险团各区域的每日属性。属性号 1..14、15..19、20..23 分三组，成品服每个普通区域各取一个且第一组不重复；
/// 成品服的抽取算法没有证据，本服按游戏日固定推算，同一天内所有人、所有请求看到的结果一致。
/// </summary>
public static class LocalAdventureRotation
{
    public const int Regions=8,Dungeons=14,Areas=6;

    public static DateOnly Day(DateTimeOffset now)=>DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).DateTime);
    public static int DayKey(DateOnly day)=>day.Year*10000+day.Month*100+day.Day;
    /// <summary>今日限定区域。成品服 2026-12-21 为 3，与日序号取模一致，其他日期未核对。</summary>
    public static int LimitedRegion(DateOnly day)=>day.DayNumber%Regions+1;

    /// <summary>N1881 八个普通区域，每个三字节。</summary>
    public static ImmutableArray<byte[]> Normal(DateOnly day)
    {
        var random=new Sequence(day,1);
        var first=random.Shuffle(1,14);
        return [..Enumerable.Range(0,Regions).Select(i=>new[]{first[i],random.Pick(15,19),random.Pick(20,23)})];
    }

    /// <summary>N1969 十四个讨伐地下城：每个区域最后一个多两项。</summary>
    public static ImmutableArray<byte[]> Conquest(DateOnly day)
    {
        var random=new Sequence(day,2);
        return [..Enumerable.Range(0,Dungeons).Select(i=>random.Distinct(i%7==6?5:3))];
    }

    /// <summary>C433 与远征文档 Rotation 的六个区域：1 区固定 FF，2 区两项，3 区三项，4 至 6 区四项。</summary>
    public static ImmutableArray<byte[]> Expedition(DateOnly day)
    {
        var random=new Sequence(day,3);
        return [[0xFF],[random.Pick(15,19),random.Pick(20,23)],random.Distinct(3),random.Distinct(4),random.Distinct(4),random.Distinct(4)];
    }

    private sealed class Sequence(DateOnly day,uint salt)
    {
        private ulong _state=(ulong)day.DayNumber<<8|salt;
        private int Next(int bound)
        {
            ulong z=_state+=0x9E3779B97F4A7C15;
            z=(z^(z>>30))*0xBF58476D1CE4E5B9;
            z=(z^(z>>27))*0x94D049BB133111EB;
            return (int)((z^(z>>31))%(uint)bound);
        }
        public byte Pick(int low,int high)=>(byte)(low+Next(high-low+1));
        public byte[] Shuffle(int low,int high)
        {
            var values=Enumerable.Range(low,high-low+1).Select(n=>(byte)n).ToArray();
            for(int i=values.Length-1;i>0;i--){int j=Next(i+1);(values[i],values[j])=(values[j],values[i]);}
            return values;
        }
        public byte[] Distinct(int count)
        {
            var values=new List<byte>{Pick(1,14),Pick(15,19),Pick(20,23)};
            while(values.Count<count)
            {
                byte extra=Pick(1,23);
                if(!values.Contains(extra))values.Add(extra);
            }
            return values.ToArray();
        }
    }
}
