using System.Text.Json;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore:ILocalNeoDimensionStore
{
    private const string NeoDomain="neo_dimension_2631";
    public Task<string?> ReadNeoDimensionAsync(LocalAccountSnapshot account,CancellationToken token)
        =>ReadActivityAsync(account,(sql,uid,_)=>AdventureDoc(sql,uid,NeoDomain),token);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareNeoDimensionAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAssetsSnapshot after,string? previous,LocalNeoDimensionRules.Book book,CancellationToken token)
        =>PrepareGameplayChangeCore(account,before,account.Selected!,after,null,token,onWrite:sql=>
        {
            long uid=AdventureUid(sql,account.Account);
            if(AdventureDoc(sql,uid,NeoDomain)!=previous||!LocalFestivalCalendar.Active(LocalNeoDimensionRules.Event))
                throw new LocalEntryLeaseException();
            WriteAdventureDoc(sql,uid,NeoDomain,JsonSerializer.Serialize(book));
        });
}
