using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore:ILocalMiningStore
{
    private const string MiningDomain="s9a1_aiolite_mining";

    private static LocalMiningState ReadMining(Db sql,long uid)
    {
        string? raw=AdventureDoc(sql,uid,MiningDomain);
        if(raw is null)return new();
        try
        {
            return JsonSerializer.Deserialize<LocalMiningState>(raw)
                ??throw new InvalidDataException("Missing mining state");
        }
        catch(JsonException ex){throw new InvalidDataException("Invalid mining state",ex);}
    }

    public async Task<LocalMiningState> ReadMiningAsync(LocalAccountSnapshot account,CancellationToken token)
    {
        if(_playersRoot==null)return new();
        try
        {
            using var db=await OpenAssetsDatabase(token);
            using var tx=db.BeginTransaction(deferred:true);
            var current=await ReadLocalSnapshot(db,tx,token);
            FenceAssets(current,account);
            var sql=new Db(db,tx);
            var state=ReadMining(sql,AdventureUid(sql,current.Account));
            if(state.Version==0)
            {
                state.Settle(DateTimeOffset.UtcNow);
                SaveMining(db,tx,current,state);
            }
            token.ThrowIfCancellationRequested();
            tx.CommitWrite();
            return state;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("MiningQuery",ex);}
    }

    public ValueTask<IPreparedLocalAssetsWrite> PrepareMiningAsync(LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalAssetsSnapshot after,LocalMiningState state,CancellationToken token)
    {
        if(_playersRoot==null)throw new InvalidDataException("Mining requires a players database");
        return PrepareGameplayChangeCore(account,before,account.Selected!,after,null,token,mining:state);
    }

    private static void SaveMining(SqliteConnection db,SqliteTransaction tx,LocalAccountSnapshot current,LocalMiningState state)
    {
        var sql=new Db(db,tx);
        long uid=AdventureUid(sql,current.Account);
        if(ReadMining(sql,uid).Version!=state.Version)throw new LocalEntryLeaseException();
        state.Version=checked(state.Version+1);
        string payload=JsonSerializer.Serialize(state);
        sql.Execute("""
            INSERT INTO native_account_doc(account_id,domain,payload,updated_utc)
            VALUES(@p0,@p1,@p2,@p3)
            ON CONFLICT(account_id,domain) DO UPDATE SET payload=excluded.payload,updated_utc=excluded.updated_utc
            """,uid,MiningDomain,payload,DateTimeOffset.UtcNow.ToString("O"));
        if(AdventureDoc(sql,uid,MiningDomain)!=payload)throw new InvalidDataException("Mining write was not retained");
    }
}
