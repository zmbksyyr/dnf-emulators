using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>Startup-only co-location. Only main is written. The legacy database is
/// read in one snapshot under a Windows deny-write file handle, preserved through
/// the target commit; its contents are imported with the
/// migration marker and guild DDL in ONE main transaction before handlers exist.</summary>
public static class Cn115GuildStorage
{
    private sealed record Table(string Name, string[] Columns, object[][] Rows);
    private sealed record Snapshot(Table[] Tables, object[][] Stamps, object[][] Sequences, object[][] Definition, string Digest);
    private const string AuxiliaryDdl = """
CREATE TABLE IF NOT EXISTS guild_storage_import(
 source_path TEXT PRIMARY KEY COLLATE NOCASE,
 fingerprint TEXT NOT NULL CHECK(length(fingerprint)=64), imported_at TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS guild_create_receipt(
 request_id TEXT PRIMARY KEY CHECK(length(request_id)=32),
 fingerprint BLOB NOT NULL CHECK(typeof(fingerprint)='blob' AND length(fingerprint)=32),
 creator_realm INTEGER NOT NULL CHECK(creator_realm BETWEEN 1 AND 249),
 creator_account INTEGER NOT NULL CHECK(creator_account>0),
 creator_character INTEGER NOT NULL CHECK(creator_character>0),
 guild_id INTEGER NOT NULL CHECK(guild_id BETWEEN 1 AND 2147483647),
 cost INTEGER NOT NULL CHECK(cost BETWEEN 1 AND 4294967295),
 committed_at TEXT NOT NULL);
""";
    private static string Q(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";
    // Preserve every quoted token exactly: case, whitespace, semicolons and escapes.
    private static List<string> SqlTokens(string sql)
    {
        var tokens=new List<string>();int i=0;
        while(i<sql.Length) {
            char ch=sql[i];if(char.IsWhiteSpace(ch)){i++;continue;}
            if(ch=='-'&&i+1<sql.Length&&sql[i+1]=='-'){i+=2;while(i<sql.Length&&sql[i]!='\n')i++;continue;}
            if(ch=='/'&&i+1<sql.Length&&sql[i+1]=='*'){int end=sql.IndexOf("*/",i+2,StringComparison.Ordinal);if(end<0)throw new InvalidDataException("Unterminated SQL comment");i=end+2;continue;}
            int start=i;
            if(ch is '\'' or '"' or '[' || ch==(char)96) {
                char close=ch=='['?']':ch;i++;bool done=false;
                while(i<sql.Length){if(sql[i++]!=close)continue;if(close!=']'&&i<sql.Length&&sql[i]==close){i++;continue;}done=true;break;}
                if(!done)throw new InvalidDataException("Unterminated quoted SQL token");
                tokens.Add(sql[start..i]);continue;
            }
            if(char.IsLetterOrDigit(ch)||ch=='_'){i++;while(i<sql.Length&&(char.IsLetterOrDigit(sql[i])||sql[i]=='_'))i++;tokens.Add(sql[start..i].ToUpperInvariant());continue;}
            tokens.Add(ch.ToString());i++;
        }
        if(tokens.Count>0&&tokens[^1]==";")tokens.RemoveAt(tokens.Count-1);
        return tokens;
    }
    private static object[][] Rows(SqliteConnection c, SqliteTransaction tx, string sql)
    {
        using var q=c.CreateCommand(); q.Transaction=tx; q.CommandText=sql;
        using var r=q.ExecuteReader(); var rows=new List<object[]>();
        while(r.Read()) { var row=new object[r.FieldCount]; r.GetValues(row); rows.Add(row); }
        return rows.ToArray();
    }
    private static string[] Columns(SqliteConnection c,SqliteTransaction tx,string name) =>
        Rows(c,tx,"PRAGMA table_info("+Q(name)+");").Select(x=>(string)x[1]).ToArray();
    private static void HashValue(BinaryWriter w,object v)
    {
        switch(v) {
            case DBNull: w.Write((byte)0); break;
            case long n: w.Write((byte)1); w.Write(n); break;
            case string s: w.Write((byte)2); w.Write(s); break;
            case byte[] b: w.Write((byte)3);w.Write(b.Length);w.Write(b); break;
            case double d:w.Write((byte)4);w.Write(d); break;
            default:throw new InvalidDataException("Unsupported SQLite value: "+v.GetType());
        }
    }
    private static Snapshot ReadLegacy(string path)
    {
        var b=new SqliteConnectionStringBuilder {DataSource=path,Mode=SqliteOpenMode.ReadOnly,Cache=SqliteCacheMode.Private,Pooling=false};
        using var c=new SqliteConnection(b.ToString()); c.Open();
        using(var p=c.CreateCommand()){p.CommandText="PRAGMA query_only=ON; PRAGMA busy_timeout=5000;";p.ExecuteNonQuery();}
        using var tx=c.BeginTransaction(deferred:true);
        if((string)Rows(c,tx,"PRAGMA integrity_check;")[0][0]!="ok" || Rows(c,tx,"PRAGMA foreign_key_check;").Length!=0)
            throw new InvalidDataException("Legacy guild integrity failed");
        // Training, personal honor and sites are main-server state added after legacy v1/v6 import.
        // Keep the exact historical import table set and its fingerprint unchanged.
        var known=Cn115GuildSchema.Tables.Where(name=>name is not ("character_guild_training" or "character_guild_training_loadout" or "character_guild_honor" or "guild_base_site" or "guild_dale_supply")).ToHashSet(StringComparer.Ordinal);
        var receiptTables=new HashSet<string>(StringComparer.Ordinal){"guild_settings_receipt","guild_hall_receipt","guild_notice_receipt"};
        var names=Rows(c,tx,"SELECT name FROM sqlite_master WHERE type='table' ORDER BY name;").Select(r=>(string)r[0]).ToArray();
        if(!known.Except(receiptTables).All(names.Contains) || names.Any(n=>n!="sqlite_sequence"&&n!="origin_migration"&&!known.Contains(n)))
            throw new InvalidDataException("Unsupported legacy guild tables; do not discard extra data");
        var stamps=Rows(c,tx,"SELECT module,version,applied_at FROM origin_migration ORDER BY module,version;");
        long version=stamps.Length==0?0:stamps.Max(r=>Convert.ToInt64(r[1]));
        if(stamps.Any(r=>(string)r[0]!=Cn115GuildSchema.ModuleName || Convert.ToInt64(r[1])<1 || Convert.ToInt64(r[1])>Cn115GuildSchema.ModuleVersion)
            || version is not (1 or 6)
            || (version==1 && receiptTables.Any(names.Contains))
            || (version==6 && !known.All(names.Contains)))
            throw new InvalidDataException("Unsupported legacy guild lineage");
        var expectedObjects=new HashSet<string>(StringComparer.Ordinal){"guild_member_by_guild","guild_single_master","guild_master_departed","guild_last_member_departed"};
        var objects=Rows(c,tx,"SELECT type,name,sql FROM sqlite_master WHERE type IN ('trigger','index') AND sql IS NOT NULL ORDER BY type,name;");
        if(objects.Any(x=>!expectedObjects.Contains((string)x[1])))throw new InvalidDataException("Unknown legacy index/trigger");
        var tables=known.Where(names.Contains).OrderBy(n=>n,StringComparer.Ordinal).Select(n=> {
            var cols=Columns(c,tx,n);
            return new Table(n,cols,Rows(c,tx,"SELECT "+string.Join(',',cols.Select(Q))+" FROM "+Q(n)+" ORDER BY "+string.Join(',',cols.Select(Q))+";"));
        }).ToArray();
        var definitions=Rows(c,tx,"SELECT type,name,sql FROM sqlite_master WHERE sql IS NOT NULL AND name<>'sqlite_sequence' ORDER BY type,name;");
        var seq=Rows(c,tx,"SELECT name,seq FROM sqlite_sequence ORDER BY name;");
        if(seq.Any(x=>!known.Contains((string)x[0])))throw new InvalidDataException("Unknown legacy sequence");
        using var ms=new MemoryStream(); using(var w=new BinaryWriter(ms,Encoding.UTF8,true)) {
            foreach(var t in tables){w.Write(t.Name);w.Write(t.Columns.Length);foreach(var col in t.Columns)w.Write(col);w.Write(t.Rows.Length);foreach(var row in t.Rows)foreach(var v in row)HashValue(w,v);}
            foreach(var set in new[]{stamps,seq,definitions}){w.Write(set.Length);foreach(var row in set)foreach(var v in row)HashValue(w,v);}
        }
        tx.Commit();
        return new(tables,stamps,seq,definitions,Convert.ToHexString(SHA256.HashData(ms.ToArray())).ToLowerInvariant());
    }
    /// <summary>Call once before publishing any guild service. The main factory must
    /// already have undergone the normal bootstrap migration. No ATTACH writes.</summary>
    public static Cn115GuildSchema Prepare(SqliteConnectionFactory main,string legacyPath,Action<string>? boundary=null)
    {
        ArgumentNullException.ThrowIfNull(main);
        string target=Path.GetFullPath(main.DatabasePath),source=Path.GetFullPath(legacyPath);
        bool same=string.Equals(target,source,StringComparison.OrdinalIgnoreCase);
        // Startup is fail-closed if an old read/write SQLite handle is still open.
        // Hold this Windows share-mode fence through the main transaction, not
        // merely until ReadLegacy returns. No writable source handle is opened.
        using var sourceFence=!same&&File.Exists(source)
            ? new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read) : null;
        Snapshot? snapshot=sourceFence is not null?ReadLegacy(source):null;
        boundary?.Invoke("import-snapshot");
        var schema=new Cn115GuildSchema(target);
        schema.EnsureCreated(boundary,(c,tx)=> {
            using(var mainProbe=c.CreateCommand()) {mainProbe.Transaction=tx;mainProbe.CommandText="SELECT account_id,character_id FROM character LIMIT 0; SELECT gold FROM character_wallet LIMIT 0;";mainProbe.ExecuteNonQuery();}
            using(var q=c.CreateCommand()){q.Transaction=tx;q.CommandText=AuxiliaryDdl;q.ExecuteNonQuery();}
            if(snapshot is null)return;
            using(var marker=c.CreateCommand()) {
                marker.Transaction=tx;marker.CommandText="SELECT fingerprint FROM guild_storage_import WHERE source_path=$p;";marker.Parameters.AddWithValue("$p",source);
                object? prior=marker.ExecuteScalar();
                if(prior is string value){if(value!=snapshot.Digest)throw new InvalidDataException("Legacy guild source changed after import");return;}
            }
            foreach(string name in Cn115GuildSchema.Tables)
                if(Rows(c,tx,"SELECT 1 FROM "+Q(name)+" LIMIT 1;").Length!=0)throw new InvalidDataException("Refusing to merge competing guild state");
            if(Rows(c,tx,"SELECT 1 FROM guild_create_receipt LIMIT 1;").Length!=0)throw new InvalidDataException("Refusing to merge competing create receipts");
            foreach(var table in snapshot.Tables) {
                var targetCols=Columns(c,tx,table.Name);
                var optional=table.Name=="guild"?new[]{"join_mode","inclination_mask","promotion_text","web_promotion"}:Array.Empty<string>();
                if(table.Columns.Any(n=>!targetCols.Contains(n)) || targetCols.Except(table.Columns).Any(n=>!optional.Contains(n)))
                    throw new InvalidDataException("Unsupported legacy columns for "+table.Name);
            }
            // Accept stock v1 (the actual old baseline) and v6. All source SQL
            // objects must match their supported shape, not merely column names.
            foreach(var definition in snapshot.Definition) {
                using var compare=c.CreateCommand();compare.Transaction=tx;
                compare.CommandText="SELECT sql FROM sqlite_master WHERE type=$t AND name=$n;";
                compare.Parameters.AddWithValue("$t",definition[0]);compare.Parameters.AddWithValue("$n",definition[1]);
                if(compare.ExecuteScalar() is not string actual)throw new InvalidDataException("Missing target SQL object: "+definition[1]);
                var expected=SqlTokens(actual);var legacy=SqlTokens((string)definition[2]);
                if((string)definition[1]=="guild" && snapshot.Tables.Single(t=>t.Name=="guild").Columns.Length==5) {
                    int optional=expected.IndexOf("JOIN_MODE");
                    if(optional<1||expected[optional-1]!=",")throw new InvalidDataException("Target guild optional fields missing");
                    expected=expected.Take(optional-1).Append(")").ToList();
                }
                if(!expected.SequenceEqual(legacy,StringComparer.Ordinal))throw new InvalidDataException("Unsupported legacy SQL object: "+definition[1]);
            }
            // Dependencies precede children; no destructive delete, no OR IGNORE.
            foreach(string name in Cn115GuildSchema.Tables) {
                var table=snapshot.Tables.SingleOrDefault(t=>t.Name==name);
                if(table is null)continue;
                foreach(var row in table.Rows) {
                    using var q=c.CreateCommand();q.Transaction=tx;
                    q.CommandText="INSERT INTO "+Q(name)+"("+string.Join(',',table.Columns.Select(Q))+") VALUES("+string.Join(',',Enumerable.Range(0,row.Length).Select(i=>"$v"+i))+");";
                    for(int i=0;i<row.Length;i++)q.Parameters.AddWithValue("$v"+i,row[i]);
                    q.ExecuteNonQuery();
                }
                boundary?.Invoke("import-table-"+name);
            }
            foreach(var row in snapshot.Stamps) {
                using var q=c.CreateCommand();q.Transaction=tx;
                q.CommandText="INSERT INTO origin_migration(module,version,applied_at) VALUES($m,$v,$a) ON CONFLICT(module,version) DO UPDATE SET applied_at=excluded.applied_at;";
                q.Parameters.AddWithValue("$m",row[0]);q.Parameters.AddWithValue("$v",row[1]);q.Parameters.AddWithValue("$a",row[2]);q.ExecuteNonQuery();
            }
            foreach(var row in snapshot.Sequences) {
                using var q=c.CreateCommand();q.Transaction=tx;
                q.CommandText="DELETE FROM sqlite_sequence WHERE name=$n; INSERT INTO sqlite_sequence(name,seq) VALUES($n,$s);";
                q.Parameters.AddWithValue("$n",row[0]);q.Parameters.AddWithValue("$s",row[1]);q.ExecuteNonQuery();
            }
            foreach(var table in snapshot.Tables) {
                var actual=Rows(c,tx,"SELECT "+string.Join(',',table.Columns.Select(Q))+" FROM "+Q(table.Name)+" ORDER BY "+string.Join(',',table.Columns.Select(Q))+";");
                if(actual.Length!=table.Rows.Length)throw new InvalidDataException("Import count mismatch");
                for(int i=0;i<actual.Length;i++)for(int j=0;j<actual[i].Length;j++) {
                    var a=actual[i][j];var b=table.Rows[i][j];
                    if(a is byte[] ab && b is byte[] bb ? !ab.AsSpan().SequenceEqual(bb) : !Equals(a,b))throw new InvalidDataException("Import data mismatch");
                }
            }
            if(Rows(c,tx,"PRAGMA foreign_key_check;").Length!=0)throw new InvalidDataException("Imported guild foreign keys failed");
            using(var q=c.CreateCommand()) {
                q.Transaction=tx;q.CommandText="INSERT INTO guild_storage_import(source_path,fingerprint,imported_at) VALUES($p,$f,$a);";
                q.Parameters.AddWithValue("$p",source);q.Parameters.AddWithValue("$f",snapshot.Digest);q.Parameters.AddWithValue("$a",DateTimeOffset.UtcNow.ToString("O",CultureInfo.InvariantCulture));q.ExecuteNonQuery();
            }
            boundary?.Invoke("import-marker");
        });
        return schema;
    }
}
