using System.Text.Json;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore:ILocalJoustHuntStore
{
    private const string JoustHuntDomain="joust_hunt";
    public bool JoustRecommended(uint dungeon,byte level)
        =>_playersRoot!=null&&_activityCatalog?.Recommended(dungeon,level)==true&&_activityCatalog.JoustReady;
    private LocalJoustHuntDay JoustDay(Db sql,long uid)
    {
        long day=LocalProgressionRules.DayKey(OnlineClock.GetUtcNow());
        string? raw=AdventureDoc(sql,uid,JoustHuntDomain);
        if(raw is null)return new(day,[]);
        var state=JsonSerializer.Deserialize<LocalJoustHuntDay>(raw);
        if(state?.Runs is null||state.Day>day||state.Runs.Count>LocalJoustHunt.Limit)
            throw new InvalidDataException("土罐骑士击败记录无效。");
        return state.Day<day?new(day,[]):state;
    }
    public Task<LocalJoustHuntDay> ReadJoustHuntAsync(LocalAccountSnapshot account,CancellationToken token)
        =>ReadActivityAsync(account,(sql,uid,_)=>JoustDay(sql,uid),token);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareJoustHuntAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot after,Guid run,CancellationToken token)
        =>PrepareGameplayChangeCore(account,before,character,after,null,token,onWrite:sql=>
        {
            if(!LocalFestivalCalendar.Active(2365)||character.Level<50)throw new InvalidDataException("土罐骑士活动不可用。");
            long uid=AdventureUid(sql,account.Account);
            var next=JoustDay(sql,uid).Kill(run);
            WriteActivityDocument(sql,uid,JoustHuntDomain,JsonSerializer.SerializeToNode(next)!.AsObject());
        });
}
