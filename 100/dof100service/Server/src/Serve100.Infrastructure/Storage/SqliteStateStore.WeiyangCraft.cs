using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    public async Task<(ImmutableArray<LocalWeiyangRow> Rows,LocalAssetsSnapshot? Assets)> ReadWeiyangRowsAsync(
        LocalAccountSnapshot account,bool assets,CancellationToken token)
    {
        if(_playersRoot is null)return ([],null);
        try
        {
            using var db=await OpenAssetsDatabase(token);
            using var tx=db.BeginTransaction(deferred:true);
            var current=await ReadLocalSnapshot(db,tx,token);
            FenceAssets(current,account);
            var sql=new Db(db,tx);
            if(sql.Value("SELECT count(*) FROM sqlite_master WHERE type='table' AND name='native_weiyang_instance'") is not 1L)
                return ([],null);
            var rows=WeiyangRows(sql,CompassOwner(sql,current));
            var bag=assets?await ReadAssets(db,tx,current,token):null;
            if(bag is not null)LocalAssetsRules.Validate(bag,current);
            tx.CommitWrite();
            return (rows,bag);
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("WeiyangRows",ex);}
    }

    private static ImmutableArray<LocalWeiyangRow> WeiyangRows(Db sql,long owner)
        =>sql.Read("""
            SELECT list,slot,template,identity,core,origin,locked,expires,trade_consumed
            FROM native_weiyang_instance WHERE character_id=@p0 ORDER BY list,slot
            """,r=>new LocalWeiyangRow(checked((byte)r.GetInt32(0)),checked((ushort)r.GetInt32(1)),checked((uint)r.GetInt64(2)),
                r.GetString(3),((byte[])r[4]).ToImmutableArray(),r.GetString(5),r.GetInt32(6)!=0,r.GetInt64(7),r.GetInt32(8)!=0),owner)
            .ToImmutableArray();

    public ValueTask<IPreparedLocalAssetsWrite> PrepareWeiyangChangeAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,LocalWeiyangChange change,CancellationToken token)
    {
        if(_playersRoot is null||change.Remove.IsDefault||change.Put.IsDefault||change.Remove.IsEmpty&&change.Put.IsEmpty)
            throw new InvalidDataException("Empty Weiyang change or missing native inventory");
        return PrepareGameplayChangeCore(account,before,account.Selected!,next,null,token,weiyangChange:change);
    }

    public ValueTask<IPreparedLocalAssetsWrite> PrepareWeiyangSettlementAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,CancellationToken token)
    {
        if(_playersRoot is null||next.Receipts.Count!=before.Receipts.Count+1
            ||!next.Receipts.Keys.Except(before.Receipts.Keys).Single().StartsWith("weiyang-return:",StringComparison.Ordinal))
            throw new InvalidDataException("Weiyang settlement requires its own receipt");
        return PrepareGameplayChangeCore(account,before,account.Selected!,next,null,token);
    }

    private static void WriteWeiyangRows(SqliteConnection db,SqliteTransaction tx,LocalAccountSnapshot current,LocalWeiyangChange change)
    {
        var sql=new Db(db,tx);
        long owner=CompassOwner(sql,current);
        var live=WeiyangRows(sql,owner).ToDictionary(x=>(x.List,x.Slot));
        foreach(var row in change.Remove)
        {
            if(!row.Valid||row.Locked||row.Expires!=0||!live.Remove((row.List,row.Slot),out var prior)||!prior.Same(row))
                throw new InvalidDataException("Weiyang source changed before commit");
            if(row.List==48)
            {
                sql.Execute("""
                    DELETE FROM native_weiyang_compass WHERE character_id=@p0 AND slot=@p1 AND template=@p2 AND special=@p3
                    """,owner,row.Slot,row.Template,row.Core.AsSpan(128,16).ToArray());
                if(sql.Value("SELECT changes()") is not 1L)throw new InvalidDataException("Compass metadata changed");
            }
            sql.Execute("DELETE FROM native_weiyang_instance WHERE character_id=@p0 AND list=@p1 AND slot=@p2 AND identity=@p3",
                owner,row.List,row.Slot,row.Identity);
            if(sql.Value("SELECT changes()") is not 1L)throw new InvalidDataException("Weiyang source missing");
        }
        foreach(var row in change.Put)
        {
            if(!row.Valid||!live.TryAdd((row.List,row.Slot),row))throw new InvalidDataException("Invalid or occupied Weiyang destination");
            sql.Execute("""
                INSERT INTO native_weiyang_instance(character_id,list,slot,template,core,identity,origin,locked,expires,trade_consumed)
                VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9)
                """,owner,row.List,row.Slot,row.Template,row.Core.ToArray(),row.Identity,row.Origin,row.Locked?1:0,row.Expires,row.TradeConsumed?1:0);
            if(row.List==48)
                sql.Execute("""
                    INSERT INTO native_weiyang_compass(character_id,slot,template,special,origin,created_utc)
                    VALUES(@p0,@p1,@p2,@p3,@p4,@p5)
                    """,owner,row.Slot,row.Template,row.Core.AsSpan(128,16).ToArray(),row.Origin,DateTimeOffset.UtcNow.ToString("O"));
        }
        var stored=WeiyangRows(sql,owner);
        if(stored.Length!=live.Count||stored.Any(x=>!live.TryGetValue((x.List,x.Slot),out var expected)||!x.Same(expected)))
            throw new InvalidDataException("Weiyang instances did not round-trip");
    }
}
