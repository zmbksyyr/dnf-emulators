using System.Text.Json.Nodes;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore:ILocalPcRoomStore
{
    private const string PcRoomDomain="pcroom_state";
    public Task<LocalPcRoomState> ReadPcRoomAsync(LocalAccountSnapshot account,CancellationToken token)
        =>ReadActivityAsync(account,(sql,uid,owner)=>PcRoom(sql,uid,owner).State,token);

    // GM reads the same monotonic clock and day boundary as C624 without advancing the saved anchor.
    public LocalPcRoomState ProjectPcRoom(Microsoft.Data.Sqlite.SqliteConnection db,Microsoft.Data.Sqlite.SqliteTransaction tx,
        long uid,LocalAccountSnapshot owner)=>PcRoom(new Db(db,tx),uid,owner).State;

    private (JsonObject Doc,LocalPcRoomState State) PcRoom(Db sql,long uid,LocalAccountSnapshot owner)
    {
        string? raw=AdventureDoc(sql,uid,PcRoomDomain);
        var doc=ActivityDocument(raw);
        var now=OnlineClock.GetUtcNow();
        string day=LocalPcRoomRules.Day(now);
        int tier=LocalPcRoomRules.Tier;
        var state=Parse(()=>
        {
            bool today=doc["DayKey"]?.GetValue<string>()==day;
            long seconds=today?Number(doc,"OnlineSeconds"):0;
            long? through=null;
            if(doc["S9Online"] is JsonObject anchor&&anchor["Owner"]?.GetValue<string>()==owner.OwnerGuid.ToString("N")
                &&anchor["Epoch"]?.GetValue<long>()==owner.Epoch&&anchor["From"]?.GetValue<long>() is {} from)
            {
                long elapsed=Math.Max(0,(OnlineClock.GetTimestamp()-from)/OnlineClock.TimestampFrequency);
                through=from+elapsed*OnlineClock.TimestampFrequency;
                seconds+=LocalPcRoomRules.EligibleSeconds(elapsed,now);
            }
            bool rental=doc["LegendaryRentalDay"]?.GetValue<string>()==day&&
                (doc["S9RentalCharacters"] is not JsonArray ids||ids.Any(id=>id!.GetValue<int>()==owner.Selected!.Id));
            return new LocalPcRoomState(day,tier,Math.Clamp(seconds,0,86400),today?(int)Number(doc,"TimePointDailyClaimedMask"):0,
                (int)Number(doc,"TimePointPeriodClaimedMask"),(int)Number(doc,"TimePointPeriodProgress"),
                doc["LoginRewardDay"]?.GetValue<string>()==day,rental,Version(uid,raw))
                {Through=through,QqClaimedMask=today?(int)Number(doc,"QqClaimedMask")&63:0};
        },PcRoomDomain);
        return (doc,state);
    }

    private void WritePcRoom(Db sql,long uid,LocalAccountSnapshot owner,JsonObject doc,LocalPcRoomState state,bool online)
    {
        doc["QqClaimedMask"]=state.QqClaimedMask;
        doc["DayKey"]=state.Day;
        doc["OnlineSeconds"]=state.Seconds;
        doc["TimePointDailyClaimedMask"]=state.DailyMask;
        doc["TimePointPeriodClaimedMask"]=state.PeriodMask;
        doc["TimePointPeriodProgress"]=state.Progress;
        if(state.Login)doc["LoginRewardDay"]=state.Day;
        if(state.Rental)
        {
            if(doc["LegendaryRentalDay"]?.GetValue<string>()!=state.Day)doc["S9RentalCharacters"]=new JsonArray();
            doc["LegendaryRentalDay"]=state.Day;
            if(doc["S9RentalCharacters"] is JsonArray ids&&!ids.Any(id=>id!.GetValue<int>()==owner.Selected!.Id))
                ids.Add((int)owner.Selected!.Id);
        }
        doc["ObservedAt"]=OnlineClock.GetUtcNow().ToUnixTimeSeconds();
        if(online)doc["S9Online"]=new JsonObject {["Owner"]=owner.OwnerGuid.ToString("N"),["Epoch"]=owner.Epoch,
            ["From"]=state.Through??OnlineClock.GetTimestamp()};
        else doc.Remove("S9Online");
        WriteActivityDocument(sql,uid,PcRoomDomain,doc);
    }

    private void ChangePcRoomSession(Db sql,long uid,LocalAccountSnapshot account,bool start)
    {
        var (doc,state)=PcRoom(sql,uid,account);
        if(!start&&state.Through is null)return;
        WritePcRoom(sql,uid,account,doc,state,start);
    }

    public ValueTask<IPreparedLocalAssetsWrite> PreparePcRoomAsync(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalCharacter actor,LocalAssetsSnapshot after,LocalPcRoomState original,LocalPcRoomState next,CancellationToken token)
        =>PrepareGameplayChangeCore(account,assets,actor,after,null,token,onWrite:sql=>
        {
            long uid=AdventureUid(sql,account.Account);
            var (doc,state)=PcRoom(sql,uid,account);
            if(state.Version!=original.Version||state.Day!=original.Day||state.Tier!=original.Tier)
                throw new LocalEntryLeaseException();
            WritePcRoom(sql,uid,account,doc,next,true);
        });
}
