using System.Text.Json;
using System.Text.Json.Nodes;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore:ILocalFestivalAttendanceStore
{
    private const string FestivalAttendanceDomain="festival_attendance";

    public Task<LocalFestivalAttendanceState> ReadFestivalAttendanceAsync(LocalAccountSnapshot account,CancellationToken token)
        =>ReadActivityAsync(account,(sql,uid,owner)=>FestivalAttendance(sql,uid,owner).State,token);

    private (JsonObject Doc,LocalFestivalAttendanceState State) FestivalAttendance(Db sql,long uid,LocalAccountSnapshot owner)
    {
        string? raw=AdventureDoc(sql,uid,FestivalAttendanceDomain);
        var doc=ActivityDocument(raw);
        LocalFestivalAttendanceState state;
        try
        {
            state=doc["Progress"]?.Deserialize<LocalFestivalAttendanceState>()??new();
            state.Validate();
        }
        catch(JsonException ex){throw new InvalidDataException("Invalid festival attendance progress",ex);}
        long seconds=0;
        if(doc["S9Online"] is JsonObject anchor&&anchor["Owner"]?.GetValue<string>()==owner.OwnerGuid.ToString("N")
            &&anchor["Epoch"]?.GetValue<long>()==owner.Epoch&&anchor["From"]?.GetValue<long>() is {} from)
        {
            seconds=Math.Max(0,(OnlineClock.GetTimestamp()-from)/OnlineClock.TimestampFrequency);
            state=state with {Through=from+seconds*OnlineClock.TimestampFrequency};
        }
        var now=OnlineClock.GetUtcNow();
        long unix=now.ToUnixTimeSeconds();
        long Elapsed(ushort id)
        {
            var setting=LocalFestivalCalendar.Get(id);
            if(!LocalFestivalCalendar.Enabled(setting,unix))return 0;
            return setting is {Mode:"scheduled",StartUnix:{} first}?Math.Min(seconds,unix-first):seconds;
        }
        state=LocalFestivalAttendanceRules.Visit(state,now,Elapsed(313),
            owner.Selected?.Level>=17&&LocalFestivalCalendar.Active(2208,unix),Elapsed(2347));
        return (doc,state with {Version=Version(uid,raw)});
    }

    private static void WriteFestivalAttendance(Db sql,long uid,JsonObject doc,LocalFestivalAttendanceState state)
    {
        state.Validate();
        doc["Progress"]=JsonSerializer.SerializeToNode(state);
        if(state.Through is {} through&&doc["S9Online"] is JsonObject anchor)anchor["From"]=through;
        WriteActivityDocument(sql,uid,FestivalAttendanceDomain,doc);
    }

    private void ChangeFestivalAttendanceSession(Db sql,long uid,LocalAccountSnapshot owner,bool start)
    {
        var (doc,state)=FestivalAttendance(sql,uid,owner);
        if(start)
        {
            doc["S9Online"]=new JsonObject {["Owner"]=owner.OwnerGuid.ToString("N"),["Epoch"]=owner.Epoch,
                ["From"]=OnlineClock.GetTimestamp()};
            state=state with {Through=null};
        }
        else
        {
            if(state.Through is null)return;
            doc.Remove("S9Online");
        }
        WriteFestivalAttendance(sql,uid,doc,state);
    }

    public ValueTask<IPreparedLocalAssetsWrite> PrepareFestivalAttendanceAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot after,LocalFestivalClaim claim,CancellationToken token)
        =>PrepareGameplayChangeCore(account,before,character,after,null,token,onWrite:sql=>
        {
            long uid=AdventureUid(sql,account.Account);
            string? raw=AdventureDoc(sql,uid,FestivalAttendanceDomain);
            if(Version(uid,raw)!=claim.Before.Version||LocalFestivalAttendanceRules.Day(OnlineClock.GetUtcNow())!=claim.Before.Day)
                throw new LocalEntryLeaseException();
            WriteFestivalAttendance(sql,uid,ActivityDocument(raw),claim.After);
        });
}
