using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore : ILocalEmpireStore
{
    private const string EmpireDomain="s9a1_empire_arena_v1";
    private static LocalEmpireTicket? EmpireTicket(Db sql,long uid)=>AdventureDoc(sql,uid,EmpireDomain) is {} doc
        ?JsonSerializer.Deserialize<LocalEmpireTicket>(doc):null;

    public async Task<LocalEmpireTicket?> ReadEmpireAsync(LocalAccountSnapshot owner,CancellationToken token)
    {
        try
        {
            using var db=await OpenAssetsDatabase(token);
            using var tx=db.BeginTransaction(deferred:true);
            FenceAssets(await ReadLocalSnapshot(db,tx,token),owner);
            var sql=new Db(db,tx);
            return EmpireTicket(sql,AdventureUid(sql,owner.Account));
        }
        catch(SqliteException e){throw new LocalEntryPersistenceException("EmpireTicket",e);}
    }

    public ValueTask<IPreparedLocalAssetsWrite> SaveEmpireAsync(LocalAccountSnapshot owner,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,LocalEmpireTicket? old,LocalEmpireTicket ticket,CancellationToken token)
        =>PrepareGameplayChangeCore(owner,before,owner.Selected!,next,null,token,onWrite:sql=>
        {
            // 在金币/背包写事务中再次比较全账号进度，切角色、同时请求和跨日都不能重复收付。
            long uid=AdventureUid(sql,owner.Account);
            if(EmpireTicket(sql,uid)!=old||ticket.Day!=LocalEmpireArenaRules.Day(DateTimeOffset.UtcNow))
                throw new InvalidDataException("帝国竞技场当日进度已变更");
            sql.Execute("""
                INSERT INTO native_account_doc(account_id,domain,payload,updated_utc) VALUES(@p0,@p1,@p2,@p3)
                ON CONFLICT(account_id,domain) DO UPDATE SET payload=excluded.payload,updated_utc=excluded.updated_utc
                """,uid,EmpireDomain,JsonSerializer.Serialize(ticket),DateTimeOffset.UtcNow.ToString("O"));
        });
}
