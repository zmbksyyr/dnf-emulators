using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    public async Task<ImmutableDictionary<uint,uint>?> ReadEpicPiecesAsync(LocalAccountSnapshot account,CancellationToken token)
    {
        if(_playersRoot is null)return null;
        try
        {
            using var db=await OpenLocal(token);
            using var tx=db.BeginTransaction(deferred:true);
            FenceAssets(await ReadLocalSnapshot(db,tx,token),account);
            var sql=new Db(db,tx);
            return sql.Read("SELECT template,amount FROM native_epic_piece WHERE account_id=@p0",
                r=>(Id:checked((uint)r.GetInt64(0)),Count:checked((uint)r.GetInt64(1))),AdventureUid(sql,account.Account))
                .ToImmutableDictionary(p=>p.Id,p=>p.Count);
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("EpicPiecesRead",ex);}
    }

    // The native wallet and the material debits / equipment grant use the very same write transaction.
    private static void UpdateEpicPieces(SqliteConnection db,SqliteTransaction tx,LocalAccountSnapshot account,
        LocalEquipmentDisassemblyPlan? breakdown,LocalEpicPieceRecipe? recipe)
        =>UpdateEpicPieces(db,tx,account,breakdown?.EpicPieces,recipe);
    private static void UpdateEpicPieces(SqliteConnection db,SqliteTransaction tx,LocalAccountSnapshot account,
        IReadOnlyDictionary<uint,uint>? gained,LocalEpicPieceRecipe? recipe)
    {
        if(recipe is null&&gained is not {Count:>0})return;
        if(db is not NativeStorageSql.PlayersConnection)throw new InvalidDataException("Epic fragments require native account storage");
        var sql=new Db(db,tx);
        long uid=AdventureUid(sql,account.Account);
        void Apply(uint id,long delta)
        {
            const string lookup="SELECT amount FROM native_epic_piece WHERE account_id=@p0 AND template=@p1";
            long count=(long?)sql.Value(lookup,uid,(long)id)??0;
            long next=checked(count+delta);
            if(next is <0 or >int.MaxValue)throw new InvalidDataException("Not enough epic fragments or wallet would overflow");
            if(next==0)sql.Execute("DELETE FROM native_epic_piece WHERE account_id=@p0 AND template=@p1",uid,(long)id);
            else sql.Execute("""
                INSERT INTO native_epic_piece(account_id,template,amount) VALUES(@p0,@p1,@p2)
                ON CONFLICT(account_id,template) DO UPDATE SET amount=excluded.amount
                """,uid,(long)id,next);
            if(((long?)sql.Value(lookup,uid,(long)id)??0)!=next)throw new InvalidDataException("Epic fragment balance did not persist");
        }
        if(recipe is not null)Apply(recipe.Piece,-(long)recipe.Count);
        if(gained is not null)foreach(var (piece,count) in gained)Apply(piece,count);
    }
}
