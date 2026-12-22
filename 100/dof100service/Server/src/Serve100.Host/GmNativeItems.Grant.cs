using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

internal static partial class GmNativeItems
{
    private static void RecordCollection(Store s)
    {
        const string domain="item_collection_history";
        string? previous=s.Scalar("SELECT payload FROM native_account_doc WHERE account_id=$a AND domain=$p0",domain) as string;
        List<uint> history;
        try
        {
            history=previous is null?[]:JsonSerializer.Deserialize<List<uint>>(previous)
                ??throw new InvalidDataException("收集记录格式无效。");
        }
        catch(JsonException ex){throw new InvalidDataException("无法解析账号收集记录，请检查存档。",ex);}
        var seen=history.ToHashSet();
        int size=history.Count;
        foreach(uint item in s.Rows("""
            SELECT template FROM native_item WHERE character_id=$c ORDER BY list,slot
            """,r=>checked((uint)r.GetInt64(0))))
            if(seen.Add(item))history.Add(item);
        if(size==history.Count)return;
        s.Execute("""
            INSERT INTO native_account_doc(account_id,domain,payload,updated_utc) VALUES($a,$p0,$p1,$p2)
            ON CONFLICT(account_id,domain) DO UPDATE SET payload=excluded.payload,updated_utc=excluded.updated_utc
            """,domain,JsonSerializer.Serialize(history),s.Stamp);
    }

    private static uint[] RequestedIds(JsonElement data,int max)
    {
        if(!data.TryGetProperty("itemIds",out var ids)||ids.ValueKind!=JsonValueKind.Array
            ||ids.GetArrayLength()<1||ids.GetArrayLength()>max
            ||data.TryGetProperty("value",out _)&&Number(data,"value",1,1)!=1)
            throw new InvalidDataException($"每次可发放 1 至 {max} 件，每项数量必须为 1。");
        return ids.EnumerateArray().Select(id=>id.ValueKind==JsonValueKind.Number&&id.TryGetUInt32(out uint item)&&item>0
            ?item:throw new InvalidDataException("物品编号无效。")).ToArray();
    }

    private static LocalItemTemplate Prepare(LocalPvfItemTemplates items,uint id)
    {
        if(items.GetGm(id) is null)items.PrepareGm(id);
        var template=items.GetGm(id)??throw new InvalidDataException("游戏服无法完整载入该物品模板，未发放。");
        if(template.DailyDeletion||template.WeeklyDeletionDay!=null||template.ResourceExpiration!=null||template.InitialSealed)
            throw new InvalidDataException("此物品需额外的到期或封装记录，不能直接发放。");
        return template;
    }

    private static int FreeSlot(Store s,int first,int last)
    {
        var taken=s.Rows("SELECT slot FROM native_item WHERE character_id=$c AND list=0",r=>r.GetInt32(0)).ToHashSet();
        for(int i=first;i<=last;i++)if(!taken.Contains(i))return i;
        throw new InvalidDataException("该背包页的基础槽位已满，请先清理。");
    }

    private static void AddItem(Store s,int list,int slot,uint id,int data)
    {
        if(s.Scalar("""
            SELECT 1 FROM native_item_growth WHERE character_id=$c AND list=$p0 AND slot=$p1
            UNION ALL SELECT 1 FROM native_item_protection WHERE character_id=$c AND list=$p0 AND slot=$p1
            UNION ALL SELECT 1 FROM native_item_origin WHERE character_id=$c AND list=$p0 AND slot=$p1
            UNION ALL SELECT 1 FROM native_item_daily WHERE scope=0 AND holder=$c AND list=$p0 AND slot=$p1
            """,list,slot)!=null)throw new InvalidDataException("目标槽位仍有附加属性，请先检查存档。");
        s.Execute("""
            INSERT INTO native_item(character_id,list,slot,template,data,durability) VALUES($c,$p0,$p1,$p2,$p3,0)
            """,list,slot,id,data);
    }

    private static string GiveEffect(Store s,JsonElement body,LocalPvfItemTemplates items)
    {
        uint id=RequestedIds(body,1)[0];
        if(GmNativeCatalog.Get("creature-effects") is not {ValueKind:JsonValueKind.Array} effects
            ||!effects.EnumerateArray().Any(e=>Number(e,"itemId")==id))
            throw new InvalidDataException("该物品不在本版永久宠物特效目录内。");
        var template=Prepare(items,id);
        if(template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65)
            throw new InvalidDataException("物品模板不是消耗品页的宠物特效。");
        AddItem(s,0,FreeSlot(s,65,Math.Min(96,(int)template.LastBagSlot)),id,1);
        RecordCollection(s);
        return "宠物特效已放入消耗品页。";
    }

    private static string GiveTitles(Store s,JsonElement body,LocalPvfItemTemplates items)
    {
        var ids=RequestedIds(body,9);
        foreach(uint id in ids)
        {
            var template=Prepare(items,id);
            if(template.Kind!=LocalItemKind.Equipment||template.WornSlot!=13||!template.WornSlotIsNative)
                throw new InvalidDataException("普通直发仅支持有明确装备位的称号。装扮和其他特殊物品需要独立栏位支持。");
            bool wear=s.Scalar("""
                SELECT 1 FROM character c JOIN native_progress p ON p.character_id=c.id
                WHERE c.id=$c AND c.account_id=$a AND p.level>=$p0 AND ($p1 & (1<<c.job))<>0
                  AND NOT EXISTS(SELECT 1 FROM native_item WHERE character_id=$c AND list=3 AND slot=13)
                """,template.MinimumLevel,template.UsableJobs) is 1L;
            AddItem(s,wear?3:0,wear?13:FreeSlot(s,9,40),id,50000);
        }
        RecordCollection(s);
        return $"已发放 {ids.Length} 件称号。";
    }

    private static string GiveTalismans(Store s,JsonElement body,ILocalTalismanCatalog catalog)
    {
        if(!body.TryGetProperty("itemIds",out var ids)||ids.ValueKind!=JsonValueKind.Array||ids.GetArrayLength()!=1
            ||!ids[0].TryGetUInt32(out uint id))throw new InvalidDataException("每次只能发放一种护石或符文。");
        var entry=catalog.Rules.Find(id)??throw new InvalidDataException("该物品不在本版符文护石表中。");
        int count=body.TryGetProperty("value",out _)?(int)Number(body,"value",1,entry.Rune?240:80):1;
        int first=entry.Rune?LocalTalismanRow.FirstRune:0,last=entry.Rune?LocalTalismanRow.FirstSocket:LocalTalismanRow.FirstRune;
        var taken=s.Rows("SELECT slot FROM native_item WHERE character_id=$c AND list=46",r=>r.GetInt32(0)).ToHashSet();
        var slots=Enumerable.Range(first,last-first).Where(i=>!taken.Contains(i)).Take(count).ToArray();
        if(slots.Length!=count)throw new InvalidDataException(entry.Rune?"符文栏空间不足。":"护石栏空间不足。");
        foreach(int slot in slots)
        {
            AddItem(s,46,slot,id,1);
            s.Execute("INSERT INTO native_talisman_instance(character_id,list,slot,template,instance,sockets) VALUES($c,46,$p0,$p1,$p2,$p3)",
                slot,id,Guid.NewGuid().ToString("D"),(entry.Rune?new byte[8]:[..LocalTalismanRules.RandomSockets(RandomNumberGenerator.GetInt32)]));
        }
        RecordCollection(s);
        return $"已向{(entry.Rune?"符文栏":"护石栏")}发放 {count} 件。";
    }

    // The current catalog describes each floor's option count but not the legal
    // option pool. Only use a verified combination for that exact template.
    private static string GiveCompass(Store s,JsonElement body)
    {
        if(!body.TryGetProperty("item",out var item)||item.ValueKind!=JsonValueKind.Object
            ||!item.TryGetProperty("kind",out var kind)||!kind.ValueEquals("compass")
            ||item.EnumerateObject().Any(p=>p.Name is not ("item" or "kind" or "count")))
            throw new InvalidDataException("当前仅可发放已核对的司南，尚不支持辟邪玉、玉荣或自定义词条。");
        uint template=(uint)Number(item,"item",1);
        if(GmNativeCatalog.Get("weiyang/catalog") is not {} catalog)
            throw new InvalidDataException("未加载本版未央物品目录。");
        int count=(int)Number(item,"count",1,Math.Min(9,Number(catalog,"maximumCount",1)));
        string options=template switch
        {
            490015175=>new[]{"116B","79A9","777D"}[RandomNumberGenerator.GetInt32(3)],
            490015195=>"2811",
            490015355=>"92A23C7150",
            490015755=>"7A8092239D94A529",
            _=>throw new InvalidDataException("此司南的可用词条尚未核对，未发放。")
        };
        if(!catalog.GetProperty("compasses").EnumerateArray().Any(row=>Number(row,"item")==template&&
            catalog.GetProperty("floors").EnumerateArray().Any(floor=>Number(floor,"floor")==Number(row,"floor")
                &&Number(floor,"optionCount")==options.Length/2)))
            throw new InvalidDataException("司南模板与当前目录不一致。");
        var taken=s.Rows("""
            SELECT slot FROM native_weiyang_instance WHERE character_id=$c AND list=48
            UNION SELECT slot FROM native_weiyang_compass WHERE character_id=$c
            """,r=>r.GetInt32(0)).ToHashSet();
        var slots=Enumerable.Range(0,100).Where(i=>!taken.Contains(i)).Take(count).ToArray();
        if(slots.Length!=count)throw new InvalidDataException("司南栏空间不足。");
        foreach(int slot in slots)
        {
            var special=new byte[16];
            Convert.FromHexString(options).CopyTo(special,0);
            var core=new byte[153];
            BinaryPrimitives.WriteUInt16LittleEndian(core,(ushort)slot);
            BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),template);
            BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(6),1);
            special.CopyTo(core,128);
            s.Execute("""
                INSERT INTO native_weiyang_compass(character_id,slot,template,special,origin,created_utc)
                VALUES($c,$p0,$p1,$p2,'GM',$p3)
                """,slot,template,special,s.Stamp);
            s.Execute("""
                INSERT INTO native_weiyang_instance(character_id,list,slot,template,core,identity,origin,locked,expires,trade_consumed)
                VALUES($c,48,$p0,$p1,$p2,$p3,'GM',0,0,0)
                """,slot,template,core,Guid.NewGuid().ToString("N"));
        }
        return $"已向司南专用栏发放 {count} 件司南，使用本版已核对的词条组合。";
    }
}
