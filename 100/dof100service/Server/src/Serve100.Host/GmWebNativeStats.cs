using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

public sealed partial class GmWebService
{
    private static object? ChangeStatistics(SqliteConnection db,SqliteTransaction tx,Identity i,long local,string route,JsonElement input)
    {
        if(route is not ("set-sp" or "set-tp"))return null;
        long value=Number(input,"value",-1);
        if(value is <0 or >ushort.MaxValue)throw new InvalidDataException("技能点数超出范围。");
        string now=DateTimeOffset.UtcNow.ToString("O",CultureInfo.InvariantCulture);
        using var read=Command(db,tx,"SELECT gameplay_json FROM s9a1_local_entry_characters WHERE id=@p0",local);
        var progress=JsonNode.Parse((string)read.ExecuteScalar()!)!["Progression"]!.AsObject();
        var bonus=PlayerDoc(db,tx,i.Cid,"skill_point_bonus");
        bool tp=route=="set-tp";string key=tp?"Tp":"Sp";
        long old=bonus[key]?.GetValue<long>()??0;
        long left=progress[key]?.GetValue<long>()??0;
        long next=tp?value:checked(old+value-left);
        long delta=checked(next-old);
        if(next is <0 or >65535||left+delta is <0 or >65535)throw new InvalidDataException("当前配点无法满足目标数值。");
        using var level=Command(db,tx,"SELECT level FROM native_progress WHERE character_id=@p0",i.Cid);
        if(tp&&Convert.ToInt64(level.ExecuteScalar())<50)throw new InvalidDataException("尚未解锁 TP。");
        bonus["Sp"]??=0;bonus["Tp"]??=0;bonus[key]=next;
        string payload=bonus.ToJsonString();
        using var put=Command(db,tx,"""
            INSERT INTO native_character_doc(character_id,domain,payload,updated_utc)
            VALUES(@p0,'skill_point_bonus',@p1,@p2)
            ON CONFLICT(character_id,domain) DO UPDATE SET payload=excluded.payload,updated_utc=excluded.updated_utc
            """,i.Cid,payload,now);
        put.ExecuteNonQuery();
        // Keep the precise native/local bridge when the original sidecar still matches.
        using var update=Command(db,tx,"""
            UPDATE s9a1_skill_points_v1
            SET sp=sp+@p1,tp=tp+@p2,other_sp=other_sp+@p1,other_tp=other_tp+@p2,bonus_json=@p3
            WHERE character_id=@p0 AND sp=@p4 AND tp=@p5
              AND skills_json=(SELECT state_json FROM native_skills WHERE character_id=@p0)
              AND level=(SELECT level FROM native_progress WHERE character_id=@p0)
              AND experience=(SELECT experience FROM native_progress WHERE character_id=@p0)
            """,i.Cid,tp?0:delta,tp?delta:0,payload,progress["Sp"]?.GetValue<int>()??0,progress["Tp"]?.GetValue<int>()??0);
        update.ExecuteNonQuery();
        return new {message=tp?$"TP 加成已设置为 {value}。":$"当前可用 SP 已设置为 {value}。"};
    }

    private string? AdvancementIssue(SqliteConnection db,SqliteTransaction tx,long cid)
    {
        // Native saves can contain active quests not imported into the local projection.
        using var active=Command(db,tx,"SELECT state_json FROM native_quests WHERE character_id=@p0",cid);
        if(active.ExecuteScalar() is not string json)return "无法读取角色任务，请刷新后重试。";
        using var doc=JsonDocument.Parse(json);
        return LocalGmAdvancement.QuestIssue(doc.RootElement.GetProperty("Active").EnumerateArray()
            .Select(q=>q.GetProperty("Id").GetUInt16()),quests);
    }

    private object ChangeAdvancement(SqliteConnection db,SqliteTransaction tx,Identity i,long local,JsonElement input)
    {
        if(!CanChangeAdvancement)throw new NotSupportedException();
        if(AdvancementIssue(db,tx,i.Cid) is {} issue)throw new InvalidDataException(issue);
        long branch=Number(input,"value",-1),stage=Number(input,"slot",-1);
        var bonus=PlayerDoc(db,tx,i.Cid,"skill_point_bonus");
        NativeSaveExport.ChangeAdvancement(db,tx,local,i.Cid,branch,stage,skillCatalog!,growthCatalog!,
            (int?)bonus["Sp"]??0,(int?)bonus["Tp"]??0);
        string[] stages=["未觉醒","一次觉醒","二次觉醒","三次觉醒"];
        return new {branch,awakening=stage,message=$"已保存转职分支 {branch}（{stages[stage]}），技能已重置。"};
    }

    private object NativeProgress(CharacterRow row,object initial)
    {
        using var db=Open();using var tx=db.BeginTransaction(deferred:true);
        var i=Identify(db,tx,row.Id);
        var view=ObjectOf(initial);
        var bonus=PlayerDoc(db,tx,i.Cid,"skill_point_bonus");
        int mask=(int?)PlayerDoc(db,tx,i.Cid,"equipment_slot_mask")["Value"]??0;
        var slots=LocalQuestState.Empty;
        if(row.Level<90)
        {
            using var profile=JsonDocument.Parse(row.Gameplay);
            if(TryGet(profile.RootElement,"Quests",out var quests)&&quests.ValueKind==JsonValueKind.Object)
                slots=quests.Deserialize<LocalQuestState>()??LocalQuestState.Empty;
        }
        mask|=LocalEquipmentSlotRules.UnlockMask(row.Level,slots,mask);
        int sp=(int?)view["sp"]??0,tp=(int?)view["tp"]??0;
        int spBonus=(int?)bonus["Sp"]??0,tpBonus=(int?)bonus["Tp"]??0;
        int grow=(int?)view["growType"]??0;
        DescribeTarget(view,row.Id,i);
        view["name"]=row.Name;view["classId"]=row.Job;
        view["editable"]=true;view["maximumLevel"]=100;
        view["branch"]=grow&15;view["awakening"]=grow>>4;
        view["growType"]=grow&15;view["subGrowType"]=grow>>4;
        if(CanChangeAdvancement)
        {
            view["branches"]=JsonSerializer.SerializeToNode(skillCatalog!.AdvancementBranches(checked((byte)row.Job)),Json);
            view["growIssue"]=AdvancementIssue(db,tx,i.Cid)??"";
        }
        view["specialSlotFlags"]=mask;view["equipmentSlotMask"]=mask;
        view["specialSlots"]=JsonSerializer.SerializeToNode(new{support=(mask&1)!=0,magicStone=(mask&2)!=0,earring=(mask&16)!=0});
        view["bonusSp"]=spBonus;view["bonusTp"]=tpBonus;
        view["minimumRemainingSp"]=Math.Max(0,sp-spBonus);
        view["minimumBonusTp"]=Math.Max(0,tpBonus-tp);view["maximumBonusTp"]=Math.Min(65535,65535-tp+tpBonus);
        view["pvp"]=JsonSerializer.SerializeToNode(GmNativeCharacter.Pvp(db,tx,i.Cid,i.Uid),Json);
        using var q=Command(db,tx,"SELECT until_utc FROM native_black_diamond WHERE account_id=@p0",i.Uid);
        long until=q.ExecuteScalar() is long value?value:0;
        view["blackDiamondUntil"]=until;
        view["blackDiamondActive"]=until>DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return view;
    }
    private object QuestCatalog(CharacterRow row,List<(int Id,object Row)> values,JsonElement listing)
    {
        var states=values.DistinctBy(x=>x.Id).ToDictionary(x=>x.Id,x=>ObjectOf(x.Row)["status"]!.GetValue<string>());
        var rows=new List<object>();
        foreach(var raw in listing.EnumerateArray())
        {
            int id=raw.GetProperty("questId").GetInt32();
            string status=states.GetValueOrDefault(id,"available");
            var q=ObjectOf(raw);
            q["state"]=status;q["status"]=status;q["accountRecorded"]=false;
            q["gmReady"]=status=="ready";
            if(status=="ready")q["trigger"]=0;
            rows.Add(q);states.Remove(id);
        }
        rows.AddRange(values.Where(x=>states.ContainsKey(x.Id)).Select(x=>x.Row));
        bool editable=operators.CanEditQuests(row.Account,(ushort)row.Id);
        return new {revision=row.Revision.ToString(CultureInfo.InvariantCulture),canEdit=editable,editable,total=rows.Count,
            active=values.Count(x=>ObjectOf(x.Row)["status"]?.ToString() is "active" or "ready"),completed=values.Count(x=>ObjectOf(x.Row)["status"]?.ToString()=="completed"),quests=rows};
    }
}
