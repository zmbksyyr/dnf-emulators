using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalPvfPotionCatalog
{
    // 购买条件和纯显示字段，不影响使用。
    private static readonly HashSet<string> PurchaseOrDisplay=new(StringComparer.Ordinal)
    {
        "need material","/need material","purchase limit","/purchase limit","daily purchase limit","/daily purchase limit",
        "reset daily purchase item","packagable","create date","use custom buy confirm msg","use effect explain","hide stat change","fatiguetime monthly delete"
    };
    // 由客户端执行的增益及其叠加、保留规则。
    private static readonly HashSet<string> ClientEffects=new(StringComparer.Ordinal)
    {
        "stat change","active status recovery","except status recovery","my status","buff","APID string"
    };
    private static readonly HashSet<string> ClientEffectRules=new(StringComparer.Ordinal)
    {
        "/stat change","stat change duration","/active status recovery","/except status recovery","/my status","/buff","/APID string",
        "appendage group","effect maintenance","cooltime maintenance"
    };
    private static readonly HashSet<string> Scope=new(StringComparer.Ordinal)
    {"action usable place","/action usable place","action usable dungeon","/action usable dungeon"};

    /// <summary>
    /// 普通消耗品的通用入口：服务端只负责等级、职业、场景、冷却、扣除和回血回蓝，其余药效由客户端按 PVF 执行。
    /// 出现清单以外的字段（召唤、限定频道、占领战、额外消耗等）仍然拒绝。
    /// </summary>
    internal static LocalPotionDefinition ParseClientEffect(LocalItemTemplate template,string definition)
    {
        static InvalidDataException Unsupported(string reason)=>new("Potion "+reason);
        if(!LocalItemRules.ValidTemplate(template)||template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65
            ||LocalRaidPotions.Dungeons(template.TemplateId) is not null||IsOculusPotion(template.TemplateId))
            throw Unsupported("belongs to its own qualified contract");
        var script=new GiftResourceScript(definition);
        if(!Regex.IsMatch(script.Section("stackable type"),@"^`\[waste\]`\s+[014]$"))throw Unsupported("is not a supported consumable");
        foreach(var field in script.Fields)
            if(field.Name is "summon apc"||!Allowed.Contains(field.Name)&&!PurchaseOrDisplay.Contains(field.Name)
                &&!ClientEffects.Contains(field.Name)&&!ClientEffectRules.Contains(field.Name)&&!Scope.Contains(field.Name))
                throw Unsupported("has an unsupported field: "+field.Name);
        if(script.Section("expert type") is not ("" or "`[alchemist]`")||script.Section("sub type").Length!=0
            ||script.Section("usable expired item").Length!=0)throw Unsupported("has unsupported profession or expiry-use rules");
        if(script.Fields.Any(f=>f.Name=="APID string")&&script.Section("APID string")!="`skill cool time compound`")
            throw Unsupported("has an unsupported native effect");
        // disible limit dungeon、raid dungeon 等是使用场景限制，不能当作交易限制忽略。
        if(Labels("impossible contents").Any(x=>x is not ("gift" or "ban redeemitem" or "charac cargo"))
            ||Labels("item category").Any(x=>x!="event"))throw Unsupported("has unsupported content restrictions");
        string place=script.Section("action usable place");
        if(place is not ("" or "`[dungeon]`"))throw Unsupported("has an unsupported usable place");
        var dungeons=script.Fields.Any(f=>f.Name=="action usable dungeon")
            ?GiftResourceScript.Integers(script.Section("action usable dungeon")).ToImmutableHashSet():[];
        if(script.Fields.Any(f=>f.Name=="action usable dungeon")&&dungeons.IsEmpty)throw Unsupported("has an empty dungeon list");

        // 疲劳日月度删除的期限由取得时的模板冻结。
        if(script.Fields.Any(f=>f.Name=="fatiguetime monthly delete")!=template.FatigueTimeMonthlyDeletion)
            throw Unsupported("lifetime differs from its acquisition template");
        var acquired=template;
        if(script.Fields.Any(f=>f.Name is "expiration date" or "usable period" or "daily delete item" or "weekly delete item"))
        {
            acquired=LocalPvfGiftItemTemplates.Parse(template.TemplateId,false,definition,template.ResourceHash);
            if(!template.PvfGiftItem||template.ResourceExpiration!=acquired.ResourceExpiration
                ||template.RelativeLifetimeSeconds!=acquired.RelativeLifetimeSeconds||template.DailyDeletion!=acquired.DailyDeletion
                ||template.WeeklyDeletionDay!=acquired.WeeklyDeletionDay)throw Unsupported("lifetime differs from its acquisition template");
        }
        var hp=Recovery("hp recovery");var mp=Recovery("mp recovery");
        // ftcoin.stk 的天谴/恢复是客户端内置的随机效果，没有 hp recovery 或 buff 段。
        // C44 只确认一次使用并扣除、计冷却，不在服务端再随机一次。
        bool fateCoin=template.TemplateId==1047&&script.Section("stackable type")=="`[waste]` 1"
            &&script.Section("item group name")=="`food etc`"&&Number("cool time",0)==10000&&Number("cooltime group",0)==10;
        if(!fateCoin&&hp is null&&mp is null&&!script.Fields.Any(f=>ClientEffects.Contains(f.Name)&&f.Value.Length!=0))throw Unsupported("has no supported effect");
        uint minimum=Number("minimum level",1),maximum=Number("maximum level",255);
        if(minimum is 0 or >255||maximum>255||maximum<minimum||minimum!=template.MinimumLevel)throw Unsupported("level qualification is inconsistent");
        uint cooldown=Number("cool time",0);
        if(cooldown>int.MaxValue)throw Unsupported("cooldown is outside signed milliseconds");
        return new(template.TemplateId,template.ResourceHash,(byte)minimum,(byte)maximum,template.UsableJobs,hp,mp,cooldown,
            script.Fields.Any(f=>f.Name=="cooltime group")?Number("cooltime group",0):null)
        {ClientEffect=true,DungeonOnly=place.Length!=0,Dungeons=dungeons,WeeklyDeletionDay=acquired.WeeklyDeletionDay,AcquisitionTemplate=template};

        IEnumerable<string> Labels(string name)=>Regex.Matches(script.Section(name),"`([^`]*)`").Select(m=>m.Groups[1].Value);
        uint Number(string name,uint fallback)
        {
            // 重复字段按客户端口径以最后一次为准。
            var fields=script.Fields.Where(f=>f.Name==name).ToArray();
            if(fields.Length==0)return fallback;
            return uint.TryParse(fields[^1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint value)?value
                :throw Unsupported("has an invalid numeric field: "+name);
        }
        LocalPotionRecovery? Recovery(string name)
        {
            if(!script.Fields.Any(f=>f.Name==name))return null;
            var match=Regex.Match(script.Section(name),@"^`([+%])`\s+(\d+(?:\.\d+)?)\s+(\d+)\s+`(?:myself|party)`$");
            if(!match.Success||!decimal.TryParse(match.Groups[2].Value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out decimal amount)
                ||amount<=0||amount>int.MaxValue||match.Groups[1].Value=="%"&&amount>100
                ||!uint.TryParse(match.Groups[3].Value,out uint duration)||duration>int.MaxValue)
                throw Unsupported("recovery value or duration is unsupported");
            return new(match.Groups[1].Value=="%",amount,duration);
        }
    }
}
