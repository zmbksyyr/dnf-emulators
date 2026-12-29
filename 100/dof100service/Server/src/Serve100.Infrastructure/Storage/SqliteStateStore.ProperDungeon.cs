using System.Text.Json;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore:ILocalProperDungeonStore
{
    private const string ProperDungeonDomain="event_proper_dungeon_mission";

    private static LocalProperDungeonState ProperDungeonState(long uid,string? raw)
    {
        try
        {
            var value=ActivityDocument(raw)["Progress"]?.Deserialize<LocalProperDungeonState>()??new();
            return value with {Version=Version(uid,raw)};
        }
        catch(JsonException ex){throw new InvalidDataException("Invalid proper dungeon progress",ex);}
    }

    private static void SaveProperDungeon(Db sql,long uid,string? raw,LocalProperDungeonState state)
    {
        var doc=ActivityDocument(raw);
        doc["Progress"]=JsonSerializer.SerializeToNode(state);
        WriteActivityDocument(sql,uid,ProperDungeonDomain,doc);
    }

    private void ApplyProperDungeonClear(Db sql,long uid,LocalAccountSnapshot account,int count)
    {
        if(account.Selected?.Level is not >=17||!LocalFestivalCalendar.Active(374))return;
        var raw=AdventureDoc(sql,uid,ProperDungeonDomain);
        var before=ProperDungeonState(uid,raw);
        var next=LocalProperDungeonRules.Visit(before,OnlineClock.GetUtcNow(),count);
        if(next!=before)SaveProperDungeon(sql,uid,raw,next);
    }

    public Task<LocalProperDungeonState> ReadProperDungeonAsync(LocalAccountSnapshot account,CancellationToken token)
        =>ReadActivityAsync(account,(sql,uid,_)=>LocalProperDungeonRules.Visit(
            ProperDungeonState(uid,AdventureDoc(sql,uid,ProperDungeonDomain)),OnlineClock.GetUtcNow(),0),token);

    public ValueTask<IPreparedLocalAssetsWrite> PrepareProperDungeonAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot after,LocalProperDungeonState state,CancellationToken token)
        =>PrepareGameplayChangeCore(account,before,character,after,null,token,onWrite:sql=>
        {
            long uid=AdventureUid(sql,account.Account);
            string? raw=AdventureDoc(sql,uid,ProperDungeonDomain);
            if(Version(uid,raw)!=state.Version||LocalProperDungeonRules.Week(OnlineClock.GetUtcNow())!=state.Week)
                throw new LocalEntryLeaseException();
            SaveProperDungeon(sql,uid,raw,state);
        });
}
