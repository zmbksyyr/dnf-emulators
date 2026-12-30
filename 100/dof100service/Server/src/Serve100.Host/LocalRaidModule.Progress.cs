using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Host;

// 团本进度存库：已开团的队伍每次发布名册时写入 native_raid_progress，队伍解散或结束即删除。
// 服务端重启后首个连入团本频道的会话触发恢复，全部座位按掉线处理，玩家用原生“归队”回到原团。
// 计时按开团时记录的 Unix 秒继续走，停服期间不暂停。
public static partial class LocalRaidModule
{
    private sealed record SeatRecord(string Account,LocalRaidMember Actor,byte Squad,Guid CompletedMovie,byte Clears=0);
    private sealed record LobbyRecord(int Version,int Channel,LocalRaidState State,SeatRecord[] Seats);
    private const int ProgressVersion=1;
    // 重启后给离线座位的归队时限。游戏规则里的掉线等待仍是 300 秒。
    private const long RestoredSeatSeconds=3600;

    internal static string SerializeProgress(int channel,LocalRaidState state,IEnumerable<(string Account,LocalRaidMember Actor,byte Squad,Guid Movie,byte Clears)> seats)
        =>JsonSerializer.Serialize(new LobbyRecord(ProgressVersion,channel,state,
            seats.Select(s=>new SeatRecord(s.Account,s.Actor,s.Squad,s.Movie,s.Clears)).ToArray()));

    internal static (int Channel,LocalRaidState State,(string Account,LocalRaidMember Actor,byte Squad,Guid Movie,byte Clears)[] Seats)? DeserializeProgress(
        string document,TimeProvider time)
    {
        LobbyRecord? record;
        try{record=JsonSerializer.Deserialize<LobbyRecord>(document);}
        catch(JsonException){return null;}
        if(record is not {Version:ProgressVersion,Channel:45 or 50 or 67 or 76,State:{Key:>0,Timer:{Running:true} timer} state}
            ||record.Seats is not {Length:>0} seats||state.Channel!=record.Channel)return null;
        // 进程内计时基准不能跨重启，按开团 Unix 秒换算回当前进程的时间戳。
        long now=time.GetUtcNow().ToUnixTimeSeconds();
        long elapsed=Math.Clamp(now-timer.StartedAt,0,LocalRaidTimer.Duration);
        var rebased=timer with {Origin=time.GetTimestamp()-elapsed*time.TimestampFrequency};
        return (record.Channel,state with {Timer=rebased},seats.Select(s=>(s.Account,s.Actor,s.Squad,s.CompletedMovie,s.Clears)).ToArray());
    }

    private sealed partial class Directory
    {
        private bool restored;

        private async ValueTask Persist(Lobby team)
        {
            try
            {
                if(lobbies.TryGetValue(team.Key,out var live)&&live==team&&team.State.Timer is {Running:true}&&team.Seats.Count>0
                    &&!(team.State.Finished&&(team.State.Classic!=null||team.Seats.All(s=>s.CompletedMovie!=Guid.Empty))))
                    await store.SaveRaidProgressAsync(team.Key,SerializeProgress(team.Channel,team.State,
                        team.Seats.Select(s=>(s.Account,s.Actor,s.Squad,s.CompletedMovie,s.Clears))),CancellationToken.None);
                else await store.DeleteRaidProgressAsync(team.Key,CancellationToken.None);
            }
            catch(LocalEntryPersistenceException){}
        }

        private async ValueTask Restore()
        {
            if(restored)return;
            restored=true;
            IReadOnlyList<(uint Key,string Document,long Updated)> rows;
            try{rows=await store.ReadRaidProgressAsync(CancellationToken.None);}
            catch(LocalEntryPersistenceException){return;}
            foreach(var row in rows)
            {
                if(lobbies.ContainsKey(row.Key))continue;
                if(DeserializeProgress(row.Document,time) is not {} saved||saved.State.Key!=row.Key
                    ||saved.State.Timer!.Elapsed(time)>=saved.State.Limit&&!saved.State.Finished)
                {
                    try{await store.DeleteRaidProgressAsync(row.Key,CancellationToken.None);}catch(LocalEntryPersistenceException){}
                    continue;
                }
                var seats=saved.Seats.Select(s=>new Seat(s.Account,s.Actor){Squad=s.Squad,Clears=s.Clears,CompletedMovie=s.Movie,
                    Expires=Now+RestoredSeatSeconds}).ToList();
                lobbies.Add(row.Key,new Lobby(saved.Channel,saved.State,seats));
            }
        }
    }
}
