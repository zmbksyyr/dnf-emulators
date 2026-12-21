using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore : ILocalAdventureStore
{
    private const string MercenaryDomain="adventure_mercenary",ExpeditionDomain="adventure_expedition",AradDomain="adventure_arad";
    // One read snapshot for the lease, selected character and both trigger-maintained totals.
    // A missing account has no projection. Only the capsule is optional before the first award.
    public async Task<LocalAdventureProgress?> ReadAdventureProgressAsync(LocalAccountSnapshot account,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(_playersRoot is null||account.Account!=LocalAccountContext.Current||account.Selected is not {} character)return null;
        try
        {
            using var db=await OpenLocal(token);
            using var command=db.StoreCommand();
            command.CommandText="""
                SELECT a.experience,coalesce(g.experience,0)
                FROM local_entry_accounts e
                JOIN local_entry_characters c ON c.id=e.selected_id AND c.account=e.account
                JOIN s9a1_accounts m ON m.local_key=e.account
                JOIN native_adventure_account a ON a.account_id=m.native_id
                LEFT JOIN native_adventure_growth_capsule g ON g.account_id=m.native_id
                WHERE e.account=$account AND e.owner=$owner AND e.epoch=$epoch AND e.phase=$phase
                  AND e.selected_id=$id AND c.revision=$revision AND e.asset_revision=$assetRevision
                """;
            BindAccount(command);LocalExpected(command,account);
            command.Parameters.AddWithValue("$id",character.Id);
            command.Parameters.AddWithValue("$revision",character.Revision);
            command.Parameters.AddWithValue("$assetRevision",account.AssetRevision);
            using var reader=await command.ExecuteReaderAsync(token);
            if(!await reader.ReadAsync(token))return null;
            long experience=reader.GetInt64(0),capsule=reader.GetInt64(1);
            if(experience<0||capsule<0)return null;
            return new LocalAdventureProgress(experience,(ulong)capsule);
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("AdventureProgress",ex);}
    }

    public async Task<(LocalAdventureProfile Profile,LocalAssetsSnapshot? Assets)> ReadAdventureAsync(
        LocalAccountSnapshot account,bool inventory,CancellationToken token)
    {
        try
        {
            using var db=await OpenAssetsDatabase(token);
            using var tx=db.BeginTransaction(deferred:true);
            var current=await ReadLocalSnapshot(db,tx,token);
            FenceAssets(current,account);
            var profile=LocalAdventureProfile.Default(current);
            if(db is NativeStorageSql.PlayersConnection)
                profile=ReadAdventure(new(db,tx),current,profile);
            var assets=inventory?await ReadAssets(db,tx,current,token):null;
            if(assets!=null)LocalAssetsRules.Validate(assets,current);
            token.ThrowIfCancellationRequested();
            tx.Commit();
            return (profile,assets);
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("AdventureQuery",ex);}
        catch(JsonException ex){throw new InvalidDataException("Malformed adventure save",ex);}
    }

    private sealed record Purchase(int Shop,uint Template,uint Count);
    private sealed record Selection(byte Job,byte Branch,long CharacterId);
    private sealed record Expedition(uint Honor,uint Valor,uint ConsecutiveLoginDays,Purchase[]? Purchases,Selection[]? BookSelections,JsonElement Month);
    private static long AdventureUid(Db sql,string account)=>
        sql.Value("SELECT native_id FROM s9a1_accounts WHERE local_key=@p0",account) as long? ??throw new LocalEntryLeaseException();
    private static string? AdventureDoc(Db sql,long uid,string domain)=>
        sql.Value("SELECT payload FROM native_account_doc WHERE account_id=@p0 AND domain=@p1",uid,domain) as string;
    private static string Version(long uid,string? payload)=>uid+"-"+(payload==null?"absent":
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))));

    private static LocalAdventureProfile ReadAdventure(Db sql,LocalAccountSnapshot account,LocalAdventureProfile fallback)
    {
        long uid=AdventureUid(sql,account.Account);
        var row=sql.Read("SELECT name,created,experience FROM native_adventure_account WHERE account_id=@p0",
            r=>new {Name=r.GetString(0),Created=r.GetInt64(1),Experience=r.GetInt64(2)},uid).SingleOrDefault();
        long capsule=(long?)sql.Value("SELECT experience FROM native_adventure_growth_capsule WHERE account_id=@p0",uid)??0;
        string? json=AdventureDoc(sql,uid,MercenaryDomain);
        var state=json==null?new LocalMercenaryState():JsonSerializer.Deserialize<LocalMercenaryState>(json)
            ??throw new InvalidDataException("Invalid mercenary save");
        if(state.Normal is null)state=state with {Normal=new()};
        string? aradJson=AdventureDoc(sql,uid,AradDomain);
        var arad=aradJson==null?new LocalAdventureArad():JsonSerializer.Deserialize<LocalAdventureArad>(aradJson)
            ??throw new InvalidDataException("Invalid adventure trait save");
        arad=LocalAdventureArad.Normalize(arad);
        string? expeditionJson=AdventureDoc(sql,uid,ExpeditionDomain);
        var expedition=JsonSerializer.Deserialize<Expedition>(expeditionJson??"{}")
            ??throw new InvalidDataException("Invalid expedition save");
        var characters=sql.Read("""
            SELECT r.local_id,r.native_id FROM s9a1_roster r JOIN character c
              ON c.id=r.native_id AND c.creation_id=r.creation_id
            WHERE c.account_id=@p0 AND r.native_id BETWEEN 1 AND 4294967295
            """,r=>(Local:checked((ushort)r.GetInt64(0)),Native:(uint)r.GetInt64(1)),uid)
            .ToImmutableDictionary(r=>r.Local,r=>r.Native);
        var choices=ImmutableDictionary.CreateBuilder<(byte,byte),uint>();
        foreach(var entry in expedition.BookSelections??[])
            if(entry is {CharacterId:>0 and <=uint.MaxValue}&&characters.ContainsValue((uint)entry.CharacterId))
                choices[(entry.Job,entry.Branch)]=(uint)entry.CharacterId;
        var purchases=ImmutableDictionary.CreateBuilder<uint,uint>();
        foreach(var entry in expedition.Purchases??[])
        {
            if(entry is not {Template:>0,Count:>0})continue;
            if(entry is {Shop:3,Template:10316361})
            {
                // Import the old quota only until the first local period is persisted. It is not a wallet balance.
                if(state.Month==0)state=state with {Bought=Math.Max(state.Bought,(int)Math.Min(entry.Count,int.MaxValue))};
                continue;
            }
            if(purchases.Count<255)purchases[entry.Template]=entry.Count;
        }
        int purchaseMonth=expedition.Month.ValueKind==JsonValueKind.Number&&expedition.Month.TryGetInt32(out int stored)?stored:0;
        if(state is {Month:0,Bought:>0}&&expedition.Month.ValueKind==JsonValueKind.Number
            &&expedition.Month.TryGetInt32(out int month)&&month is >=200001 and <=999912&&month%100 is >=1 and <=12)
            state=state with {Month=month};
        return fallback with
        {
            Name=string.IsNullOrWhiteSpace(row?.Name)?fallback.Name:row.Name,
            Created=row?.Created is >0 and <=uint.MaxValue?(uint)row.Created:fallback.Created,
            Experience=Math.Max(0,row?.Experience??0),CapsuleExperience=(ulong)Math.Max(0,capsule),Mercenary=state,
            Version=Version(uid,json)+Version(uid,expeditionJson)+Version(uid,aradJson),Arad=arad,
            Characters=characters,Selections=choices.ToImmutable(),Purchases=purchases.ToImmutable(),PurchaseMonth=purchaseMonth,
            Honor=Math.Min(9999,expedition.Honor),Valor=Math.Min(250,expedition.Valor),Days=expedition.ConsecutiveLoginDays
        };
    }

    // 角色收藏簿：每个 (职业,转职) 最多登记一名本账号角色，写在远征文档的 BookSelections，其他字段原样保留。
    public async Task<bool> WriteAdventureBookSelectionAsync(LocalAccountSnapshot account,byte job,byte branch,uint? character,
        CancellationToken token)
    {
        try
        {
            using var db=await OpenAssetsDatabase(token);
            if(db is not NativeStorageSql.PlayersConnection)return false;
            using var tx=db.BeginTransaction();
            var current=await ReadLocalSnapshot(db,tx,token);
            FenceAssets(current,account);
            var sql=new Db(db,tx);
            long uid=AdventureUid(sql,current.Account);
            if(character is {} id&&sql.Value("SELECT count(*) FROM character WHERE id=@p0 AND account_id=@p1",(long)id,uid) is not >0L)
                return false;
            var doc=System.Text.Json.Nodes.JsonNode.Parse(AdventureDoc(sql,uid,ExpeditionDomain)??"{}") as System.Text.Json.Nodes.JsonObject
                ??throw new InvalidDataException("Invalid expedition save");
            var rows=new System.Text.Json.Nodes.JsonArray();
            if(doc["BookSelections"] is System.Text.Json.Nodes.JsonArray old)
                foreach(var row in old)
                    if(row is System.Text.Json.Nodes.JsonObject o&&!(o["Job"]?.GetValue<int>()==job&&o["Branch"]?.GetValue<int>()==branch))
                        rows.Add(o.DeepClone());
            if(character is {} add)rows.Add(new System.Text.Json.Nodes.JsonObject{["Job"]=job,["Branch"]=branch,["CharacterId"]=(long)add});
            doc["BookSelections"]=rows.Count==0?null:rows;
            var json=doc.ToJsonString();
            sql.Execute("""
                INSERT INTO native_account_doc(account_id,domain,payload,updated_utc)
                VALUES(@p0,'adventure_expedition',@p1,@p2)
                ON CONFLICT(account_id,domain) DO UPDATE SET payload=excluded.payload,updated_utc=excluded.updated_utc
                """,uid,json,DateTimeOffset.UtcNow.ToString("O"));
            token.ThrowIfCancellationRequested();
            tx.Commit();
            return true;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("AdventureBookSelection",ex);}
        catch(JsonException ex){throw new InvalidDataException("Malformed adventure save",ex);}
    }

    public ValueTask<IPreparedLocalAssetsWrite> PrepareAdventureAsync(LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalAdventurePlan plan,CancellationToken token)
    {
        if(_playersRoot==null||plan.Before.Version==null||plan.Assets.Gold>before.Gold
            ||plan.Assets.Gold!=plan.Result.Gold
            ||plan.Shop is null&&!LocalItemRules.SameAssets(plan.Assets with {Gold=before.Gold},before))
            throw new InvalidDataException("Invalid adventure wallet plan");
        return PrepareGameplayChangeCore(account,before,account.Selected!,plan.Assets,null,token,adventure:plan);
    }

    private static void SaveAdventure(SqliteConnection db,SqliteTransaction tx,LocalAccountSnapshot current,LocalAdventurePlan plan)
    {
        var sql=new Db(db,tx);
        long uid=AdventureUid(sql,current.Account);
        if(Version(uid,AdventureDoc(sql,uid,MercenaryDomain))+Version(uid,AdventureDoc(sql,uid,ExpeditionDomain))
            +Version(uid,AdventureDoc(sql,uid,AradDomain))!=plan.Before.Version)
            throw new LocalEntryLeaseException();
        if(plan.Shop is {} shop)
        {
            // 商店购买：远征文档只改 Valor/Honor/Purchases/Month，其他字段（Rotation、ValorRemainder 等）原样保留。
            var doc=System.Text.Json.Nodes.JsonNode.Parse(AdventureDoc(sql,uid,ExpeditionDomain)??"{}") as System.Text.Json.Nodes.JsonObject
                ??throw new InvalidDataException("Invalid expedition save");
            var rows=new System.Text.Json.Nodes.JsonArray();
            var shops=new Dictionary<uint,int>{[shop.Template]=shop.Shop};
            // 同月的旧行：佣兵红宝石限购行由佣兵存档接管，原样保留；其余行只取商店号。
            if(doc["Month"]?.GetValue<int>()==shop.Month&&doc["Purchases"] is System.Text.Json.Nodes.JsonArray old)
                foreach(var row in old)
                {
                    if(row is not System.Text.Json.Nodes.JsonObject o||o["Template"]?.GetValue<long>() is not long t||t is <=0 or >uint.MaxValue)continue;
                    if(t==LocalAdventureShop.Ruby){rows.Add(o.DeepClone());continue;}
                    shops.TryAdd((uint)t,o["Shop"]?.GetValue<int>()??0);
                }
            foreach(var (template,count) in shop.Purchases.OrderBy(p=>p.Key))
                rows.Add(new System.Text.Json.Nodes.JsonObject{["Shop"]=shops.GetValueOrDefault(template),
                    ["Template"]=template,["Count"]=count});
            doc["Valor"]=shop.Valor;doc["Honor"]=shop.Honor;doc["Month"]=shop.Month;doc["Purchases"]=rows;
            var expeditionJson=doc.ToJsonString();
            sql.Execute("""
                INSERT INTO native_account_doc(account_id,domain,payload,updated_utc)
                VALUES(@p0,'adventure_expedition',@p1,@p2)
                ON CONFLICT(account_id,domain) DO UPDATE SET payload=excluded.payload,updated_utc=excluded.updated_utc
                """,uid,expeditionJson,DateTimeOffset.UtcNow.ToString("O"));
            if(AdventureDoc(sql,uid,ExpeditionDomain)!=expeditionJson)throw new InvalidDataException("Expedition write was not retained");
            if(shop.Shop!=3)return;
        }
        else if(plan.Arad is not null)
        {
            var aradJson=JsonSerializer.Serialize(plan.Arad);
            sql.Execute("""
                INSERT INTO native_account_doc(account_id,domain,payload,updated_utc)
                VALUES(@p0,'adventure_arad',@p1,@p2)
                ON CONFLICT(account_id,domain) DO UPDATE SET payload=excluded.payload,updated_utc=excluded.updated_utc
                """,uid,aradJson,DateTimeOffset.UtcNow.ToString("O"));
            if(AdventureDoc(sql,uid,AradDomain)!=aradJson)throw new InvalidDataException("Adventure trait write was not retained");
            return;
        }
        var json=JsonSerializer.Serialize(plan.Result.State);
        sql.Execute("""
            INSERT INTO native_account_doc(account_id,domain,payload,updated_utc)
            VALUES(@p0,'adventure_mercenary',@p1,@p2)
            ON CONFLICT(account_id,domain) DO UPDATE SET payload=excluded.payload,updated_utc=excluded.updated_utc
            """,uid,json,DateTimeOffset.UtcNow.ToString("O"));
        if(AdventureDoc(sql,uid,MercenaryDomain)!=json)throw new InvalidDataException("Mercenary write was not retained");
    }
}
