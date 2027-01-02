using System.Text.Json;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore:ILocalDanjinStore
{
    private const string DanjinDomain="danjin";
    private LocalDanjinState DanjinState(string? raw,LocalAccountSnapshot account)
    {
        var state=LocalDanjinState.Read(raw);
        var now=OnlineClock.GetUtcNow();
        bool active=LocalFestivalCalendar.Active(389,now.ToUnixTimeSeconds());
        state.Visit(now,active);
        if(active&&state.Session==account.OwnerGuid&&state.Epoch==account.Epoch&&state.Session!=Guid.Empty)
        {
            long seconds=Math.Max(0,(OnlineClock.GetTimestamp()-state.Since)/OnlineClock.TimestampFrequency);
            state.Progress[6]=(int)Math.Min(int.MaxValue,state.Progress[6]+seconds);
            state.Since+=seconds*OnlineClock.TimestampFrequency;
        }
        return state;
    }
    private void UpdateDanjin(Db db,long uid,LocalAccountSnapshot account,IEnumerable<LocalActivityFact> facts,bool? start=null)
    {
        var raw=AdventureDoc(db,uid,DanjinDomain);
        var state=DanjinState(raw,account);
        if(start==true)
        {
            state.Session=account.OwnerGuid;
            state.Epoch=account.Epoch;
            state.Since=OnlineClock.GetTimestamp();
        }
        else if(start==false)state.Session=Guid.Empty;
        state.Record(facts);
        WriteActivityDocument(db,uid,DanjinDomain,ActivityDocument(JsonSerializer.Serialize(state)));
    }
    public Task<(string? Raw,LocalDanjinState State)> ReadDanjinAsync(LocalAccountSnapshot account,CancellationToken token)
        =>ReadActivityAsync(account,(sql,uid,owner)=>
        {
            string? raw=AdventureDoc(sql,uid,DanjinDomain);
            return (raw,DanjinState(raw,owner));
        },token);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareDanjinAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot after,string? previous,LocalDanjinState state,CancellationToken token)
        =>PrepareGameplayChangeCore(account,before,character,after,null,token,onWrite:sql=>
        {
            long uid=AdventureUid(sql,account.Account);
            if(AdventureDoc(sql,uid,DanjinDomain)!=previous)throw new LocalEntryLeaseException();
            WriteActivityDocument(sql,uid,DanjinDomain,ActivityDocument(JsonSerializer.Serialize(state)));
        });
}
