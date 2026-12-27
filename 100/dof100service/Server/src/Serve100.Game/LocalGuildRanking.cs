using System.Text.Json.Serialization;

namespace Serve100.Game;

/// <summary>公会窗口“排名”页的六项点数，顺序同客户端 0xE1CA10。每项 1 人/1 级/1 点计 1 分，上限取自客户端标尺。</summary>
public enum LocalGuildScore { Members, WeeklyActive, Contribution, Dungeon, Adventure, Duel }

public sealed class LocalGuildRanking
{
    /// <summary>当前统计月的起点（每月 1 日北京时间 06:00）。</summary>
    public long Month { get; set; }
    /// <summary>GM 指定的当月点数，null 按实际数据；月结后清空。</summary>
    public uint?[] Current { get; set; } = new uint?[LocalGuildRankingRules.Count];
    /// <summary>上月结算点数，即界面的 LAST RECORD。</summary>
    public uint[] Last { get; set; } = new uint[LocalGuildRankingRules.Count];
    /// <summary>上上月名次，只用于“对比上月”；0 为没有。</summary>
    public uint PreviousRank { get; set; }
    [JsonIgnore] public uint LastTotal=>(uint)Last.Sum(value=>value);
}

public static class LocalGuildRankingRules
{
    public const int Count=6;
    public static readonly uint[] Maximum=[100,90,1000,120,9450,7000];

    /// <summary>公会地下城按当月通关计，其余已接入的项目按成员数据计。</summary>
    public static uint Actual(LocalGuild guild,LocalGuildScore score,DateTimeOffset now)
    {
        long week=LocalCashPurchaseLimits.WeekStart(now);
        long value=score switch
        {
            LocalGuildScore.Members=>guild.Members.Count,
            LocalGuildScore.Dungeon=>guild.Dungeon.Month==guild.Ranking.Month?guild.Dungeon.MonthlyClears:0,
            LocalGuildScore.WeeklyActive=>guild.Members.Count(m=>m.LastSeen>=week),
            // 月结时统计的是刚结束的那个月。
            LocalGuildScore.Contribution=>guild.Members.Where(m=>m.ContributionMonth==guild.Ranking.Month).Sum(m=>(long)m.MonthlyContribution),
            // 冒险团按账号共用，同账号多个角色只算一次。
            LocalGuildScore.Adventure=>guild.Members.GroupBy(m=>m.Account).Sum(g=>(long)g.Max(m=>m.AdventureLevel)),
            _=>0
        };
        return (uint)Math.Min(value,Maximum[(int)score]);
    }
    public static uint[] Scores(LocalGuild guild,DateTimeOffset now)
        =>Enumerable.Range(0,Count).Select(i=>guild.Ranking.Current[i]??Actual(guild,(LocalGuildScore)i,now)).ToArray();
    public static uint Total(LocalGuild guild,DateTimeOffset now)=>(uint)Scores(guild,now).Sum(value=>value);

    /// <summary>当月排名：总点数从高到低，同分按公会编号。</summary>
    public static LocalGuild[] Ordered(IEnumerable<LocalGuild> guilds,DateTimeOffset now)
        =>guilds.OrderByDescending(g=>Total(g,now)).ThenBy(g=>g.Id).ToArray();
    /// <summary>上月名次；上月没有点数的公会不参与排名，返回 0。</summary>
    public static uint LastRank(IEnumerable<LocalGuild> guilds,LocalGuild guild)
        =>(uint)(Array.IndexOf(guilds.Where(g=>g.Ranking.LastTotal>0).OrderByDescending(g=>g.Ranking.LastTotal).ThenBy(g=>g.Id).ToArray(),guild)+1);

    /// <summary>跨过每月 1 日 06:00 后，把当月点数转为上月点数。</summary>
    public static bool Settle(IReadOnlyCollection<LocalGuild> guilds,DateTimeOffset now)
    {
        long month=LocalCashPurchaseLimits.MonthStart(now);
        foreach(var guild in guilds.Where(g=>g.Ranking.Month==0))guild.Ranking.Month=month;
        var due=guilds.Where(g=>g.Ranking.Month!=month).Select(g=>(Guild:g,Rank:LastRank(guilds,g),Scores:Scores(g,now))).ToArray();
        foreach(var (guild,rank,scores) in due)
            guild.Ranking=new(){Month=month,Last=scores,PreviousRank=rank};
        return due.Length>0;
    }
}
