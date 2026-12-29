using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Serve100.Infrastructure.Storage;

public static partial class NativeSaveExport
{
    private const string CharacterColumns="id,storage_slot,name,job,level,gold,personal_capacity_100,town,area,x,y,direction,"
        +"return_town,return_area,return_x,return_y,gameplay_json,created";
    private const string AccountColumns="account,cera,mileage,cargo_capacity,cargo_gold,event_cera";
    private const string ItemColumns="character_id,location,slot,attributes_json,template_json,count,template_id,quality_seed,durability,raw119,detail_size,uid";
    private static readonly string[] AssetTables=["local_item_assets","local_weapon_assets","local_shared_material_assets"];

    // Projection layout matches ReadItem. Shared crystals/souls have no per-character owner.
    private static string ItemProjection(string table,string alias)
    {
        string p=alias+".";
        string origin=table=="local_shared_material_assets"?"NULL,0":$"{p}character_id,{p}location";
        string payload=table=="local_weapon_assets"?$"NULL,NULL,{p}template_id,{p}quality_seed,{p}durability"
            :$"{p}template_json,{p}count,NULL,NULL,NULL";
        return $"{origin},{p}slot,{p}attributes_json,{payload},{p}raw119,length({p}detail),{p}instance_id";
    }

    private static readonly Lazy<string> DeltaSql=new(CreateDeltaSql);

    internal static void InstallDelta(SqliteConnection db,SqliteTransaction tx)
    {
        using var command=db.CreateCommand();
        command.Transaction=tx;
        command.CommandText=DeltaSql.Value;
        command.ExecuteNonQuery();
    }

    private static string CreateDeltaSql()
    {
        // The first OLD image survives position staging, swaps, table changes and multiple updates.
        // An INSERT records a missing original value. All TEMP changes roll back with the caller.
        var sql=new StringBuilder($"""
            CREATE TEMP TABLE IF NOT EXISTS s9a1_before_character({CharacterColumns},acct,PRIMARY KEY(id));
            CREATE TEMP TABLE IF NOT EXISTS s9a1_before_account({AccountColumns},PRIMARY KEY(account));
            CREATE TEMP TABLE IF NOT EXISTS s9a1_before_items({ItemColumns},acct,PRIMARY KEY(uid));
            """);
        void Track(string table,string domain,string columns,string key,string oldProjection)
        {
            string snapshot="s9a1_before_"+domain;
            string stored=domain=="items"?"uid":key;
            string Changed()=>string.Join(" OR ",columns.Split(',').Select(col=>$"OLD.{col} IS NOT NEW.{col}"));
            foreach(string operation in new[]{"INSERT","UPDATE","DELETE"})
            {
                bool insert=operation=="INSERT";
                string row=insert?"NEW":"OLD";
                string id=domain switch { "character"=>row+".id","items" when table!="local_shared_material_assets"
                    =>$"COALESCE({row}.character_id,0)",_=>"0" };
                string when=operation=="UPDATE"&&domain!="items"?" WHEN "+Changed():"";
                string dest=insert?$"{snapshot}({stored})":snapshot;
                string select=insert?$"NEW.{key}":oldProjection+(domain=="account"?"":",OLD.account");
                string Mark(string alias,string number)=>$"""
                    INSERT INTO s9a1_dirty SELECT '{domain}',{number},{alias}.account WHERE NOT EXISTS(
                        SELECT 1 FROM s9a1_dirty WHERE domain='{domain}' AND id={number} AND account={alias}.account);
                    """;
                string destination=operation=="UPDATE"&&domain=="items"?Mark("NEW",id.Replace("OLD.","NEW.")):"";
                sql.Append($"""
                    CREATE TEMP TRIGGER IF NOT EXISTS s9a1_capture_{table}_{operation}
                    AFTER {operation} ON main.{table}{when} BEGIN
                        INSERT INTO {dest} SELECT {select} WHERE NOT EXISTS(
                            SELECT 1 FROM {snapshot} WHERE {stored}={row}.{key});
                        {Mark(row,id)}
                        {destination}
                    END;
                    """);
            }
        }
        static string OldFields(string fields)=>string.Join(",",fields.Split(',').Select(c=>"OLD."+c));
        Track("local_entry_characters","character",CharacterColumns,"id",OldFields(CharacterColumns));
        Track("local_entry_accounts","account",AccountColumns,"account",OldFields(AccountColumns));
        foreach(string table in AssetTables)Track(table,"items","","instance_id",ItemProjection(table,"OLD"));
        return NativeStorageSql.Rewrite(sql.ToString());
    }

    internal static void Seed(SqliteConnection db,SqliteTransaction tx)=>Project(db,tx,true);

    internal static void Flush(SqliteConnection db,SqliteTransaction tx,Guid? upgradedEquipment=null)
        =>Project(db,tx,false,upgradedEquipment?.ToString("N"));

    private static void Project(SqliteConnection db,SqliteTransaction tx,bool seed,string? upgradedEquipment=null)
    {
        var local=new Database(db,tx,local:true);
        var native=new Database(db,tx);
        var keys=seed?local.Read("SELECT account FROM local_entry_accounts",r=>(r.GetString(0),false))
            :native.Read("SELECT account,COUNT(*)=1 AND MIN(domain)='character' FROM temp.s9a1_dirty GROUP BY account",
                r=>(r.GetString(0),r.GetBoolean(1)));
        foreach(var (key,onlyCharacter) in keys)ProjectAccount(local,native,key,seed,onlyCharacter,upgradedEquipment);
        if(!seed)native.Execute("""
            DELETE FROM temp.s9a1_before_account;
            DELETE FROM temp.s9a1_before_character;
            DELETE FROM temp.s9a1_before_items;
            """);
    }

    private static void ProjectAccount(Database local,Database native,string key,bool seed,bool onlyCharacter,string? upgradedEquipment)
    {
        var account=local.Read($"SELECT {AccountColumns} FROM local_entry_accounts WHERE account=@p0",ReadAccount,key).Single();
        if(native.Value("""
            SELECT a.id FROM s9a1_accounts m JOIN account a ON m.native_id=a.id WHERE m.local_key=@p0
            """,key) is not long owner)
            throw new InvalidDataException("缺少成品账号映射，不能写入未绑定存档。");
        var roster=native.Read("""
            SELECT r.local_id,r.native_id,c.creation_id=r.creation_id FROM s9a1_roster r JOIN character c
            ON c.id=r.native_id WHERE c.account_id=@p0
            """,r=>r.IsDBNull(2)||!r.GetBoolean(2)?throw new InvalidDataException("成品角色身份已改变，请重新加载存档。"):
                (Local:r.GetInt64(0),Native:r.GetInt64(1)),owner);
        if(seed&&(roster.Count!=0||native.Value("SELECT 1 FROM character WHERE account_id=@p0 LIMIT 1",owner)!=null))
            throw new InvalidDataException("初始化目标必须没有成品角色。");
        var ids=roster.ToDictionary(k=>k.Local,k=>k.Native);
        var utc=DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture);
        string filter=seed?"":" AND id IN (SELECT id FROM temp.s9a1_before_character)";
        // Position, rename and wallet writes do not need to decode or compare large gameplay profiles.
        var unchanged=seed?new HashSet<long>():local.Read("""
            SELECT b.id FROM temp.s9a1_before_character b JOIN local_entry_characters c ON b.id=c.id
            WHERE b.acct=@p0 AND b.level=c.level AND b.gameplay_json=c.gameplay_json
            """,r=>r.GetInt64(0),key).ToHashSet();
        Character Read(SqliteDataReader row)=>ReadCharacter(row,!unchanged.Contains(row.GetInt64(0)));
        var current=local.Read($"SELECT {CharacterColumns} FROM local_entry_characters WHERE account=@p0{filter} ORDER BY storage_slot",Read,key);
        var previous=seed?new Dictionary<long,Character>():native.Read(
            $"SELECT {CharacterColumns} FROM temp.s9a1_before_character WHERE name IS NOT NULL AND acct=@p0",Read,key).ToDictionary(c=>c.Id);
        // A lone captured character update has no account or item delta. Keep the
        // roster identity checks above and the normal XP, skill and wallet writes.
        if(onlyCharacter&&current is [var updated]&&previous.Count==1&&previous.TryGetValue(updated.Id,out var original)
            &&updated.Slot==original.Slot&&updated.Name==original.Name&&updated.Job==original.Job
            &&ids.TryGetValue(updated.Id,out long mapped))
        {
            WriteCharacter(native,mapped,updated,utc,[],original,live:true,unchangedProfile:unchanged.Contains(updated.Id));
            return;
        }
        var priorAccount=seed?null:native.Read($"SELECT {AccountColumns} FROM temp.s9a1_before_account WHERE cera IS NOT NULL AND account=@p0",
            ReadAccount,key).SingleOrDefault();
        var changes=seed||native.Value("SELECT 1 FROM temp.s9a1_dirty WHERE domain='items' AND account=@p0",key)!=null
            ?ReadChanges(local,native,key,seed,upgradedEquipment):[];
        var inventories=changes.SelectMany(pair=>new[]{pair.Before?.Owner,pair.After?.Owner}).OfType<long>().ToHashSet();
        bool vaultChanged=changes.Any(c=>c.Before?.List==12||c.After?.List==12);
        var names=current.Select(c=>c.Name.ToUpperInvariant()).ToHashSet();
        if(!seed&&current.Any(c=>previous.TryGetValue(c.Id,out var old)&&old.Slot!=c.Slot))
            ProjectCharacterOrder(native,owner,ids,previous,current);
        foreach(var hero in current)
        {
            previous.Remove(hero.Id,out var before);
            long id;
            if(before==null)
            {
                if(ids.ContainsKey(hero.Id))throw new InvalidDataException("建角映射已存在。");
                id=MatchOrAppend(native,account.Key,owner,hero,names,[]);
                if(ids.ContainsValue(id)||native.Value(
                    "SELECT 1 FROM character WHERE id=@p0 AND name=@p1 AND slot=@p2 AND job=@p3",
                    id,hero.Name,hero.Slot,hero.Job) is null)
                    throw new InvalidDataException("成品角色名称、职业或槽位冲突。");
                native.Execute("""
                    INSERT INTO s9a1_roster(local_id,native_id,creation_id)
                    SELECT @p0,id,creation_id FROM character WHERE id=@p1
                    """,hero.Id,id);
                ids.Add(hero.Id,id);
            }
            else
            {
                if(!ids.TryGetValue(hero.Id,out id)||hero.Job!=before.Job)
                    throw new InvalidDataException("角色映射或职业异常。");
                if(hero.Name!=before.Name)Rename(native,id,before.Name,hero.Name);
            }
            WriteCharacter(native,id,hero,utc,[],before,inventories.Remove(hero.Id),live:true,unchangedProfile:unchanged.Contains(hero.Id));
        }
        foreach(long localId in inventories)
            if(!previous.ContainsKey(localId))
                native.Execute("UPDATE native_inventory SET revision=revision+1,updated_utc=@p1 WHERE character_id=@p0",
                    ids[localId],utc);
        bool newAccount=seed||priorAccount==null&&native.Value(
            "SELECT 1 FROM temp.s9a1_before_account WHERE account=@p0 AND cera IS NULL",key)!=null;
        ApplyWallet(native,account,priorAccount,owner,utc,newAccount,vaultChanged);
        ApplyItems(native,account,owner,ids,changes);
        foreach(long deleted in previous.Keys)
        {
            long id=ids[deleted];
            native.Execute("DELETE FROM native_item_daily WHERE scope=0 AND holder=@p0",id);
            native.Execute("DELETE FROM s9a1_roster WHERE local_id=@p0",deleted);
            native.Execute("DELETE FROM character WHERE id=@p0 AND account_id=@p1",id,owner);
        }
    }

    private static Account ReadAccount(SqliteDataReader r)
        =>new(r.GetString(0),r.GetInt64(1),r.GetInt64(2),r.GetInt32(3),r.GetInt64(4),r.GetInt64(5));

    private static void Rename(Database db,long id,string oldName,string name)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        byte[] wire=Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback).GetBytes(name);
        if(wire.Length is <1 or >30||db.Value("SELECT name FROM character WHERE id=@p0",id) as string!=oldName)
            throw new InvalidDataException("成品角色名称发生变化或超过编码长度。");
        db.Execute("UPDATE character SET name=@p1,name_key=@p2,wire_name=@p3 WHERE id=@p0",
            id,name,name.ToUpperInvariant(),wire);
    }

    private static void ApplyWallet(Database db,Account account,Account? prior,long owner,string utc,bool seed,bool vaultChanged)
    {
        if(seed||prior!=null&&account.Cera!=prior.Cera)
            db.Execute("""
                INSERT INTO native_cash_wallet(account_id,cash) VALUES(@p0,@p1)
                ON CONFLICT(account_id) DO UPDATE SET cash=excluded.cash WHERE cash<>excluded.cash
                """,owner,account.Cera);
        if(seed||prior!=null&&(account.Mileage!=prior.Mileage||account.EventCera!=prior.EventCera))
            db.Execute("""
                INSERT INTO native_cash_points(account_id,points,event_points) VALUES(@p0,@p1,@p2)
                ON CONFLICT(account_id) DO UPDATE SET points=excluded.points,event_points=excluded.event_points
                WHERE points<>excluded.points OR event_points<>excluded.event_points
                """,owner,account.Mileage,account.EventCera);
        if(!seed&&!vaultChanged&&(prior==null||account.Capacity==prior.Capacity&&account.Money==prior.Money))return;
        if(account.Capacity==0&&account.Money==0&&!vaultChanged&&prior is null)return;
        if(account.Capacity is <1 or >240)throw new InvalidDataException("成品金库仅支持 1 到 240 格。");
        db.Execute("""
            INSERT INTO native_account_vault(account_id,capacity,money,revision,updated_utc) VALUES(@p0,@p1,@p2,1,@p3)
            ON CONFLICT(account_id) DO UPDATE SET capacity=excluded.capacity,money=excluded.money,
                revision=revision+1,updated_utc=excluded.updated_utc
            """,owner,account.Capacity,account.Money,utc);
    }
}
