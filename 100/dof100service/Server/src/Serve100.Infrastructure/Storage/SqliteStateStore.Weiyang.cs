using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore : ILocalWeiyangStore,ILocalWeiyangCraftStore
{
    public async Task<(ImmutableArray<LocalWeiyangCompass> Tickets,LocalAssetsSnapshot? Assets,ImmutableArray<ushort> FreeSlots)> ReadWeiyangAsync(
        LocalAccountSnapshot account,bool inventory,CancellationToken token)
    {
        try
        {
            using var db=await OpenAssetsDatabase(token);
            using var tx=db.BeginTransaction(deferred:true);
            var current=await ReadLocalSnapshot(db,tx,token);
            FenceAssets(current,account);
            ImmutableArray<LocalWeiyangCompass> tickets=[];
            ImmutableArray<ushort> free=[];
            if(db is NativeStorageSql.PlayersConnection)
            {
                var sql=new Db(db,tx);
                if(sql.Value("SELECT count(*) FROM sqlite_master WHERE type='table' AND name IN ('native_weiyang_instance','native_weiyang_compass')") is 2L)
                {
                    var owner=CompassOwner(sql,current);
                    tickets=ReadCompasses(sql,owner);
                    if(inventory)
                    {
                        // Even locked or unsupported tickets reserve their original slot.
                        var taken=sql.Read("""
                            SELECT slot FROM native_weiyang_instance WHERE character_id=@p0 AND list=48
                            UNION SELECT slot FROM native_weiyang_compass WHERE character_id=@p0
                            """,r=>r.GetInt32(0),owner).ToHashSet();
                        free=Enumerable.Range(0,100).Where(slot=>!taken.Contains(slot)).Select(slot=>(ushort)slot).ToImmutableArray();
                    }
                }
            }
            var assets=inventory?await ReadAssets(db,tx,current,token):null;
            if(assets!=null)LocalAssetsRules.Validate(assets,current);
            token.ThrowIfCancellationRequested();
            tx.CommitWrite();
            return (tickets,assets,free);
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

    public ValueTask<IPreparedLocalAssetsWrite> PrepareCompassGiftAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalItemAsset box,ImmutableArray<LocalWeiyangCompass> incoming,CancellationToken token)
    {
        if(_playersRoot is null||!LocalWeiyangCompass.IsGiftBox(box.Template.TemplateId)||box.Location!=0
            ||incoming.IsDefaultOrEmpty||incoming.Length>100||incoming.Select(c=>c.Identity).Distinct().Count()!=incoming.Length
            ||incoming.Any(c=>!LocalWeiyangCompass.IsBoundFirstFloor(c.Template)||!c.Usable))
            throw new InvalidDataException("Invalid native compass gift");
        var next=LocalAssetsRules.Consume(account,before,new LocalAssetDebit(box.InstanceId,(uint)incoming.Length,box));
        return PrepareGameplayChangeCore(account,before,account.Selected!,next,null,token,compassImport:incoming);
    }

    public ValueTask<IPreparedLocalAssetsWrite> PrepareCompassImportAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        ImmutableArray<LocalWeiyangCompass> incoming,CancellationToken token)
    {
        if(_playersRoot is null||incoming.IsDefaultOrEmpty||incoming.Length>100)
            throw new InvalidDataException("Compass import requires a native inventory");
        var debits=incoming.Select(ticket=>
        {
            var row=before.Items.SingleOrDefault(x=>x.InstanceId.ToString("N")==ticket.Identity);
            if(row is null||!LocalWeiyangCompass.FromBag(row,ticket.Slot).Matches(ticket))
                throw new InvalidDataException("Compass import source changed");
            return new LocalAssetDebit(row.InstanceId,1,row);
        }).ToArray();
        var next=LocalAssetsRules.Consume(account,before,debits);
        return PrepareGameplayChangeCore(account,before,account.Selected!,next,null,token,compassImport:incoming);
    }

    private static void InsertCompasses(SqliteConnection db,SqliteTransaction tx,LocalAccountSnapshot current,
        ImmutableArray<LocalWeiyangCompass> incoming)
    {
        var sql=new Db(db,tx);
        long owner=CompassOwner(sql,current);
        foreach(var ticket in incoming)
        {
            sql.Execute("""
                INSERT INTO native_weiyang_compass(character_id,slot,template,special,origin,created_utc)
                VALUES(@p0,@p1,@p2,@p3,'inventory',@p4)
                """,owner,ticket.Slot,ticket.Template,ticket.Core.AsSpan(128,16).ToArray(),DateTimeOffset.UtcNow.ToString("O"));
            sql.Execute("""
                INSERT INTO native_weiyang_instance(character_id,list,slot,template,core,identity,origin,locked,expires,trade_consumed)
                VALUES(@p0,48,@p1,@p2,@p3,@p4,'inventory',0,0,0)
                """,owner,ticket.Slot,ticket.Template,ticket.Core.ToArray(),ticket.Identity);
        }
        var stored=ReadCompasses(sql,owner);
        if(incoming.Any(ticket=>!stored.Any(ticket.Matches)))throw new InvalidDataException("Compass import did not round-trip");
    }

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
        if(ticket.Info.RequiredPower>0&&LocalWeiyangOdd.WornPower(WeiyangRows(sql,owner))<ticket.Info.RequiredPower)
            throw new InvalidDataException("Equipped jade changed before admission");
        sql.Execute("DELETE FROM native_weiyang_instance WHERE character_id=@p0 AND list=48 AND slot=@p1 AND identity=@p2",
            owner,ticket.Slot,ticket.Identity);
        if(sql.Value("SELECT changes()") is not 1L)throw new InvalidDataException("Compass instance not consumed");
        sql.Execute("DELETE FROM native_weiyang_compass WHERE character_id=@p0 AND slot=@p1 AND template=@p2",
            owner,ticket.Slot,ticket.Template);
        if(sql.Value("SELECT changes()") is not 1L)throw new InvalidDataException("Compass slot not consumed");
    }
}
