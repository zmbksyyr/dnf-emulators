using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

// SQL identifiers and row ownership are exclusively from the server's schema and rules.
// The browser transports a compressed opaque payload: no rounding of Int64 mail/CID values.
internal sealed partial class GmRoleArchive(SqliteConnection db,SqliteTransaction tx)
{
    internal const int MaxFile=18*1024*1024, MaxData=128*1024*1024;
    internal static readonly string[] Personal=["profile","skills","quests","wallet","gear","bag","storage","avatar","pet","mail","dungeon","extra"];
    internal static readonly string[] Shared=["vault","materials","cash","adventure","common"];
    internal sealed record Pack(int Version,string[] Groups,Role[] Roles,Block Account);
    internal sealed record Role(string Name,int Job,int Level,long Local,long Native,Block Data);
    internal sealed class Block
    {
        public long? SourceUid {get;init;}
        public JsonObject Fields {get;init;}=new();
        public JsonObject Gameplay {get;init;}=new();
        public LocalRewardReceipt[] Quotas {get;set;}=[];
        public Dictionary<string,List<JsonObject>> Tables {get;init;}=new();
    }
    private sealed record Owner(string Account,long Uid,long Local=0,long Cid=0);
    private sealed record Table(string Group,string Name,string Owner="character_id",string Filter="1")
    {
        public string Key=>Group+":"+Name;
        public object Id(Owner o)=>Owner switch {
            "account"=>o.Account,"account_id"=>o.Uid,"holder" when Shared.Contains(Group)=>o.Uid,
            _ when Name.StartsWith("s9a1_local_",StringComparison.Ordinal)=>o.Local,_=>o.Cid};
    }
    private const string Items="s9a1_local_item_assets",Weapons="s9a1_local_weapon_assets";
    private const string LocalRoles="s9a1_local_entry_characters",LocalAccounts="s9a1_local_entry_accounts";
    private static readonly Table[] Rules=BuildRules();
    private static Table[] BuildRules()
    {
        List<Table> rules=[];
        void Add(string group,string names,string key="character_id",string filter="1")
        {
            foreach(string name in names.Split(' ',StringSplitOptions.RemoveEmptyEntries))rules.Add(new(group,name,key,filter));
        }
        Add("profile","native_progress native_position native_previous_town native_advancement native_adventure_high");
        Add("skills","native_skills s9a1_skill_points_v1");
        Add("quests","native_quests");
        Add("wallet","native_inventory");
        Add("storage","native_storage");
        Add("avatar","native_cash_avatar_period native_skin_weapon_card native_skin_weapon_owned native_cash_skin_owned");
        Add("pet","native_creature native_skin_pet_instance");
        Add("mail","native_mail");
        Add("dungeon","native_dungeon_fatigue native_black_diamond_fatigue native_dungeon_daily_reward_v2 native_dungeon_special_entry native_dungeon_legacy_count native_dungeon_ruby_week native_valley_progress native_dungeon_run native_dungeon_clear");
        Add("dungeon","native_creature_clear native_dungeon_special_claim native_quest_item_passive_claim native_night_revelation_entry native_night_revelation_reward native_week_dungeon_entry native_valley_entry native_valley_reward native_fatigue_recovery");
        Add("dungeon","native_raid2_run native_raid2_phase_reward native_raid3_run native_raid3_phase_reward native_wiring_raid_clear");
        Add("dungeon","native_black1_run native_black1_entry native_black1_reward native_oculus_run native_oculus_entry native_oculus_reward native_exile_run native_exile_entry native_exile_reward native_evildomwar_run native_evildomwar_entry");
        Add("extra","native_npc_favor native_wedding_member native_wedding_healing");
        Add("bag","native_weiyang_compass");
        const string skillDocs="('skill_style','skill_point_bonus')";
        Add("skills","native_character_doc","character_id","domain IN "+skillDocs);
        Add("extra","native_character_doc","character_id","domain NOT IN "+skillDocs);
        foreach(var (group,lists) in new[]{("gear","3"),("bag","0,38,46,47,48,255"),("storage","2"),("avatar","1"),("pet","4,5,6,7")})
        {
            if(group is "gear" or "bag" or "storage" or "pet")
                Add(group,Items+" "+Weapons,"character_id",$"location IN ({lists})");
            string container=group=="bag"?"list NOT IN (1,2,3,4,5,6,7)":$"list IN ({lists})";
            Add(group,"native_item native_item_growth native_item_protection native_item_origin native_talisman_instance native_weiyang_instance",
                "character_id",container);
            Add(group,"native_item_daily","holder","scope=0 AND "+container);
        }
        Add("vault","native_account_vault native_account_vault_item","account_id");
        Add("vault",Items+" "+Weapons,"account","character_id IS NULL AND location=12");
        Add("vault","native_item_daily","holder","scope=1");
        Add("materials","native_account_common_item native_crystal_warehouse native_soul_warehouse native_epic_piece","account_id");
        Add("materials",Items+" "+Weapons,"account","character_id IS NULL AND location<>12");
        Add("materials","s9a1_local_shared_material_assets","account");
        Add("materials","native_item_daily","holder","scope=2");
        Add("cash","native_cash_wallet native_cash_points native_black_diamond native_premium","account_id");
        Add("cash","s9a1_local_account_premium s9a1_local_cash_purchases","account");
        Add("adventure","native_adventure_account native_adventure_growth_capsule native_adventure_challenge","account_id");
        Add("adventure","native_account_doc","account_id","domain LIKE 'adventure_%'");
        Add("common","native_account_doc","account_id","domain NOT LIKE 'adventure_%'");
        Add("common","native_auction_favorite native_story_book native_account_quest","account_id");
        Add("common","native_cash_skin_owned","account_id","character_id=0");
        Add("common","s9a1_local_account_battle_pass s9a1_local_account_character_services","account");
        return [..rules];
    }
    private static readonly Dictionary<string,string[]> Columns=new()
    {
        ["profile"]="name job level created stats_json resource_hash town area x y direction state wire_tail return_town return_area return_x return_y return_direction".Split(),
        ["wallet"]=["gold","coin"],["bag"]=["bag_expansion"],["storage"]=["personal_capacity","personal_capacity_100"],
        ["vault"]=["cargo_capacity","cargo_gold"],["cash"]=["cera","event_cera","mileage"],
        ["common"]=["game_options","treasure_gauge","unique_avatar_gauge","character_slot_expansion","hotkeys"]
    };
    private static string Category(string field)=>field switch
    {
        "Progression" or "Initialized" or "ClassReplacementCount" or "Tutorial"=>"profile",
        "Skills" or "DuelSkills" or "CommandLocks" or "SkillCommands" or "SkillStyles"=>"skills",
        "Quests" or "QuestTicketCooldowns"=>"quests",
        "Mailbox" or "MailSendQuota"=>"mail",
        "GoldExpansion"=>"wallet",
        "AuraSkinUnlocked" or "AvatarPresets"=>"avatar","PetSkinUnlocked"=>"pet",
        "FatigueItemUses"=>"dungeon",
        "SharedMaterialImports"=>"extra",
        _=>"extra"
    };

    // Quotas are durable gameplay counters; unrelated operations and login/GM replay
    // receipts are scoped to the old owner and must not be replayable on another one.
    private static bool IsQuota(string key)=>key.Split(':',2)[0] is
        "siroco" or "ozma-normal" or "crow-entry" or "crow-card" or "crow-restore" or "evildom-entry"
        or "evildom-credit" or "exile-entry" or "exile-entry-ticket" or "exile-card" or "exile-card-ticket"
        or "exile-boss" or "exile-boss-ticket" or "oculus-entry" or "oculus-boss-reward" or "rift-entry"
        or "dungeon-special" or "dungeon-special-credit" or "weiyang-entry" or "wisdom-entry" or "grave-entry" or "grave-clear";

    private SqliteCommand Query(string sql,params object[] args)
    {
        var cmd=db.CreateCommand();cmd.Transaction=tx;cmd.CommandText=sql;
        for(int i=0;i<args.Length;i++)cmd.Parameters.AddWithValue("@p"+i,args[i]);
        return cmd;
    }
    private object? Value(string sql,params object[] args)
    {using var cmd=Query(sql,args);return cmd.ExecuteScalar();}
    private int Execute(string sql,params object[] args)
    {using var cmd=Query(sql,args);return cmd.ExecuteNonQuery();}
    private List<JsonObject> Read(string sql,params object[] args)
    {
        using var cmd=Query(sql,args);using var reader=cmd.ExecuteReader();
        var result=new List<JsonObject>();
        while(reader.Read())
        {
            var row=new JsonObject();
            for(int i=0;i<reader.FieldCount;i++)
                row[reader.GetName(i)]=reader.GetValue(i) switch
                {
                    DBNull=>null,long n=>n,string s=>s,byte[] b=>new JsonObject {["blob"]=Convert.ToBase64String(b)},
                    _=>throw new InvalidDataException("有不支持的存档字段。")
                };
            result.Add(row);
        }
        return result;
    }
    private static object SqlValue(JsonNode? n)=>n switch
    {
        null=>DBNull.Value,JsonObject o=>Convert.FromBase64String(o["blob"]!.GetValue<string>()),
        JsonValue v when v.TryGetValue<long>(out long number)=>number,
        _=>n.GetValue<string>()
    };
    private Owner Account(string key)
    {
        if(Value("SELECT native_id FROM s9a1_accounts WHERE local_key=@p0",key) is not long uid)
            throw new InvalidDataException("目标账号不存在。");
        return new(key,uid);
    }
    internal static void CheckGroups(string[] groups)
    {
        if(groups.Length==0||groups.Except(Personal.Concat(Shared)).Any()||groups.Distinct().Count()!=groups.Length)
            throw new InvalidDataException("请选择有效的数据分类。");
    }
    internal Pack Capture(string key,long local,string[] groups)
    {
        CheckGroups(groups);
        var owner=Account(key);
        var rows=Read("""
            SELECT l.id,l.name,l.job,l.level,r.native_id FROM s9a1_local_entry_characters l
            JOIN s9a1_roster r ON l.id=r.local_id JOIN character c ON c.id=r.native_id AND c.creation_id=r.creation_id
            JOIN s9a1_accounts a ON a.native_id=c.account_id AND a.local_key=l.account
            WHERE l.account=@p0 AND (@p1=0 OR l.id=@p1) ORDER BY l.storage_slot
            """,key,local);
        if(rows.Count==0||local==0&&rows.Count!=(long)Value($"SELECT count(*) FROM {LocalRoles} WHERE account=@p0",key)!)
            throw new InvalidDataException("未找到角色或角色映射不完整。");
        var roles=new List<Role>();
        foreach(var row in rows)
        {
            var role=owner with {Local=(long)row["id"]!,Cid=(long)row["native_id"]!};
            roles.Add(new((string)row["name"]!,(int)(long)row["job"]!,(int)(long)row["level"]!,role.Local,role.Cid,
                CaptureBlock(role,groups.Intersect(Personal).ToArray())));
        }
        return new(1,groups,[..roles],CaptureBlock(owner,groups.Intersect(Shared).ToArray()));
    }
    private Block CaptureBlock(Owner owner,string[] groups)
    {
        var block=new Block{SourceUid=owner.Local==0?owner.Uid:null};
        if(groups.Length==0)return block;
        bool shared=owner.Local==0;
        var current=Read(shared?$"SELECT * FROM {LocalAccounts} WHERE account=@p0":$"SELECT * FROM {LocalRoles} WHERE id=@p0",
            shared?owner.Account:owner.Local).Single();
        foreach(var name in groups.SelectMany(g=>Columns.GetValueOrDefault(g,[])))
            block.Fields[name]=current[name]?.DeepClone();
        if(!shared)
        {
            var game=JsonNode.Parse((string)current["gameplay_json"]!)!.AsObject();
            if(groups.Contains("dungeon"))
                block.Quotas=LocalReceiptEditor.Read(db,tx,owner.Local).Receipts.Values.Where(r=>IsQuota(r.Key)).ToArray();
            if(groups.Contains("extra"))
                block.Tables["social"]=Read("""
                    SELECT s.kind,s.target_id,s.created,t.name_key FROM s9a1_local_character_social s
                    JOIN s9a1_local_entry_characters t ON t.id=s.target_id WHERE s.owner_id=@p0
                    """,owner.Local);
            if(groups.Contains("mail"))
                block.Tables["weiyangMail"]=Read("""
                    SELECT w.* FROM native_weiyang_mail_instance w JOIN native_mail m ON m.id=w.mail_id
                    WHERE m.character_id=@p0
                    """,owner.Cid);
            if(game["Progression"] is JsonObject progress)
                foreach(string key in new[]{"Sp","Tp","Fatigue","FatigueLimit","FatigueDay"})
                    if(groups.Contains(key is "Sp" or "Tp"?"skills":"dungeon"))
                        block.Fields[key]=progress[key]?.DeepClone();
            foreach(var (name,node) in game)
                if(name!="SpecialAssets"&&groups.Contains(Category(name)))block.Gameplay[name]=node?.DeepClone();
            if(game["SpecialAssets"] is JsonObject special&&(groups.Contains("avatar")||groups.Contains("pet")))
            {
                var copy=new JsonObject();
                foreach(var (name,node) in special)
                    if(name!="Items"&&groups.Contains(name=="TownDisplay"?"pet":"avatar"))copy[name]=node?.DeepClone();
                copy["Items"]=new JsonArray(special["Items"]!.AsArray().Where(x=>groups.Contains(x!["Avatar"]!=null?"avatar":"pet"))
                    .Select(x=>x!.DeepClone()).ToArray());
                block.Gameplay["SpecialAssets"]=copy;
            }
        }
        foreach(var rule in Rules.Where(t=>groups.Contains(t.Group)))
            block.Tables[rule.Key]=Read($"SELECT * FROM {rule.Name} WHERE {rule.Owner}=@p0 AND {rule.Filter}",rule.Id(owner));
        return block;
    }

    internal static byte[] Encode(Pack pack)
    {
        byte[] data=JsonSerializer.SerializeToUtf8Bytes(pack);
        if(data.Length>MaxData)throw new InvalidDataException("数据过大，请按角色分别导出。");
        using var output=new MemoryStream();
        using(var gzip=new GZipStream(output,CompressionLevel.Fastest,true))gzip.Write(data);
        if(output.Length>MaxFile)throw new InvalidDataException("备份过大，请按角色分别导出。");
        return output.ToArray();
    }
    internal static Pack Decode(byte[] bytes)
    {
        if(bytes.Length>MaxFile)throw new InvalidDataException("备份过大。");
        using var gzip=new GZipStream(new MemoryStream(bytes),CompressionMode.Decompress);
        using var data=new MemoryStream();
        byte[] buffer=new byte[65536];int len;
        while((len=gzip.Read(buffer))>0)
        {
            if(data.Length+len>MaxData)throw new InvalidDataException("备份解压后过大。");
            data.Write(buffer,0,len);
        }
        var pack=JsonSerializer.Deserialize<Pack>(data.GetBuffer().AsSpan(0,(int)data.Length));
        if(pack is not {Version:1,Roles.Length:>0 and <=100,Groups:not null,Account:not null}
            ||pack.Roles.Any(r=>r==null||r.Data==null||!LocalEntryRules.ValidName(r.Name)||r.Job is <0 or >15))
            throw new InvalidDataException("不是有效的同版角色备份。");
        CheckGroups(pack.Groups);
        return pack;
    }
}
