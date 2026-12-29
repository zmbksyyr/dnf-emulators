using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore:ILocalGoldenDustStore
{
    private const string GoldenDustDomain="golden_dust_state";
    public Task<LocalGoldenDustState> ReadGoldenDustAsync(LocalAccountSnapshot account,CancellationToken token)
        =>ReadActivityAsync(account,(sql,uid,_)=>
        {
            string? raw=AdventureDoc(sql,uid,GoldenDustDomain);
            var doc=ActivityDocument(raw);
            int count=Parse(()=>checked((int)Number(doc,"Prayers")),GoldenDustDomain);
            if(count<0)throw new InvalidDataException("Negative golden dust prayer count");
            return new LocalGoldenDustState(count,Version(uid,raw));
        },token);

    public ValueTask<IPreparedLocalAssetsWrite> PrepareGoldenDustAsync(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalCharacter actor,LocalAssetsSnapshot after,LocalGoldenDustState original,CancellationToken token)
        =>PrepareGameplayChangeCore(account,assets,actor,after,null,token,onWrite:sql=>
        {
            long uid=AdventureUid(sql,account.Account);
            string? raw=AdventureDoc(sql,uid,GoldenDustDomain);
            var doc=ActivityDocument(raw);
            if(original.Version!=Version(uid,raw)||Number(doc,"Prayers")!=original.Prayers
                ||!LocalFestivalCalendar.Active(LocalGoldenDustRules.Event,OnlineClock.GetUtcNow().ToUnixTimeSeconds()))
                throw new LocalEntryLeaseException();
            doc["Prayers"]=checked(original.Prayers+1);
            WriteActivityDocument(sql,uid,GoldenDustDomain,doc);
        });
}
