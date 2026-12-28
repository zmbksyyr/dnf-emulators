using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

internal sealed partial class GmRoleArchive
{
    private readonly Dictionary<Guid,Guid> identities=new();
    private readonly Dictionary<string,string> runs=new();
    private readonly Dictionary<string,string[]> schema=new();
    private readonly Dictionary<long,long> newCids=new();
    private readonly Dictionary<long,long> newIds=new();
    private readonly Dictionary<long,long> mailIds=new();

    internal long[] Apply(string key,long local,Pack pack,int index,string[] groups)
    {
        CheckGroups(groups);
        if(groups.Except(pack.Groups).Any())throw new InvalidDataException("缺少备份分类。");
        string[] shared=groups.Intersect(Shared).ToArray(),personal=groups.Intersect(Personal).ToArray();
        var account=Account(key);
        // Inserting native_progress awards adventure XP and growth capsules via triggers.
        // Reapply that pair once, even when adventure was explicitly left unchecked.
        var adventure=personal.Contains("profile")&&!shared.Contains("adventure")
            ?CaptureBlock(account,["adventure"]):null;
        if(shared.Length>0)
        {
            Update(LocalAccounts,"account",key,SelectedFields(pack.Account,shared));
        }
        if(personal.Length==0)
        {
            RestoreTables(account,pack.Account,shared);
            return [];
        }
        if(local!=0&&index<0)throw new InvalidDataException("覆盖仅允许一个角色。");
        if(local==0&&Personal.Except(personal).Any())throw new InvalidDataException("新增角色需要完整的个人分类。部分备份请覆盖到已有角色。");
        if(personal.Contains("profile")&&!personal.Contains("skills"))throw new InvalidDataException("恢复等级职业请同时选择技能加点。");
        var result=new List<long>();
        foreach(var role in index<0?pack.Roles:[pack.Roles[index]])
        {
            var fields=SelectedFields(role.Data,personal);
            bool profile=personal.Contains("profile");
            if(profile&&((long)fields["job"]! !=role.Job||(long)fields["level"]! !=role.Level||(string)fields["name"]! !=role.Name))
                throw new InvalidDataException("备份角色信息与预览不一致。");
            long cid=0;
            if(local!=0)
            {
                if(Value($"""
                    SELECT r.native_id FROM {LocalRoles} l JOIN s9a1_roster r ON r.local_id=l.id
                    WHERE l.id=@p0 AND l.account=@p1
                    """,local,key) is not long mapped)throw new InvalidDataException("角色已变更。");
                cid=mapped;
                var job=Value($"SELECT job FROM {LocalRoles} WHERE id=@p0",local);
                if((long)job! !=role.Job&&(!profile&&personal.Contains("skills")||profile&&Personal.Except(personal).Any()))
                    throw new InvalidDataException("跨职业换角请勾选全部个人分类，不能单独替换不同职业的技能。");
            }
            string name=profile?AvailableName(role.Name,cid):role.Name;
            if(profile){fields["name"]=name;fields["name_key"]=LocalEntryRules.NameKey(name);}
            var game=MergeGameplay(local,role.Data,personal);
            fields["gameplay_json"]=game.ToJsonString();
            long target=local;
            if(local==0)
            {
                var occupied=Read($"SELECT storage_slot FROM {LocalRoles} WHERE account=@p0",key)
                    .Select(r=>(int)(long)r["storage_slot"]!).ToHashSet();
                int cap=Math.Min(68,LocalCharacterSlots.BaseCapacity+(int)(long)Value(
                    $"SELECT character_slot_expansion FROM {LocalAccounts} WHERE account=@p0",key)!);
                int slot=Enumerable.Range(0,cap).FirstOrDefault(s=>!occupied.Contains(s),-1);
                if(slot<0)throw new InvalidDataException("账号角色槽位不足。");
                fields["account"]=key;fields["storage_slot"]=(long)slot;fields["revision"]=1L;
                Insert(LocalRoles,fields,fields.Select(x=>x.Key).ToArray());
                target=(long)Value("SELECT last_insert_rowid()")!;
                string creation=Guid.NewGuid().ToString("N");
                var (wire,body)=Creation(name,role.Job,game);
                Execute("""
                    INSERT INTO character(account_id,slot,name,name_key,wire_name,job,creation_id,creation_body)
                    VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7)
                    """,account.Uid,slot,name,name.ToUpperInvariant(),wire,role.Job,creation,body);
                cid=(long)Value("SELECT last_insert_rowid()")!;
                Execute("INSERT INTO s9a1_roster(local_id,native_id,creation_id) VALUES(@p0,@p1,@p2)",target,cid,creation);
            }
            else
            {
                Update(LocalRoles,"id",target,fields,",revision=revision+1");
                if(profile)
                {
                    var (wire,body)=Creation(name,role.Job,game);
                    Execute("UPDATE character SET name=@p0,name_key=@p1,wire_name=@p2,job=@p3,creation_body=@p4 WHERE id=@p5",
                        name,name.ToUpperInvariant(),wire,role.Job,body,cid);
                }
            }
            newIds.Add(role.Local,target);
            newCids.Add(role.Native,cid);
            RestoreTables(account with {Local=target,Cid=cid},role.Data,personal);
            if(personal.Contains("mail"))RestoreMailDetails(role.Data);
            if(personal.Contains("dungeon"))
            {
                var snapshot=LocalReceiptEditor.Read(db,tx,target);
                var receipts=snapshot.Receipts.RemoveRange(snapshot.Receipts.Keys.Where(IsQuota));
                long revision=snapshot.Revision;
                foreach(var receipt in role.Data.Quotas)
                {
                    if(!IsQuota(receipt.Key)||receipt.Revision<0||receipt.Revision>=long.MaxValue-1)
                        throw new InvalidDataException("副本次数凭证无效。");
                    receipts=receipts.Add(receipt.Key,receipt);
                    revision=Math.Max(revision,receipt.Revision+1);
                }
                LocalReceiptEditor.Write(db,tx,snapshot,snapshot with {Receipts=receipts,Revision=revision});
            }
            result.Add(target);
        }
        if(personal.Contains("extra"))
            foreach(var role in pack.Roles.Where(r=>newIds.ContainsKey(r.Local)))RestoreSocial(role);
        RestoreTables(account,pack.Account,shared);
        if(adventure!=null)RestoreTables(account,adventure,["adventure"],restoreTriggersOnly:true);
        return [..result];
    }

    private void RestoreSocial(Role role)
    {
        long id=newIds[role.Local];
        Execute("DELETE FROM s9a1_local_character_social WHERE owner_id=@p0",id);
        foreach(var row in role.Data.Tables["social"])
        {
            // A foreign server's numeric target may be an entirely different person.
            long target=newIds.GetValueOrDefault((long)row["target_id"]!);
            if(target==0&&Value($"SELECT id FROM {LocalRoles} WHERE name_key=@p0",SqlValue(row["name_key"])) is long found)
                target=found;
            if(target>0&&target!=id)
                Execute("INSERT INTO s9a1_local_character_social(owner_id,kind,target_id,created) VALUES(@p0,@p1,@p2,@p3)",
                    id,SqlValue(row["kind"]),target,SqlValue(row["created"]));
        }
    }
    private void RestoreMailDetails(Block block)
    {
        foreach(var row in block.Tables["weiyangMail"])
        {
            row["mail_id"]=mailIds[(long)row["mail_id"]!];
            row["identity"]=NewId((string)row["identity"]!);
            Insert("native_weiyang_mail_instance",row,["mail_id","core","identity","origin","expires","fingerprint","pending","trade_consumed"]);
        }
    }

    private static IEnumerable<string> NameCandidates(string source,int maximumBytes)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding=Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
        for(int i=0;i<=65535;i++)
        {
            string prefix=i==0?"":i+"_";
            int len=source.Length;
            while(len>0&&prefix.Length+encoding.GetByteCount(source,0,len)>maximumBytes)
                len-=char.IsLowSurrogate(source[len-1])?2:1;
            yield return prefix+source[..len];
        }
    }
    private string AvailableName(string source,long cid)
    {
        foreach(string candidate in NameCandidates(source,30))
        {
            if(LocalEntryRules.ValidName(candidate)&&Value("""
                SELECT 1 FROM character WHERE id<>@p0 AND (name_key=@p1 OR name=@p2 COLLATE NOCASE)
                UNION ALL SELECT 1 FROM s9a1_local_name_reservations WHERE name_key=@p3 AND expires_at>unixepoch()
                """,cid,candidate.ToUpperInvariant(),candidate,LocalEntryRules.NameKey(candidate))==null)return candidate;
        }
        throw new InvalidDataException("无法分配唯一角色名。");
    }
    private string AvailableAdventureName(string source,long uid)
    {
        if(!LocalAdventureName.Named(source))return source;
        foreach(string candidate in NameCandidates(source,LocalAdventureName.MaximumBytes))
            if(LocalAdventureName.Valid(candidate)&&Value("""
                SELECT 1 FROM native_adventure_account WHERE name=@p0 COLLATE NOCASE AND account_id<>@p1
                """,candidate,uid)==null)return candidate;
        throw new InvalidDataException("无法分配唯一冒险团名。");
    }
    private static (byte[],byte[]) Creation(string name,int job,JsonObject game)
    {
        byte[] wire=Encoding.GetEncoding(54936).GetBytes(name),body=new byte[17+wire.Length];
        body[0]=(byte)job;BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(1),wire.Length);wire.CopyTo(body,5);
        body[^6]=255;body[^4]=(byte)(((int?)game["Progression"]?["GrowType"]??0)&15);
        return(wire,body);
    }
    private JsonObject MergeGameplay(long id,Block block,string[] groups)
    {
        var game=id==0?new JsonObject():JsonNode.Parse((string)Value($"SELECT gameplay_json FROM {LocalRoles} WHERE id=@p0",id)!)!.AsObject();
        var beforeProgress=game["Progression"] as JsonObject;
        foreach(string k in game.Select(x=>x.Key).Where(k=>k!="SpecialAssets"&&groups.Contains(Category(k))).ToArray())game.Remove(k);
        foreach(var (k,v) in block.Gameplay)
        {
            if(k=="SpecialAssets"||!groups.Contains(Category(k)))continue;
            var item=v?.DeepClone();
            if(item!=null)Rekey(item);
            game[k]=item;
        }
        if(game["Progression"] is JsonObject progress)
            foreach(string key in new[]{"Sp","Tp","Fatigue","FatigueLimit","FatigueDay"})
            {
                if(groups.Contains(key is "Sp" or "Tp"?"skills":"dungeon"))
                {
                    if(block.Fields[key]!=null)progress[key]=block.Fields[key]!.DeepClone();
                }
                else if(beforeProgress?[key]!=null)progress[key]=beforeProgress[key]!.DeepClone();
            }
        if(groups.Contains("avatar")||groups.Contains("pet"))
        {
            var to=game["SpecialAssets"] as JsonObject??new JsonObject();
            var from=block.Gameplay["SpecialAssets"] as JsonObject??new JsonObject();
            var list=new JsonArray();
            foreach(var (source,selected) in new[]{(to,false),(from,true)})
            {
                foreach(var row in source["Items"]?.AsArray()??new JsonArray())
                {
                    if(groups.Contains(row!["Avatar"]!=null?"avatar":"pet")!=selected)continue;
                    var item=row.DeepClone();
                    if(selected)
                    {
                        Rekey(item);
                        if(item["Pet"] is JsonObject pet)
                        {
                            var serial=(long)Value("UPDATE s9a1_local_asset_sequences SET next=next+1 WHERE name='pet_serial' RETURNING next-1")!;
                            pet["NativeSerial"]=serial;
                        }
                    }
                    list.Add(item);
                }
            }
            to["Items"]=list;
            foreach(var (key,category) in new[]{("AvatarExpansion","avatar"),("TownDisplay","pet")})
                if(groups.Contains(category))
                {
                    if(from.ContainsKey(key))to[key]=from[key]?.DeepClone();else to.Remove(key);
                }
            if(game["SpecialAssets"]==null)game["SpecialAssets"]=to;
        }
        return game;
    }
    private string NewId(string value)
    {
        if(!Guid.TryParse(value,out var old)||old==Guid.Empty)return value;
        if(!identities.TryGetValue(old,out var id))identities[old]=id=Guid.NewGuid();
        return id.ToString(value.Length==32?"N":"D");
    }
    private void Rekey(JsonNode node)
    {
        if(node is JsonObject o)
        {
            foreach(string key in o.Select(p=>p.Key).ToArray())
                if(key is "InstanceId" or "DetailId" or "AppearanceId"&&o[key] is JsonValue v)o[key]=NewId(v.GetValue<string>());
                else if(o[key] is JsonObject or JsonArray)Rekey(o[key]!);
        }
        else if(node is JsonArray a)foreach(var child in a)if(child is JsonObject or JsonArray)Rekey(child);
    }
    private static JsonObject SelectedFields(Block block,string[] groups)
    {
        var fields=new JsonObject();
        foreach(var key in groups.SelectMany(g=>Columns.GetValueOrDefault(g,[])))
        {
            if(!block.Fields.ContainsKey(key))throw new InvalidDataException("缺少必要的存档字段："+key);
            fields[key]=block.Fields[key]?.DeepClone();
        }
        return fields;
    }
    private void Update(string table,string key,object id,JsonObject fields,string extra="")
    {
        if(fields.Count==0)return;
        string set=string.Join(',',fields.Select((p,i)=>p.Key+"=@p"+(i+1)));
        if(Execute($"UPDATE {table} SET {set}{extra} WHERE {key}=@p0",[id,..fields.Select(p=>SqlValue(p.Value))])!=1)
            throw new InvalidDataException("找不到要修改的存档行。");
    }
    private void Insert(string table,JsonObject row,string[] columns)
    {
        string names=string.Join(',',columns.Select(c=>"\""+c+"\""));
        string values=string.Join(',',columns.Select((_,i)=>"@p"+i));
        Execute($"INSERT INTO {table}({names}) VALUES({values})",columns.Select(c=>SqlValue(row[c])).ToArray());
    }
    private void RestoreTables(Owner owner,Block block,string[] groups,bool restoreTriggersOnly=false)
    {
        var selected=Rules.Where(t=>groups.Contains(t.Group)&&(!restoreTriggersOnly||
            t.Name is "native_adventure_account" or "native_adventure_growth_capsule")).ToArray();
        // 冒险团好友和申请均是双向关系。跨号时不复制来源的单边记录，也不清掉目标原有关系。
        if(groups.Contains("common")&&block.Tables.TryGetValue("common:native_account_doc",out var documents)
            &&(block.SourceUid??(long?)documents.FirstOrDefault()?["account_id"])!=owner.Uid)
        {
            documents.RemoveAll(row=>(string?)row["domain"]=="s9a1_account_friends");
            int i=Array.FindIndex(selected,t=>t.Key=="common:native_account_doc");
            selected[i]=selected[i] with {Filter=selected[i].Filter+" AND domain<>'s9a1_account_friends'"};
        }
        foreach(var rule in selected.Reverse())
            Execute($"DELETE FROM {rule.Name} WHERE {rule.Owner}=@p0 AND {rule.Filter}",rule.Id(owner));
        foreach(var rule in selected)
        {
            if(rule.Name=="native_adventure_high")
                Execute("DELETE FROM native_adventure_high WHERE character_id=@p0",owner.Cid);
            if(!block.Tables.TryGetValue(rule.Key,out var rows))throw new InvalidDataException("备份缺少分类表："+rule.Name);
            if(rows.Count==0)continue;
            if(!schema.TryGetValue(rule.Name,out var columns))
            {
                using var cmd=Query($"SELECT * FROM {rule.Name} LIMIT 0");
                using var reader=cmd.ExecuteReader();
                schema[rule.Name]=columns=Enumerable.Range(0,reader.FieldCount).Select(reader.GetName).ToArray();
            }
            foreach(var row in rows)
            {
                if(row.Count!=columns.Length||!columns.All(row.ContainsKey))throw new InvalidDataException("存档版本不兼容："+rule.Name);
                if(row.ContainsKey("account"))row["account"]=owner.Account;
                if(row.ContainsKey("account_id"))row["account_id"]=owner.Uid;
                if(rule.Name=="native_adventure_account"&&!restoreTriggersOnly)
                    row["name"]=AvailableAdventureName((string)row["name"]!,owner.Uid);
                if(row.ContainsKey("owner"))row["owner"]=owner.Uid;
                if(row.ContainsKey("character_id"))
                    row["character_id"]=owner.Local==0
                        ?row["character_id"]==null?null:newCids.GetValueOrDefault((long)row["character_id"]!)
                        :rule.Name.StartsWith("s9a1_local_",StringComparison.Ordinal)?owner.Local:owner.Cid;
                if(rule.Name=="native_story_book"&&row["completed_character"]!=null)
                    row["completed_character"]=newCids.GetValueOrDefault((long)row["completed_character"]!);
                if(rule.Name=="native_account_doc"&&newCids.Count>0&&
                    (string?)row["domain"] is "raid_squad" or "adventure_expedition" or "adventure_arad")
                {
                    var doc=JsonNode.Parse((string)row["payload"]!)!;
                    MapReferences(doc);
                    row["payload"]=doc.ToJsonString();
                }
                if(rule.Owner=="holder")row["holder"]=(long)rule.Id(owner);
                foreach(var k in new[]{"instance_id","instance","identity"})
                    if(row[k]!=null)row[k]=NewId((string)row[k]!);
                long mail=0;
                if(rule.Name=="native_mail"){mail=(long)row["id"]!;row["id"]=null;row["request_id"]=Guid.NewGuid().ToString("N");}
                if(rule.Group=="dungeon")
                {
                    if(row.ContainsKey("local_key"))row["local_key"]=null;
                    foreach(string column in new[]{"id","run_id","raid_id","battle_id"})
                    {
                        if(row[column] is not JsonValue token||!token.TryGetValue<string>(out var run))continue;
                        if(!runs.TryGetValue(run,out var newRun))runs[run]=newRun=Guid.NewGuid().ToString("N");
                        row[column]=newRun;
                    }
                }
                Insert(rule.Name,row,columns);
                if(mail!=0)mailIds[mail]=(long)Value("SELECT last_insert_rowid()")!;
            }
            // A file cannot inject a shared item or another group through e.g. a bag row.
            if((long)Value($"SELECT count(*) FROM {rule.Name} WHERE {rule.Owner}=@p0 AND {rule.Filter}",rule.Id(owner))! !=rows.Count)
                throw new InvalidDataException("备份分类与所属容器不一致。");
        }
    }

    private void MapReferences(JsonNode node)
    {
        if(node is JsonObject obj)
        {
            foreach(var key in new[]{"CharacterId","Character"})
                if(obj[key] is JsonValue value&&value.TryGetValue<long>(out long cid)&&newCids.TryGetValue(cid,out var mapped))
                    obj[key]=mapped;
            foreach(var child in obj)if(child.Value!=null)MapReferences(child.Value);
        }
        else if(node is JsonArray array)foreach(var child in array)if(child!=null)MapReferences(child);
    }
}
