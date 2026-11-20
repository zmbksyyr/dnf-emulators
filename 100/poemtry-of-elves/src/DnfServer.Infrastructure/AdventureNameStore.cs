using Microsoft.Data.Sqlite;
namespace DnfServer.Infrastructure;
public sealed partial class AccountStore
{
    private SqliteConnection OpenAdventureNames()
    {
        var db=new SqliteConnection(_connectionString);db.Open();
        using var cmd=db.CreateCommand();cmd.CommandText="CREATE TABLE IF NOT EXISTS adventure_names(account_id INTEGER PRIMARY KEY REFERENCES accounts(account_id), name TEXT NOT NULL COLLATE NOCASE UNIQUE)";cmd.ExecuteNonQuery();return db;
    }
    public string? GetAdventureName(int accountId)
    {
        using var db=OpenAdventureNames();using var cmd=db.CreateCommand();cmd.CommandText="SELECT name FROM adventure_names WHERE account_id=$id";cmd.Parameters.AddWithValue("$id",accountId);return cmd.ExecuteScalar() as string;
    }
    // 0 success; 20 duplicate or account already named. Existing names are never overwritten.
    public ushort CheckAdventureName(int accountId,string name,bool commit)
    {
        using var db=OpenAdventureNames();using var tx=db.BeginTransaction();using var cmd=db.CreateCommand();cmd.Transaction=tx;
        cmd.CommandText="SELECT account_id,name FROM adventure_names WHERE account_id=$id OR name=$name COLLATE NOCASE";cmd.Parameters.AddWithValue("$id",accountId);cmd.Parameters.AddWithValue("$name",name);
        using(var rows=cmd.ExecuteReader())while(rows.Read())if(rows.GetInt32(0)!=accountId || rows.GetString(1)!=name)return 20;
        if(commit){cmd.CommandText="INSERT INTO adventure_names(account_id,name) VALUES($id,$name) ON CONFLICT(account_id) DO NOTHING";try{cmd.ExecuteNonQuery();}catch(SqliteException ex)when(ex.SqliteErrorCode==19){return 20;}}
        tx.Commit();return 0;
    }
}
