using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

public sealed partial class GmWebService
{
    private void MapRosterRoutes(WebApplication web)
    {
        web.MapGet("/api/accounts",()=>JsonResult(LoadAccounts()));
        web.MapGet("/api/characters",()=>JsonResult(LoadCharacters()));
        web.MapGet("/api/roster",()=>
        {
            using var db=Open();
            using var tx=db.BeginTransaction(deferred:true);
            var branches=new Dictionary<byte,Dictionary<int,string>>();
            string Profession(byte job,int branch)
            {
                if(branch<=0||skillCatalog==null)return "";
                if(!branches.TryGetValue(job,out var names))
                    branches[job]=names=skillCatalog.AdvancementBranches(job).ToDictionary(b=>(int)b.Id,b=>b.Name);
                return names.GetValueOrDefault(branch,"");
            }
            var presence=operators.OnlineRoster();
            return JsonResult(new {accounts=ReadAccounts(db,tx,presence.AccountOnline),
                characters=ReadCharacters(db,presence.Online,Profession,tx,presence.AccountOnline)});
        });
        MapTransfers(web);
        MapCdks(web);
        MapWardrobe(web);
    }

    // A shared players.sqlite3 keeps native_* unchanged. Resolve the local namespace
    // from this connection, including when a standalone legacy file was renamed.
    internal static string LocalTablePrefix(SqliteConnection connection,SqliteTransaction? tx=null)
    {
        using var command=connection.CreateCommand();
        command.Transaction=tx;
        command.CommandText="SELECT 1 FROM sqlite_schema WHERE type='table' AND name='s9a1_local_entry_characters'";
        return command.ExecuteScalar() is 1L?"s9a1_":"";
    }

    // Keep the legacy grouping number only in standalone saves. Native identities
    // cross the JSON boundary as decimal strings, including values above 2^53.
    private static (string Sql,bool HasRoster) AccountSource(SqliteConnection connection,string prefix,SqliteTransaction? tx=null)
    {
        if(prefix.Length==0)return ("""
            SELECT account,cera,asset_revision,row_number() OVER (ORDER BY account) AS account_id,NULL AS uid
            FROM local_entry_accounts
            """,false);
        using var command=connection.CreateCommand();
        command.Transaction=tx;
        command.CommandText="""
            SELECT name FROM sqlite_schema WHERE type='table' AND name IN ('s9a1_accounts','s9a1_roster','character')
            """;
        using var reader=command.ExecuteReader();
        var tables=new HashSet<string>(StringComparer.Ordinal);
        while(reader.Read())tables.Add(reader.GetString(0));
        bool mapped=tables.Contains("s9a1_accounts");
        string uid=mapped?"CAST(m.native_id AS TEXT)":"NULL";
        string mapping=mapped?"LEFT JOIN s9a1_accounts m ON m.local_key=a.account":"";
        return ($"""
            SELECT a.account,a.cera,a.asset_revision,COALESCE({uid},'local:'||a.account) AS account_id,{uid} AS uid
            FROM s9a1_local_entry_accounts a {mapping}
            WHERE a.account<>'{SqliteStateStore.AuctionBotAccount}'
            """,mapped&&tables.Contains("s9a1_roster")&&tables.Contains("character"));
    }

    private object[] LoadAccounts()
    {
        using var connection=Open();
        return ReadAccounts(connection,isAccountOnline:operators.OnlineRoster().AccountOnline);
    }

    internal static object[] ReadAccounts(SqliteConnection connection,SqliteTransaction? tx=null,Func<string,bool>? isAccountOnline=null)
    {
        var source=AccountSource(connection,LocalTablePrefix(connection,tx),tx);
        using var command=connection.CreateCommand();
        command.Transaction=tx;
        command.CommandText=$"SELECT account,cera,asset_revision,account_id,uid FROM ({source.Sql}) ORDER BY account";
        using var reader=command.ExecuteReader();
        var result=new List<object>();
        while(reader.Read())
            result.Add(new {accountId=reader.GetValue(3),uid=reader.IsDBNull(4)?null:reader.GetString(4),
                accountName=reader.GetString(0),online=isAccountOnline?.Invoke(reader.GetString(0))??false,cera=reader.GetInt64(1),assetRevision=reader.GetInt64(2),adventure=(object?)null});
        return result.ToArray();
    }

    private object[] LoadCharacters()
    {
        using var connection=Open();
        var presence=operators.OnlineRoster();
        return ReadCharacters(connection,presence.Online,isAccountOnline:presence.AccountOnline);
    }

    internal static object[] ReadCharacters(SqliteConnection connection,Func<string,ushort,bool> isCharacterOnline,
        Func<byte,int,string>? profession=null,SqliteTransaction? tx=null,Func<string,bool>? isAccountOnline=null)
    {
        string prefix=LocalTablePrefix(connection,tx);
        var source=AccountSource(connection,prefix,tx);
        // A stale roster entry must not attribute another owner's CID to this character.
        string cid=source.HasRoster?"CAST(n.id AS TEXT)":"NULL";
        string roster=source.HasRoster?"""
            LEFT JOIN s9a1_roster r ON r.local_id=c.id
            LEFT JOIN character n ON n.id=r.native_id AND n.creation_id=r.creation_id AND n.account_id=a.uid
            """:"";
        using var command=connection.CreateCommand();
        command.Transaction=tx;
        command.CommandText=$"""
            SELECT c.id,c.account,c.name,c.job,c.level,c.gold,c.coin,c.revision,
                   CASE WHEN json_valid(c.gameplay_json) THEN IFNULL(json_extract(c.gameplay_json,'$.Progression.Experience'),0) ELSE 0 END,a.cera,
                   a.account_id,a.uid,{cid},
                   CASE WHEN json_valid(c.gameplay_json) THEN IFNULL(json_extract(c.gameplay_json,'$.Progression.GrowType'),0)&15 ELSE 0 END
            FROM {prefix}local_entry_characters c JOIN ({source.Sql}) a ON a.account=c.account
            {roster}
            ORDER BY c.id
            """;
        using var reader=command.ExecuteReader();
        var result=new List<object>();
        while(reader.Read())
        {
            long id=reader.GetInt64(0);
            string account=reader.GetString(1);
            bool online=isCharacterOnline(account,checked((ushort)id));
            result.Add(new
            {
                id,name=reader.GetString(2),classId=reader.GetInt32(3),level=reader.GetInt32(4),gold=reader.GetInt64(5),
                coin=reader.GetInt64(6),experience=reader.GetInt64(8),
                professionName=profession?.Invoke(reader.GetByte(3),reader.GetInt32(13))??"",
                accountId=reader.GetValue(10),accountName=account,uid=reader.IsDBNull(11)?null:reader.GetString(11),
                cid=reader.IsDBNull(12)?null:reader.GetString(12),
                online,accountOnline=isAccountOnline?.Invoke(account)??online,revision=reader.GetInt64(7).ToString(CultureInfo.InvariantCulture),cera=reader.GetInt64(9)
            });
        }
        return result.ToArray();
    }

    private static long Experience(string gameplay)
    {
        try
        {
            using var document=JsonDocument.Parse(gameplay);
            return TryGet(document.RootElement,"Progression",out var progression)
                ?Number(progression,"Experience"):0;
        }
        catch(JsonException) { return 0; }
    }

    private sealed record CharacterRow(long Id,string Account,string Name,int Job,int Level,long Gold,uint Coin,long Revision,
        string Gameplay,long Experience,long Cera);
    private CharacterRow? ReadCharacter(long id)
    {
        using var connection=Open();
        string prefix=LocalTablePrefix(connection);
        using var command=connection.CreateCommand();
        command.CommandText=$"""
            SELECT c.id,c.account,c.name,c.job,c.level,c.gold,c.coin,c.revision,c.gameplay_json,a.cera
            FROM {prefix}local_entry_characters c JOIN {prefix}local_entry_accounts a ON a.account=c.account WHERE c.id=$id
            """;
        command.Parameters.AddWithValue("$id",id);
        using var reader=command.ExecuteReader();
        if(!reader.Read())return null;
        string gameplay=reader.GetString(8);
        return new(reader.GetInt64(0),reader.GetString(1),reader.GetString(2),reader.GetInt32(3),reader.GetInt32(4),
            reader.GetInt64(5),(uint)reader.GetInt64(6),reader.GetInt64(7),gameplay,Experience(gameplay),reader.GetInt64(9));
    }
}
