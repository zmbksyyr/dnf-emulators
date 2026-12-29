using System;
using System.IO;
using System.Security.Cryptography;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed record ExpertShopStateCn115(long Account, long Character, ExpertJobCn115 Job, byte Level, uint Charge,
    ushort X, ushort Y, ushort NativeValue, int Durability, bool Open, long UpdatedAt);
public sealed record ExpertShopResultCn115(bool Success, bool Replayed = false, bool Recorded = false);

/// <summary>Player-service lifecycle only. Does not debit gold, grant machines, sell recipes, or synthesize town entities.</summary>
public sealed class Cn115ExpertShopStore(SqliteConnectionFactory factory, PvfExpertJobCatalog rules)
{
    private readonly object gate = new();
    private bool migrated;
    public void EnsureSchema()
    {
        lock (gate)
        {
            if (migrated) return;
            new Cn115ExpertStoreStore(factory).EnsureSchema();
            EnsureShopTables(factory);
            migrated=true;
        }
    }

    internal static void EnsureShopTables(SqliteConnectionFactory factory)
    {
        using var db=factory.Open();using var cmd=db.CreateCommand();
        cmd.CommandText="""
            CREATE TABLE IF NOT EXISTS cn115_expert_shop(
                character_id INTEGER PRIMARY KEY, account_id INTEGER NOT NULL, owner_token TEXT NOT NULL,
                job INTEGER NOT NULL, level INTEGER NOT NULL, charge INTEGER NOT NULL,
                x INTEGER NOT NULL,y INTEGER NOT NULL,native_value INTEGER NOT NULL,
                is_open INTEGER NOT NULL CHECK(is_open IN(0,1)),updated_at INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS cn115_expert_shop_receipt(
                account_id INTEGER NOT NULL,operation_key TEXT NOT NULL,character_id INTEGER NOT NULL,
                request_hash BLOB NOT NULL,success INTEGER NOT NULL,updated_at INTEGER NOT NULL,
                PRIMARY KEY(account_id,operation_key));
            CREATE TABLE IF NOT EXISTS cn115_expert_shop_owner(
                character_id INTEGER PRIMARY KEY,account_id INTEGER NOT NULL,owner_token TEXT NOT NULL);
            """;
        cmd.ExecuteNonQuery();
    }

    /// <summary>Authenticated selection takes ownership and closes an old session, including a crashed process.
    /// This is a private session binding, never a character-to-town-entity mapping.</summary>
    public void BindSelection(long account,long character,string ownerToken,long now)
    {
        if(account<=0||character<=0||string.IsNullOrWhiteSpace(ownerToken)||ownerToken.Length>128||now<0)
            throw new ArgumentException("Invalid expert shop selection identity");
        EnsureSchema();using var db=factory.Open();using var tx=db.BeginTransaction(deferred:false);using var cmd=db.CreateCommand();
        cmd.Transaction=tx;cmd.Parameters.AddWithValue("$a",account);cmd.Parameters.AddWithValue("$c",character);
        cmd.Parameters.AddWithValue("$token",ownerToken);cmd.Parameters.AddWithValue("$now",now);
        cmd.CommandText="SELECT count(*) FROM character WHERE account_id=$a AND character_id=$c";
        if(Convert.ToInt64(cmd.ExecuteScalar())!=1)throw new InvalidDataException("Expert shop character ownership mismatch");
        cmd.CommandText="INSERT INTO cn115_expert_shop_owner(character_id,account_id,owner_token) VALUES($c,$a,$token) ON CONFLICT(character_id) DO UPDATE SET account_id=excluded.account_id,owner_token=excluded.owner_token";
        cmd.ExecuteNonQuery();
        cmd.CommandText="UPDATE cn115_expert_shop SET is_open=0,owner_token=$token,updated_at=$now WHERE character_id=$c AND account_id=$a AND owner_token<>$token";
        cmd.ExecuteNonQuery();tx.Commit();
    }

    public ExpertShopResultCn115 Change(long account,long character,string ownerToken,string operationKey,
        Cn115ExpertShopWire.OpenRequest? request,long now,Action? ensureCurrentSelection=null)
    {
        if(account<=0||character<=0||string.IsNullOrWhiteSpace(ownerToken)||ownerToken.Length>128
            ||string.IsNullOrWhiteSpace(operationKey)||operationKey.Length>128||now<0)return new(false);
        EnsureSchema();using var db=factory.Open();using var tx=db.BeginTransaction(deferred:false);using var cmd=db.CreateCommand();
        ensureCurrentSelection?.Invoke();
        cmd.Transaction=tx;cmd.Parameters.AddWithValue("$a",account);cmd.Parameters.AddWithValue("$c",character);
        cmd.Parameters.AddWithValue("$token",ownerToken);cmd.Parameters.AddWithValue("$k",operationKey);cmd.Parameters.AddWithValue("$now",now);
        cmd.CommandText="SELECT count(*) FROM cn115_expert_shop_owner WHERE account_id=$a AND character_id=$c AND owner_token=$token";
        if(Convert.ToInt64(cmd.ExecuteScalar())!=1)return new(false);
        ExpertJobCn115 job=default;byte level=0;int durability=0;
        PvfExpertJobCatalog.Definition? definition=null;
        if(request!=null)
        {
            cmd.CommandText="SELECT e.job,m.level,m.durability FROM character c JOIN character_expert_job e USING(character_id) LEFT JOIN cn115_expert_machine m ON m.character_id=e.character_id AND m.job=e.job WHERE c.account_id=$a AND c.character_id=$c";
            using(var r=cmd.ExecuteReader())
            {
                if(!r.Read()||r.IsDBNull(2))return new(false);job=(ExpertJobCn115)r.GetInt32(0);
                int persistedLevel=r.GetInt32(1);if(persistedLevel is <1 or >255)return new(false);level=(byte)persistedLevel;durability=r.GetInt32(2);
            }
            definition=rules.Find(job);var row=definition?.RepairAt(level);
            if(!Cn115ExpertStores.HasMachine(job)||row==null||durability<=0||durability>row.Maximum
                ||request.Job!=job||request.Level!=level||definition==null||request.Charge>definition.StoreChargeLimit)return new(false);
        }
        byte[] identity=request==null?new byte[]{0}:Cn115ExpertShopWire.Identity(request);byte[] hash=SHA256.HashData(identity);
        cmd.CommandText="SELECT character_id,request_hash,success FROM cn115_expert_shop_receipt WHERE account_id=$a AND operation_key=$k";
        bool replay=false;
        using(var r=cmd.ExecuteReader())if(r.Read())
        {
            if(r.GetInt64(0)!=character||!hash.AsSpan().SequenceEqual((byte[])r[1])||r.GetInt32(2)==0)return new(false);
            replay=true;
        }
        if(replay)
        {
            // A historical OPEN receipt must not tell the native UI to open after a later CLOSE.
            cmd.CommandText="SELECT job,level,charge,x,y,native_value,is_open FROM cn115_expert_shop WHERE account_id=$a AND character_id=$c AND owner_token=$token";
            using var r=cmd.ExecuteReader();bool found=r.Read();
            bool current=request==null?(!found||r.GetInt32(6)==0):found&&r.GetInt32(6)!=0
                &&r.GetInt32(0)==(int)request.Job&&r.GetInt32(1)==request.Level&&r.GetInt64(2)==request.Charge
                &&r.GetInt32(3)==request.X&&r.GetInt32(4)==request.Y&&r.GetInt32(5)==request.NativeValue;
            return new(current,true,true);
        }
        bool success;
        if(request!=null)
        {
            cmd.CommandText="SELECT owner_token,job,level,charge,x,y,native_value,is_open FROM cn115_expert_shop WHERE character_id=$c";
            using(var r=cmd.ExecuteReader())
            {
                if(r.Read()&&r.GetInt32(7)!=0)
                {
                    bool same=r.GetString(0)==ownerToken&&r.GetInt32(1)==(int)job&&r.GetInt32(2)==level
                        &&r.GetInt64(3)==request.Charge&&r.GetInt32(4)==request.X&&r.GetInt32(5)==request.Y&&r.GetInt32(6)==request.NativeValue;
                    if(!same)return new(false);
                }
            }
            cmd.Parameters.AddWithValue("$j",(int)job);cmd.Parameters.AddWithValue("$l",level);cmd.Parameters.AddWithValue("$p",(long)request.Charge);
            cmd.Parameters.AddWithValue("$x",request.X);cmd.Parameters.AddWithValue("$y",request.Y);cmd.Parameters.AddWithValue("$v",request.NativeValue);
            cmd.CommandText="INSERT INTO cn115_expert_shop(character_id,account_id,owner_token,job,level,charge,x,y,native_value,is_open,updated_at) VALUES($c,$a,$token,$j,$l,$p,$x,$y,$v,1,$now) ON CONFLICT(character_id) DO UPDATE SET account_id=excluded.account_id,owner_token=excluded.owner_token,job=excluded.job,level=excluded.level,charge=excluded.charge,x=excluded.x,y=excluded.y,native_value=excluded.native_value,is_open=1,updated_at=excluded.updated_at";
            success=cmd.ExecuteNonQuery()==1;
        }
        else
        {
            cmd.CommandText="SELECT owner_token,is_open FROM cn115_expert_shop WHERE account_id=$a AND character_id=$c";
            using(var r=cmd.ExecuteReader())if(r.Read()&&r.GetInt32(1)!=0&&r.GetString(0)!=ownerToken)return new(false);
            cmd.CommandText="UPDATE cn115_expert_shop SET is_open=0,updated_at=$now WHERE account_id=$a AND character_id=$c AND owner_token=$token";
            cmd.ExecuteNonQuery();success=true;
        }
        cmd.Parameters.AddWithValue("$hash",hash);cmd.Parameters.AddWithValue("$ok",success?1:0);
        cmd.CommandText="INSERT INTO cn115_expert_shop_receipt(account_id,operation_key,character_id,request_hash,success,updated_at) VALUES($a,$k,$c,$hash,$ok,$now)";
        cmd.ExecuteNonQuery();ensureCurrentSelection?.Invoke();tx.Commit();return new(success,false,true);
    }

    public ExpertShopStateCn115? Snapshot(long account,long character,string ownerToken)
    {
        if(account<=0||character<=0||string.IsNullOrWhiteSpace(ownerToken))return null;EnsureSchema();
        using var db=factory.Open();using var cmd=db.CreateCommand();cmd.Parameters.AddWithValue("$a",account);cmd.Parameters.AddWithValue("$c",character);cmd.Parameters.AddWithValue("$token",ownerToken);
        cmd.CommandText="SELECT s.job,s.level,s.charge,s.x,s.y,s.native_value,m.durability,s.is_open,s.updated_at FROM cn115_expert_shop s JOIN character c USING(character_id) JOIN character_expert_job e USING(character_id) JOIN cn115_expert_shop_owner o ON o.character_id=s.character_id AND o.account_id=s.account_id AND o.owner_token=s.owner_token JOIN cn115_expert_machine m ON m.character_id=s.character_id AND m.job=s.job WHERE c.account_id=$a AND s.account_id=$a AND s.character_id=$c AND s.owner_token=$token AND e.job=s.job AND m.level=s.level";
        using var r=cmd.ExecuteReader();if(!r.Read())return null;
        return new(account,character,(ExpertJobCn115)r.GetInt32(0),checked((byte)r.GetInt32(1)),checked((uint)r.GetInt64(2)),
            checked((ushort)r.GetInt32(3)),checked((ushort)r.GetInt32(4)),checked((ushort)r.GetInt32(5)),r.GetInt32(6),r.GetInt32(7)!=0,r.GetInt64(8));
    }

    public bool OwnsSelection(long account,long character,string ownerToken)
    {
        if(account<=0||character<=0||string.IsNullOrWhiteSpace(ownerToken))return false;
        EnsureSchema();using var db=factory.Open();using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT count(*) FROM cn115_expert_shop_owner WHERE account_id=$a AND character_id=$c AND owner_token=$token";
        cmd.Parameters.AddWithValue("$a",account);cmd.Parameters.AddWithValue("$c",character);cmd.Parameters.AddWithValue("$token",ownerToken);
        return Convert.ToInt64(cmd.ExecuteScalar())==1;
    }

    public ExpertShopStateCn115? Available(long account,long character,string ownerToken)
    {
        var state=Snapshot(account,character,ownerToken);if(state is not {Open:true,Level:>0,Durability:>0})return null;
        var definition=rules.Find(state.Job);var row=definition?.RepairAt(state.Level);
        return row!=null&&state.Durability<=row.Maximum&&definition!=null&&state.Charge<=definition.StoreChargeLimit?state:null;
    }

    public void CloseOwner(string token,long now)
    {
        if (string.IsNullOrWhiteSpace(token)) return;
        EnsureSchema();
        using var db = factory.Open();
        using var tx = db.BeginTransaction(deferred: false);
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.Parameters.AddWithValue("$token", token);
        cmd.Parameters.AddWithValue("$now", now);
        // Selection teardown differs from a normal shop close: release the binding
        // even for a closed or never-opened shop, without touching a later selection.
        cmd.CommandText = "UPDATE cn115_expert_shop SET is_open=0,updated_at=$now WHERE owner_token=$token AND is_open=1";
        cmd.ExecuteNonQuery();
        cmd.CommandText = "DELETE FROM cn115_expert_shop_owner WHERE owner_token=$token";
        cmd.ExecuteNonQuery();
        tx.Commit();
    }
}
