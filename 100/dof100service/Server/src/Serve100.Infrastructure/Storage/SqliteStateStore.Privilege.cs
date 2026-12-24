using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    // 放在账号文档里，不改 s9a1_local_account_premium 的类型约束，也就不需要数据库迁移。
    private const string PrivilegeDomain="s9a1_privilege_service";
    public ValueTask<IPreparedLocalAssetsWrite> PreparePrivilegeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalPrivilegePlan plan,ILocalItemTemplates templates,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,expected.Selected!,plan.Assets,null,token,privilege:plan,privilegeTemplates:templates);
    private static async Task<LocalPrivilegeState> ReadPrivilege(SqliteConnection db,SqliteTransaction transaction,CancellationToken token)
    {
        if(db is not NativeStorageSql.PlayersConnection)return LocalPrivilegeState.Empty;
        using var query=db.StoreCommand();query.Transaction=transaction;
        query.CommandText="SELECT payload FROM native_account_doc WHERE domain=$domain AND account_id=(SELECT native_id FROM s9a1_accounts WHERE local_key=$account)";
        BindAccount(query);query.Parameters.AddWithValue("$domain",PrivilegeDomain);
        try
        {
            return await query.ExecuteScalarAsync(token) is string json?JsonSerializer.Deserialize<LocalPrivilegeState>(json)
                ??throw new InvalidDataException("Saved privilege service is absent"):LocalPrivilegeState.Empty;
        }
        catch(JsonException ex){throw new InvalidDataException("Malformed privilege service",ex);}
    }
    private static async Task SavePrivilege(SqliteConnection db,SqliteTransaction transaction,LocalPrivilegeState before,LocalPrivilegeState next,CancellationToken token)
    {
        if(before==next)return;
        LocalPrivilegeRules.Validate(next);
        if(db is not NativeStorageSql.PlayersConnection)throw new InvalidDataException("Privilege service requires the players database");
        if(await ReadPrivilege(db,transaction,token)!=before)throw new LocalEntryLeaseException();
        using var command=db.StoreCommand();command.Transaction=transaction;
        command.CommandText="""
            INSERT INTO native_account_doc(account_id,domain,payload,updated_utc)
            SELECT native_id,$domain,$payload,$at FROM s9a1_accounts WHERE local_key=$account
            ON CONFLICT(account_id,domain) DO UPDATE SET payload=excluded.payload,updated_utc=excluded.updated_utc
            """;
        BindAccount(command);command.Parameters.AddWithValue("$domain",PrivilegeDomain);
        command.Parameters.AddWithValue("$payload",JsonSerializer.Serialize(next));
        command.Parameters.AddWithValue("$at",DateTimeOffset.UtcNow.ToString("O"));
        if(await command.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
    }
}
