using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

/// <summary>
/// 佣兵、编队、战斗和能力都在 adventure_arad。早期本服把佣兵状态放在 adventure_mercenary：
/// 第一次写入时并入 adventure_arad 并打上标记，旧文档原样留着，不再读取。
/// </summary>
public static class AdventureDocument
{
    public const string MergedMarker="S9A1MercenaryMerged";

    public static JsonObject Parse(string? payload)=>JsonNode.Parse(payload??"{}") as JsonObject
        ??throw new InvalidDataException("Invalid adventure save");

    /// <summary>当前生效的 adventure_arad 内容；没有并入过旧佣兵文档时一并合入，只在内存里合并。</summary>
    public static JsonObject Effective(JsonObject arad,JsonObject? mercenary)
    {
        var doc=(JsonObject)arad.DeepClone();
        if(mercenary is not null&&doc[MergedMarker]?.GetValueKind()!=JsonValueKind.True)
        {
            Merge(doc,mercenary);
            doc[MergedMarker]=true;
        }
        foreach(string key in new[]{"Roles","Parties","Traits","Normal"})
            if(doc.ContainsKey(key)&&doc[key] is null)doc.Remove(key);
        // 原生文档的 Week 是 yyyyMMdd 的周四，本服按日序号判断换周；只在本服还没有周记录时换算。
        if(!doc.ContainsKey("S9A1GoldWeek")&&doc["Week"] is JsonValue week&&week.TryGetValue(out int stored)
            &&DateOnly.TryParseExact(stored.ToString(CultureInfo.InvariantCulture),"yyyyMMdd",CultureInfo.InvariantCulture,
                DateTimeStyles.None,out var day)&&day<=LocalAdventureRotation.Day(DateTimeOffset.UtcNow))
            doc["S9A1GoldWeek"]=day.DayNumber;
        return doc;
    }

    // 本服一直在更新的是旧佣兵文档，所以同名字段以它为准；佣兵取两边并集，能力点只认 adventure_arad。
    private static void Merge(JsonObject doc,JsonObject mercenary)
    {
        foreach(var (key,value) in mercenary)
            switch(key)
            {
                case "Traits" when doc[key] is not null:
                case "S9A1SquadRun":break;
                case "FreeRecruit":
                    doc[key]=doc[key]?.GetValueKind()==JsonValueKind.True||value?.GetValueKind()==JsonValueKind.True;break;
                case "Roles" when value is JsonArray added:
                    var roles=new JsonArray();
                    var seen=new HashSet<string>();
                    foreach(var role in added.Concat(doc[key] as JsonArray??[]))
                        if(role is JsonObject row&&seen.Add($"{row["Character"]?.ToJsonString()??"0"}/{row["Id"]?.ToJsonString()}"))
                            roles.Add(row.DeepClone());
                    doc[key]=roles;break;
                case "Normal" when value is JsonObject added:
                    var normal=doc[key] as JsonObject;
                    if(normal is null)doc[key]=normal=new JsonObject();
                    foreach(var (name,item) in added)normal[name]=item?.DeepClone();
                    break;
                case "Normal":break;
                case "S9A1Parties" when value is JsonObject rows:
                    var parties=doc["Parties"] as JsonArray;
                    if(parties is null)doc["Parties"]=parties=new JsonArray();
                    foreach(var (slot,row) in rows)
                        if(int.TryParse(slot,NumberStyles.None,CultureInfo.InvariantCulture,out int index)
                            &&row is JsonValue text&&text.TryGetValue(out string? hex)&&hex.Length==2*LocalMercenary.PartyBytes
                            &&hex.All(char.IsAsciiHexDigit)&&LocalMercenary.ReadParty(index,Convert.FromHexString(hex)) is {} party
                            &&!parties.Any(p=>p?["Slot"]?.ToJsonString()==slot))
                            parties.Add(JsonSerializer.SerializeToNode(party));
                    break;
                case "S9A1Parties":break;
                default:doc[key]=value?.DeepClone();break;
            }
    }
}
