using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore : ILocalWeiyangStore
{
    public async Task<(ImmutableArray<LocalWeiyangCompass> Tickets,LocalAssetsSnapshot? Assets)> ReadWeiyangAsync(
        LocalAccountSnapshot account,bool inventory,CancellationToken token)
    {
        try
        {
            using var db=await OpenAssetsDatabase(token);
            using var tx=db.BeginTransaction(deferred:true);
            var current=await ReadLocalSnapshot(db,tx,token);
            FenceAssets(current,account);
            ImmutableArray<LocalWeiyangCompass> tickets=[];
            if(db is NativeStorageSql.PlayersConnection)
            {
                var sql=new Db(db,tx);
                if(sql.Value("SELECT count(*) FROM sqlite_master WHERE type='table' AND name IN ('native_weiyang_instance','native_weiyang_compass')") is 2L)
                    tickets=ReadCompasses(sql,CompassOwner(sql,current));
            }
            var assets=inventory?await ReadAssets(db,tx,current,token):null;
            if(assets!=null)LocalAssetsRules.Validate(assets,current);
            token.ThrowIfCancellationRequested();
            tx.Commit();
            return (tickets,assets);
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("WeiyangInventory",ex);}
    }

    private static long CompassOwner(Db sql,LocalAccountSnapshot account)=>sql.Value("""
        SELECT c.id FROM s9a1_roster r JOIN character c ON c.id=r.native_id AND c.creation_id=r.creation_id
        JOIN s9a1_accounts a ON c.account_id=a.native_id WHERE r.local_id=@p0 AND a.local_key=@p1
        """,account.Selected!.Id,account.Account) as long? ?? throw new LocalEntryLeaseException();

    private static ImmutableArray<LocalWeiyangCompass> ReadCompasses(Db sql,long owner)
        =>sql.Read("""
            SELECT i.slot,i.template,i.identity,i.core FROM native_weiyang_instance i
            JOIN native_weiyang_compass c ON c.character_id=i.character_id AND i.slot=c.slot AND i.template=c.template
            WHERE i.character_id=@p0 AND i.list=48 AND i.slot BETWEEN 0 AND 99 AND i.locked=0 AND i.expires=0
              AND length(i.core)=153 AND substr(i.core,129,16)=c.special ORDER BY i.slot
            """,r=>new LocalWeiyangCompass(checked((ushort)r.GetInt64(0)),checked((uint)r.GetInt64(1)),
                r.GetString(2),((byte[])r[3]).ToImmutableArray()),owner)
            .Where(ticket=>ticket.Usable).ToImmutableArray();

    public ValueTask<IPreparedLocalAssetsWrite> PrepareWeiyangEntryAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalWeiyangCompass ticket,CancellationToken token)
    {
        if(_playersRoot is null||!ticket.Usable||next.Receipts.Count!=before.Receipts.Count+1
            ||!next.Receipts.Keys.Except(before.Receipts.Keys).Single().StartsWith("weiyang-entry:",StringComparison.Ordinal))
            throw new InvalidDataException("Weiyang entry requires a new admission receipt");
        return PrepareGameplayChangeCore(account,before,character,next,null,token,weiyang:ticket);
    }

    private static void ConsumeWeiyang(SqliteConnection db,SqliteTransaction tx,LocalAccountSnapshot current,LocalWeiyangCompass ticket)
    {
        var sql=new Db(db,tx);
        long owner=CompassOwner(sql,current);
        if(!ReadCompasses(sql,owner).Any(ticket.Matches))throw new InvalidDataException("Selected compass changed before admission");
        sql.Execute("DELETE FROM native_weiyang_instance WHERE character_id=@p0 AND list=48 AND slot=@p1 AND identity=@p2",
            owner,ticket.Slot,ticket.Identity);
        if(sql.Value("SELECT changes()") is not 1L)throw new InvalidDataException("Compass instance not consumed");
        sql.Execute("DELETE FROM native_weiyang_compass WHERE character_id=@p0 AND slot=@p1 AND template=@p2",
            owner,ticket.Slot,ticket.Template);
        if(sql.Value("SELECT changes()") is not 1L)throw new InvalidDataException("Compass slot not consumed");
    }
}
