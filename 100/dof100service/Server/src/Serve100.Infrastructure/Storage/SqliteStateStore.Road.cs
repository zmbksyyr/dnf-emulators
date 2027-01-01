using System.Text.Json;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore:ILocalRoadStore
{
    private const string RoadDomain="dpl-road";
    public Task<(string? Raw,LocalRoadBook Book)> ReadRoadAsync(LocalAccountSnapshot account,int week,CancellationToken token)
        =>ReadActivityAsync(account,(sql,uid,_)=>
        {
            string? raw=AdventureDoc(sql,uid,RoadDomain);
            var book=raw==null?new LocalRoadBook(week):JsonSerializer.Deserialize<LocalRoadBook>(raw)
                ??throw new InvalidDataException("Empty road book");
            return (raw,book.Current(week));
        },token);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareRoadAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter actor,LocalAssetsSnapshot after,string? previous,LocalRoadBook book,CancellationToken token)
        =>PrepareGameplayChangeCore(account,before,actor,after,null,token,onWrite:sql=>
        {
            long uid=AdventureUid(sql,account.Account);
            var now=OnlineClock.GetUtcNow();
            if(AdventureDoc(sql,uid,RoadDomain)!=previous||LocalRoad.Week(now)!=book.Week
                ||!LocalFestivalCalendar.Active(LocalRoad.Event,now.ToUnixTimeSeconds()))throw new LocalEntryLeaseException();
            WriteActivityDocument(sql,uid,RoadDomain,ActivityDocument(JsonSerializer.Serialize(book)));
        });
}
