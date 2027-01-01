using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore:ILocalGuildDonationStore
{
    public async ValueTask<IReadOnlyList<LocalGuildDonationTotal>> ReadGuildDonationsAsync(CancellationToken token)
    {
        using var db=await OpenLocal(token,readOnly:true);
        using var tx=db.BeginTransaction(deferred:true);
        var sql=new Db(db,tx);
        if(sql.Value("SELECT 1 FROM sqlite_master WHERE type='table' AND name='s9a1_guild_donations'") is null)return [];
        return sql.Read("SELECT guild,created,total FROM s9a1_guild_donations",
            r=>new LocalGuildDonationTotal(checked((uint)r.GetInt64(0)),r.GetInt64(1),r.GetInt64(2))).ToArray();
    }

    // 个人扣款和公会累计额共用背包事务。旧快照不能覆盖已经提交的捐款。
    public ValueTask<IPreparedLocalAssetsWrite> PrepareGuildDonationAsync(LocalAccountSnapshot owner,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,LocalGuildDonationTotal previous,uint amount,CancellationToken token)
        =>PrepareGameplayChangeCore(owner,before,owner.Selected!,next,null,token,onWrite:sql=>
        {
            sql.Execute("""
                CREATE TABLE IF NOT EXISTS s9a1_guild_donations(
                    guild INTEGER NOT NULL,created INTEGER NOT NULL,total INTEGER NOT NULL,PRIMARY KEY(guild,created))
                """);
            sql.Execute("INSERT OR IGNORE INTO s9a1_guild_donations VALUES(@p0,@p1,0)",(long)previous.Guild,previous.Created);
            sql.Execute("UPDATE s9a1_guild_donations SET total=@p0 WHERE guild=@p1 AND created=@p2 AND total=@p3",
                checked(previous.Total+amount),(long)previous.Guild,previous.Created,previous.Total);
            if(sql.Value("SELECT changes()") is not 1L)throw new InvalidDataException("Guild donations changed");
        });
}
