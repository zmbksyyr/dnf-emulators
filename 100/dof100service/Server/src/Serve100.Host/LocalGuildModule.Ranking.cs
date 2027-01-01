using Serve100.Game;
using P = Serve100.Protocol.LocalGuildPackets;

namespace Serve100.Host;

public sealed partial class LocalGuildService
{
    private static readonly string[] ScoreNames=["公会总人数","周活跃角色","公会贡献度","公会地下城进行率","公会成员冒险团Lv","公会成员决斗等级"];
    private static readonly P.RankingScores NoScores=new(0,new uint[LocalGuildRankingRules.Count]);

    /// <summary>结算到期的设施升级和每月排名。</summary>
    private async ValueTask AdvanceGuildsAsync(CancellationToken token)
    {
        await RecoverCargoUpgradesAsync(token);
        await RecoverDonationsAsync(token);
        if(_registry.AdvanceFacilities(Now)|LocalGuildRankingRules.Settle(_registry.State.Guilds,_clock.GetUtcNow()))Commit();
    }

    private (P.RankingScores Current,P.RankingScores Last) RankingOf(LocalGuild guild)
    {
        var now=_clock.GetUtcNow();
        return (new((uint)(Array.IndexOf(LocalGuildRankingRules.Ordered(_registry.Guilds,now),guild)+1),LocalGuildRankingRules.Scores(guild,now)),
            new(LocalGuildRankingRules.LastRank(_registry.Guilds,guild),guild.Ranking.Last));
    }
    private byte[] RankingPacket(LocalGuild guild)
    {
        var (current,last)=RankingOf(guild);
        return P.GuildRanking(guild.Id,current,last,guild.Ranking.PreviousRank);
    }

    internal Task<object> GmEditRankingAsync(uint guildId,uint?[] current,uint[] last,uint previousRank,CancellationToken token,LocalGuildRanking? expected=null)
        =>GmChangeAsync(guildId,guild=>
        {
            if(expected!=null&&(expected.Month!=guild.Ranking.Month||expected.PreviousRank!=guild.Ranking.PreviousRank
                ||!expected.Current.SequenceEqual(guild.Ranking.Current)||!expected.Last.SequenceEqual(guild.Ranking.Last)))
                throw new InvalidDataException("gm_guild_hall_changed");
            guild.Ranking.Current=current;guild.Ranking.Last=last;guild.Ranking.PreviousRank=previousRank;
            return 0;
        },token);

    private object GmRanking(LocalGuild guild)
    {
        var now=_clock.GetUtcNow();
        var (current,last)=RankingOf(guild);
        return new
        {
            month=guild.Ranking.Month,currentRank=current.Rank,currentTotal=current.Total,lastRank=last.Rank,lastTotal=last.Total,previousRank=guild.Ranking.PreviousRank,
            items=ScoreNames.Select((name,i)=>new {name,maximum=LocalGuildRankingRules.Maximum[i],
                actual=LocalGuildRankingRules.Actual(guild,(LocalGuildScore)i,now),current=guild.Ranking.Current[i],last=guild.Ranking.Last[i]}).ToArray()
        };
    }
}
