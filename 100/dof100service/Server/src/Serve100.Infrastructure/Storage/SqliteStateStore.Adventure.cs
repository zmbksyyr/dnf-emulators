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
            using var db=await OpenLocal(token,readOnly:true);
            using var command=db.StoreCommand();
            command.CommandText="""
                SELECT a.experience,coalesce(g.experience,0),a.name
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
            return new LocalAdventureProgress(experience,(ulong)capsule,reader.GetString(2));
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("AdventureProgress",ex);}
    }

    public async Task<(LocalAdventureProfile Profile,LocalAssetsSnapshot? Assets)> ReadAdventureAsync(
        LocalAccountSnapshot account,bool inventory,CancellationToken token)
    {
        try
        {
            using var db=await OpenLocal(token);
            using var tx=db.BeginTransaction(deferred:true);
            var current=await ReadLocalSnapshot(db,tx,token);
            FenceAssets(current,account);
            var profile=LocalAdventureProfile.Default(current);
            if(db is NativeStorageSql.PlayersConnection)
                profile=ReadAdventure(new(db,tx),current,profile);
            var assets=inventory?await ReadAssets(db,tx,current,token):null;
            if(assets!=null)LocalAssetsRules.Validate(assets,current);
            token.ThrowIfCancellationRequested();
            tx.CommitWrite();
            return (profile,assets);
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("AdventureQuery",ex);}
        catch(JsonException ex){throw new InvalidDataException("Malformed adventure save",ex);}
    }

    public async Task<LocalAdventureProfile?> ReadAdventureRosterAsync(LocalAccountSnapshot account,CancellationToken token)
    {
        try
        {
            using var db=await OpenLocal(token);
            if(db is not NativeStorageSql.PlayersConnection)return null;
            using var tx=db.BeginTransaction(deferred:true);
            var current=await ReadLocalSnapshot(db,tx,token);
            Fence(current,account.OwnerGuid,account.Epoch);
            return ReadAdventure(new(db,tx),current,LocalAdventureProfile.Default(current));
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("AdventureRoster",ex);}
        catch(JsonException ex){throw new InvalidDataException("Malformed adventure save",ex);}
    }

    public async Task<bool> NameAdventureAsync(LocalAccountSnapshot account,string name,bool preview,DateTimeOffset now,CancellationToken token)
    {
        try
        {
            using var db=await OpenLocal(token);
            if(db is not NativeStorageSql.PlayersConnection)return false;
            using var tx=db.BeginTransaction(deferred:preview);
            var current=await ReadLocalSnapshot(db,tx,token);
            Fence(current,account.OwnerGuid,account.Epoch);
            var sql=new Db(db,tx);
            long uid=AdventureUid(sql,current.Account);
            string? existing=sql.Value("SELECT name FROM native_adventure_account WHERE account_id=@p0",uid) as string;
            if(LocalAdventureName.Named(existing))return existing==name;
            if(sql.Value("SELECT 1 FROM native_adventure_account WHERE name=@p0 COLLATE NOCASE AND account_id<>@p1",name,uid)!=null)return false;
            if(preview)return true;
            using var write=db.CreateCommand();
            write.Transaction=tx;
            write.CommandText="""
                INSERT INTO native_adventure_account(account_id,name,created) VALUES($uid,$name,$day)
                ON CONFLICT(account_id) DO UPDATE SET name=excluded.name,created=excluded.created
                """;
            write.Parameters.AddWithValue("$uid",uid);
            write.Parameters.AddWithValue("$name",name);
            write.Parameters.AddWithValue("$day",LocalAdventureName.Today(now));
            write.ExecuteNonQuery();
            tx.CommitWrite();
            return true;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("AdventureName",ex);}
    }

    private sealed record Purchase(int Shop,uint Template,uint Count);
    private sealed record Selection(byte Job,byte Branch,long CharacterId,string? Creation=null);
    private sealed record Expedition(uint Honor,uint Valor,uint ConsecutiveLoginDays,Purchase[]? Purchases,Selection[]? BookSelections,JsonElement Month,
        long CountedExperience=0,long ValorRemainder=0);
    private static long AdventureUid(Db sql,string account)=>
        sql.Value("SELECT native_id FROM s9a1_accounts WHERE local_key=@p0",account) as long? ??throw new LocalEntryLeaseException();
    private static string? AdventureDoc(Db sql,long uid,string domain)=>
        sql.Value("SELECT payload FROM native_account_doc WHERE account_id=@p0 AND domain=@p1",uid,domain) as string;
    private static string Version(long uid,string? payload)=>uid+"-"+(payload==null?"absent":
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))));

    private const string FeaturedDomain="s9a1_adventure_feature";
    private static ImmutableArray<LocalAdventureChallengeProgress> Challenges(Db sql,long uid)
        =>sql.Read("""
            SELECT challenge_id,progress,completed,completed_order FROM native_adventure_challenge
            WHERE account_id=@p0 ORDER BY challenge_id
            """,r=>new LocalAdventureChallengeProgress((ushort)r.GetInt64(0),(int)Math.Min(int.MaxValue,r.GetInt64(1)),r.GetInt64(2)==1,r.GetInt64(3)),uid).ToImmutableArray();
    private static ushort Featured(Db sql,long uid)=>ushort.TryParse(AdventureDoc(sql,uid,FeaturedDomain),out var id)?id:(ushort)0;
    public async Task<bool> FeatureChallengeAsync(LocalAccountSnapshot account,ushort category,ImmutableArray<LocalAdventureChallenge> challenges,
        CancellationToken token)
    {
        var required=challenges.Where(c=>c.Category==category).Select(c=>c.Id).ToArray();
        if(required.Length==0)return false;
        try
        {
            using var db=await OpenLocal(token);
            if(db is not NativeStorageSql.PlayersConnection)return false;
            using var tx=db.BeginTransaction(deferred:false);
            var current=await ReadLocalSnapshot(db,tx,token);FenceAssets(current,account);
            var sql=new Db(db,tx);long uid=AdventureUid(sql,account.Account);
            var complete=Challenges(sql,uid).Where(c=>c.Completed).Select(c=>c.Id).ToHashSet();
            if(Featured(sql,uid)==category||!required.All(complete.Contains))return false;
            WriteAdventureDoc(sql,uid,FeaturedDomain,JsonSerializer.Serialize(category));
            tx.CommitWrite();return true;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("AdventureFeature",ex);}
    }

    private static LocalAdventureProfile ReadAdventure(Db sql,LocalAccountSnapshot account,LocalAdventureProfile fallback)
    {
        long uid=AdventureUid(sql,account.Account);
        var row=sql.Read("SELECT name,created,experience FROM native_adventure_account WHERE account_id=@p0",
            r=>new {Name=r.GetString(0),Created=r.GetInt64(1),Experience=r.GetInt64(2)},uid).SingleOrDefault();
        long capsule=(long?)sql.Value("SELECT experience FROM native_adventure_growth_capsule WHERE account_id=@p0",uid)??0;
        string? json=AdventureDoc(sql,uid,MercenaryDomain);
        string? aradJson=AdventureDoc(sql,uid,AradDomain);
        var document=AradDocument(aradJson,json);
        var state=document.Deserialize<LocalMercenaryState>()??throw new InvalidDataException("Invalid mercenary save");
        var arad=document.Deserialize<LocalAdventureArad>()??throw new InvalidDataException("Invalid adventure trait save");
        arad=LocalAdventureArad.Normalize(arad);
        string? expeditionJson=AdventureDoc(sql,uid,ExpeditionDomain);
        var expedition=JsonSerializer.Deserialize<Expedition>(expeditionJson??"{}")
            ??throw new InvalidDataException("Invalid expedition save");
        var roster=sql.Read("""
            SELECT r.local_id,r.native_id,c.creation_id FROM s9a1_roster r JOIN character c
              ON c.id=r.native_id AND c.creation_id=r.creation_id
            WHERE c.account_id=@p0 AND r.native_id BETWEEN 1 AND 4294967295
            """,r=>(Local:checked((ushort)r.GetInt64(0)),Native:(uint)r.GetInt64(1),Creation:r.GetString(2)),uid);
        var characters=roster.ToImmutableDictionary(r=>r.Local,r=>r.Native);
        var choices=ImmutableDictionary.CreateBuilder<(byte,byte),uint>();
        foreach(var entry in expedition.BookSelections??[])
        {
            if(entry is not {CharacterId:>0 and <=uint.MaxValue})continue;
            var owner=roster.FirstOrDefault(r=>r.Native==entry.CharacterId);
            if(owner.Native==0||entry.Creation!=null&&entry.Creation!=owner.Creation)continue;
            if(account.Characters.FirstOrDefault(c=>c.Id==owner.Local) is {} actor
                &&LocalAdventureBook.Matches(actor,entry.Job,entry.Branch,2))
                choices[(entry.Job,entry.Branch)]=owner.Native;
        }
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
        long experience=Math.Max(0,row?.Experience??0);
        var (valor,remainder)=LocalAdventureShop.Accrue(expedition.Valor,expedition.ValorRemainder,expedition.CountedExperience,experience);
        return fallback with
        {
            Challenges=Challenges(sql,uid),FeaturedChallenge=Featured(sql,uid),
            Name=string.IsNullOrWhiteSpace(row?.Name)?fallback.Name:row.Name,
            Created=row?.Created is >0 and <=uint.MaxValue?(uint)row.Created:fallback.Created,
            Experience=experience,CapsuleExperience=(ulong)Math.Max(0,capsule),Mercenary=state,
            Version=Version(uid,json)+Version(uid,expeditionJson)+Version(uid,aradJson),Arad=arad,
            Characters=characters,Creations=roster.ToImmutableDictionary(r=>r.Native,r=>r.Creation),
            Selections=choices.ToImmutable(),Purchases=purchases.ToImmutable(),PurchaseMonth=purchaseMonth,
            Honor=Math.Min(9999,expedition.Honor),Valor=valor,ValorRemainder=remainder,Days=expedition.ConsecutiveLoginDays
        };
    }

    private static System.Text.Json.Nodes.JsonObject AradDocument(string? arad,string? mercenary)=>
        AdventureDocument.Effective(AdventureDocument.Parse(arad),mercenary==null?null:AdventureDocument.Parse(mercenary));

    private static void ChangeConquestSession(Db sql,long uid,LocalAccountSnapshot account,bool start,long now)
    {
        const string key="S9A1Conquest";
        var raw=AdventureDoc(sql,uid,AradDomain);
        if(raw is null||!raw.Contains(key,StringComparison.Ordinal))return;
        var doc=AdventureDocument.Parse(raw);
        if(doc[key]?.Deserialize<LocalConquestState>() is not {} book||!book.Runs.Any(r=>!r.Ready))return;
        var owner=account.OwnerGuid;
        var runs=book.Runs.Select(r=>r.Ready?r:r.Move(now,owner) with {Owner=start?owner:Guid.Empty}).ToArray();
        doc[key]!["Runs"]=JsonSerializer.SerializeToNode(runs);
        WriteAdventureDoc(sql,uid,AradDomain,doc.ToJsonString());
    }

    private static void WriteAdventureDoc(Db sql,long uid,string domain,string json)
    {
        sql.Execute("""
            INSERT INTO native_account_doc(account_id,domain,payload,updated_utc)
            VALUES(@p0,@p1,@p2,@p3)
            ON CONFLICT(account_id,domain) DO UPDATE SET payload=excluded.payload,updated_utc=excluded.updated_utc
            """,uid,domain,json,DateTimeOffset.UtcNow.ToString("O"));
        if(AdventureDoc(sql,uid,domain)!=json)throw new InvalidDataException("Adventure write was not retained: "+domain);
    }

    // 登录时补齐远征文档：连续登录天数（LastLoginDay 是日序号）、骁勇结晶累计、当日远征属性。其他字段原样保留。
    public async Task<bool> ObserveAdventureAsync(LocalAccountSnapshot account,DateTimeOffset now,CancellationToken token)
    {
        try
        {
            using var db=await OpenLocal(token);
            if(db is not NativeStorageSql.PlayersConnection)return false;
            using var tx=await db.BeginWriteAsync(token);
            var current=await ReadLocalSnapshot(db,tx,token);
            FenceAssets(current,account);
            var sql=new Db(db,tx);
            long uid=AdventureUid(sql,current.Account);
            string? before=AdventureDoc(sql,uid,ExpeditionDomain);
            var doc=AdventureDocument.Parse(before);
            var day=LocalAdventureRotation.Day(now);
            long Number(string name)=>doc[name] is System.Text.Json.Nodes.JsonValue value&&value.TryGetValue(out long n)?n:0;
            bool changed=false;
            void Set(string name,long value)
            {
                if(doc[name] is not null&&Number(name)==value)return;
                doc[name]=value;changed=true;
            }
            if(before==null)
            {
                doc["Honor"]=0;doc["Dispatches"]=new System.Text.Json.Nodes.JsonArray();
                doc["Month"]=day.Year*100+day.Month;doc["Purchases"]=new System.Text.Json.Nodes.JsonArray();doc["BookSelections"]=null;
            }
            long last=Number("LastLoginDay");
            // 存档时间比本机时钟新时不动登录天数。
            if(last<day.DayNumber)
            {
                Set("ConsecutiveLoginDays",last==day.DayNumber-1?Math.Clamp(Number("ConsecutiveLoginDays"),0,int.MaxValue-1)+1:1);
                Set("LastLoginDay",day.DayNumber);
            }
            long experience=Math.Max(0,sql.Value("SELECT experience FROM native_adventure_account WHERE account_id=@p0",uid) as long? ??0);
            var (valor,remainder)=LocalAdventureShop.Accrue((uint)Math.Clamp(Number("Valor"),0,uint.MaxValue),Number("ValorRemainder"),
                Number("CountedExperience"),experience);
            Set("Valor",valor);Set("ValorRemainder",remainder);Set("CountedExperience",Math.Max(experience,Number("CountedExperience")));
            if(Number("RotationDay")!=LocalAdventureRotation.DayKey(day))
            {
                Set("RotationDay",LocalAdventureRotation.DayKey(day));
                doc["Rotation"]=new System.Text.Json.Nodes.JsonArray([..LocalAdventureRotation.Expedition(day).Select((attributes,i)=>
                    new System.Text.Json.Nodes.JsonObject{["Area"]=i+1,["Attributes"]=Convert.ToBase64String(attributes)})]);
            }
            if(!changed)return false;
            doc["Observed"]=now.ToUnixTimeSeconds();
            WriteAdventureDoc(sql,uid,ExpeditionDomain,doc.ToJsonString());
            token.ThrowIfCancellationRequested();
            tx.CommitWrite();
            return true;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("AdventureObserve",ex);}
        catch(Exception ex) when(ex is JsonException or InvalidOperationException){throw new InvalidDataException("Malformed adventure save",ex);}
    }

    // 角色收藏簿：每个 (职业,转职) 最多登记一名本账号角色，写在远征文档的 BookSelections，其他字段原样保留。
    public async Task<bool> WriteAdventureBookSelectionAsync(LocalAccountSnapshot account,byte job,byte branch,byte awakening,
        uint? character,Func<string,bool> canList,CancellationToken token)
    {
        if(job>15||branch is 0 or >5||awakening is not (2 or 3)||character==0)return false;
        try
        {
            using var db=await OpenLocal(token);
            if(db is not NativeStorageSql.PlayersConnection)return false;
            using var tx=await db.BeginWriteAsync(token);
            var current=await ReadLocalSnapshot(db,tx,token);
            FenceAssets(current,account);
            var sql=new Db(db,tx);
            long uid=AdventureUid(sql,current.Account);
            string? creation=null;
            if(character is {} id)
            {
                // 在同一写事务复核账号、原生角色号、建角标识和实时成长，不能由同格另一名角色代替校验。
                var owner=sql.Read("""
                    SELECT r.local_id,c.creation_id FROM s9a1_roster r JOIN character c
                      ON c.id=r.native_id AND c.creation_id=r.creation_id
                    WHERE c.id=@p0 AND c.account_id=@p1
                    """,r=>new {Local=checked((ushort)r.GetInt64(0)),Creation=r.GetString(1)},(long)id,uid).SingleOrDefault();
                if(owner==null||current.Characters.FirstOrDefault(c=>c.Id==owner.Local) is not {} actor
                    ||!LocalAdventureBook.Matches(actor,job,branch,awakening)||!canList(actor.Name))return false;
                creation=owner.Creation;
            }
            var doc=System.Text.Json.Nodes.JsonNode.Parse(AdventureDoc(sql,uid,ExpeditionDomain)??"{}") as System.Text.Json.Nodes.JsonObject
                ??throw new InvalidDataException("Invalid expedition save");
            var rows=new System.Text.Json.Nodes.JsonArray();
            if(doc["BookSelections"] is System.Text.Json.Nodes.JsonArray old)
                foreach(var row in old)
                    if(row is System.Text.Json.Nodes.JsonObject o&&!(o["Job"]?.GetValue<int>()==job&&o["Branch"]?.GetValue<int>()==branch)
                        &&(character==null||o["CharacterId"]?.GetValue<long>()!=character))
                        rows.Add(o.DeepClone());
            if(character is {} add)rows.Add(new System.Text.Json.Nodes.JsonObject
                {["Job"]=job,["Branch"]=branch,["CharacterId"]=(long)add,["Creation"]=creation});
            doc["BookSelections"]=rows.Count==0?null:rows;
            WriteAdventureDoc(sql,uid,ExpeditionDomain,doc.ToJsonString());
            token.ThrowIfCancellationRequested();
            tx.CommitWrite();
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
            ||plan.Shop is null&&!plan.ItemGrant&&!LocalItemRules.SameAssets(plan.Assets with {Gold=before.Gold},before))
            throw new InvalidDataException("Invalid adventure wallet plan");
        return PrepareGameplayChangeCore(account,before,plan.NextCharacter??account.Selected!,plan.Assets,null,token,adventure:plan);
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
            // 商店购买：远征文档改 Valor/Honor/Purchases/Month 和骁勇累计两项，其他字段原样保留。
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
            // Valor 已按读档时的冒险团经验折算，折算位置要一起写回，否则下次会重复累计。
            doc["ValorRemainder"]=plan.Before.ValorRemainder;
            doc["CountedExperience"]=Math.Max(plan.Before.Experience,
                doc["CountedExperience"] is System.Text.Json.Nodes.JsonValue counted&&counted.TryGetValue(out long done)?done:0);
            WriteAdventureDoc(sql,uid,ExpeditionDomain,doc.ToJsonString());
            if(shop.Shop!=3)return;
        }
        var document=AradDocument(AdventureDoc(sql,uid,AradDomain),AdventureDoc(sql,uid,MercenaryDomain));
        if(plan.Arad is not null)document["Traits"]=JsonSerializer.SerializeToNode(plan.Arad.Traits);
        else
            foreach(var (key,value) in JsonSerializer.SerializeToNode(plan.Result.State)!.AsObject())
                if(key!="Traits")document[key]=value?.DeepClone();
        WriteAdventureDoc(sql,uid,AradDomain,document.ToJsonString());
        if(!plan.Challenges.IsEmpty)
        {
            if(!Challenges(sql,uid).SequenceEqual(plan.Before.Challenges))throw new LocalEntryLeaseException();
            foreach(var row in plan.Challenges)
                sql.Execute("""
                    INSERT INTO native_adventure_challenge(account_id,challenge_id,progress,completed,completed_order,completed_utc)
                    VALUES(@p0,@p1,@p2,@p3,@p4,CASE WHEN @p3=1 THEN @p5 END)
                    ON CONFLICT(account_id,challenge_id) DO UPDATE SET progress=excluded.progress,completed=excluded.completed,
                        completed_order=excluded.completed_order,completed_utc=excluded.completed_utc
                    """,uid,row.Id,row.Progress,row.Completed?1:0,row.Order,DateTimeOffset.UtcNow.ToString("O"));
        }
        if(plan.CapsuleSpent is {} spent)
            sql.Execute("UPDATE native_adventure_growth_capsule SET experience=MAX(0,experience-@p0) WHERE account_id=@p1",
                checked((long)spent),uid);
    }
}
