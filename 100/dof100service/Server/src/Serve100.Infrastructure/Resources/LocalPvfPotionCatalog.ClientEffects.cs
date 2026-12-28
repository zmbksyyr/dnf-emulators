using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalPvfPotionCatalog
{
    // 名称、价格、获得方式和展示，不代表任何使用效果。
    private static readonly HashSet<string> Descriptive=new(StringComparer.Ordinal)
    {
        "name","name2","explain","basic explain","explain alpha","flavor text","grade","rarity","usable job","attach type","minimum level",
        "maximum level","weight","price","value","icon","field image","stackable type","item group name","move wav","use wav",
        "stack limit","cool time","cooltime group","cooltime maintenance","effect maintenance","expert type","sub type","icon mark",
        "usable expired item","expiration date","usable period","daily delete item","weekly delete item","monthly delete",
        "impossible contents","item category","need material","purchase limit","daily purchase limit","reset daily purchase item",
        "packagable","create date","use custom buy confirm msg","use effect explain","hide stat change","fatiguetime monthly delete",
        "action usable place","action usable dungeon","action usable condition","limit dungeon","exclusive dungeon","finish point price",
        "usable channel kind name","usable first growtype","safety lock date","cash","dnfaos item","stackable can not be used"
    };
    // 客户端收到使用确认后自行执行的动作。
    private static readonly HashSet<string> ClientActions=new(StringComparer.Ordinal)
    {"riding","reset all skill cooltime","create passive object","kill monster"};
    // 结果记在存档里的效果，由各自的功能处理；没有对应功能时不能只扣道具。
    private static readonly HashSet<string> SavedEffects=new(StringComparer.Ordinal)
    {"exp bonus rate","pc exp bonus rate","quest exp bonus rate","increase status type"};

    /// <summary>
    /// 普通消耗品的通用入口：服务端负责等级、职业、场景、冷却、扣除和回血回蓝，其余药效由客户端按 PVF 执行。
    /// 字段不设清单；只有效果需要写入存档而对应功能尚未实现时才拒绝，道具保留。
    /// </summary>
    internal static LocalPotionDefinition ParseClientEffect(LocalItemTemplate template,string definition)
    {
        static InvalidDataException Unsupported(string reason)=>new("Potion "+reason);
        if(!LocalItemRules.ValidTemplate(template)||template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65)
            throw Unsupported("is not in the consumable bag");
        var script=new GiftResourceScript(definition);
        string type=Regex.Match(script.Section("stackable type"),@"^`\[([^\]]+)\]`").Groups[1].Value;
        if(type is not ("waste" or "waste instant item" or "unlimited waste" or "expert town potion" or "town status potion"
            or "town and dungeon" or "unlimited town and dungeon" or "auto use special buff" or "throw" or "set"))throw Unsupported("is not a consumable");
        if(script.Fields.FirstOrDefault(f=>SavedEffects.Contains(f.Name)) is {} saved)throw Unsupported("needs its own feature: "+saved.Name);
        if(script.Tags("action type").FirstOrDefault() is {} action&&!ClientActions.Contains(action))throw Unsupported("needs its own feature: "+action);

        var hp=Recovery("hp recovery");var mp=Recovery("mp recovery");
        // ftcoin.stk 的天谴/恢复是客户端内置的随机效果，没有任何效果字段。
        if(template.TemplateId!=1047&&script.Fields.All(f=>Descriptive.Contains(f.Name.TrimStart('/'))))throw Unsupported("has no effect");
        LocalPotionNativeApcSummon? summon=null;
        if(script.Has("summon apc")&&GiftResourceScript.Numbers(script.Section("summon apc")) is [>0 and <=uint.MaxValue and var actor,var level,_,>0 and <=int.MaxValue and var duration,..] row)
            summon=new((uint)actor,(byte)Math.Clamp(level,1,255),(uint)duration,row.Length>4?(int)row[4]:1);
        byte minimum=(byte)Math.Max(1,script.Scalar("minimum level",1,255)),maximum=(byte)script.Scalar("maximum level",255,255);
        var places=script.Places();
        return new(template.TemplateId,template.ResourceHash,minimum,maximum==0?(byte)255:maximum,template.UsableJobs,hp,mp,
            script.Scalar("cool time",0,int.MaxValue),script.Has("cooltime group")?script.Scalar("cooltime group",0):null)
        {
            ClientEffect=true,DungeonOnly=places is ["dungeon"]||type is "throw" or "set"&&places.IsDefaultOrEmpty,AcquisitionTemplate=template,NativeApcSummon=summon,
            Dungeons=GiftResourceScript.Numbers(script.Section("action usable dungeon")).Where(id=>id is >0 and <uint.MaxValue).Select(id=>(uint)id).ToImmutableHashSet(),
            Unlimited=type.StartsWith("unlimited",StringComparison.Ordinal)
        };

        LocalPotionRecovery? Recovery(string name)
        {
            // 写法不是“加多少、持续多久”的，交给客户端处理。
            var match=Regex.Match(script.Section(name),@"^`([+%])`\s+(\d+(?:\.\d+)?)\s+(\d+)");
            if(!match.Success||!decimal.TryParse(match.Groups[2].Value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out decimal amount)
                ||amount<=0||amount>int.MaxValue||!uint.TryParse(match.Groups[3].Value,out uint duration)||duration>int.MaxValue)return null;
            bool percent=match.Groups[1].Value=="%";
            return new(percent,percent?Math.Min(100,amount):amount,duration);
        }
    }
}
