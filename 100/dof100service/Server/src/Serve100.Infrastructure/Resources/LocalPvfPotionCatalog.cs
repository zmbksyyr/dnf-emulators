using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalPvfPotionCatalog : ILocalPotionCatalog
{
    private ImmutableDictionary<uint,LocalPotionDefinition> _definitions=ImmutableDictionary<uint,LocalPotionDefinition>.Empty;
    private static readonly HashSet<string> Allowed=new(StringComparer.Ordinal)
    {
        "name","name2","explain","basic explain","flavor text","grade","rarity","usable job","/usable job",
        "attach type","minimum level","maximum level","weight","price","value","icon","field image","stackable type",
        "item group name","move wav","stack limit","hp recovery","mp recovery","cool time","cooltime group"
    };
    private static readonly HashSet<string> OculusPermissions=new(StringComparer.Ordinal)
    {
        "weekly delete item","action usable place","/action usable place","action usable dungeon","/action usable dungeon",
        "impossible contents","/impossible contents"
    };
    private static readonly ImmutableHashSet<uint> OculusNormalDungeons=ImmutableHashSet.Create(100000007u,100002669u);
    private static readonly ImmutableHashSet<uint> OculusGuideDungeons=ImmutableHashSet.Create(400000389u);
    internal static bool IsOculusRecovery(uint id)=>id is 10312870 or 490015880;
    internal static bool IsOculusStat(uint id)=>LocalPotionRules.OculusStats(id) is not null;
    internal static bool IsOculusPotion(uint id)=>IsOculusRecovery(id)||IsOculusStat(id);
    public LocalPotionDefinition? GetPotion(uint template)=>_definitions.GetValueOrDefault(template);
    public bool Prepare(LocalItemTemplate template,string definition)
    {
        if(template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65)return false;
        LocalPotionDefinition parsed;
        try{parsed=Parse(template,definition);}catch(InvalidDataException){return false;}
        if(_definitions.TryGetValue(template.TemplateId,out var old)&&old!=parsed)
            throw new InvalidDataException("Prepared potion resource changed during catalog preparation");
        _definitions=_definitions.SetItem(template.TemplateId,parsed);return true;
    }
    public static LocalPotionDefinition Parse(LocalItemTemplate template,string definition)
    {
        if(!LocalItemRules.ValidTemplate(template)||template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65)
            throw new InvalidDataException("Potion requires a valid ordinary consumable template");
        var script=new GiftResourceScript(definition);
        var nativeStats=LocalPotionRules.OculusStats(template.TemplateId);
        bool oculus=IsOculusPotion(template.TemplateId),stat=nativeStats is not null;
        if(script.Fields.Any(f=>!Allowed.Contains(f.Name)&&!(oculus&&OculusPermissions.Contains(f.Name))
            &&!(stat&&f.Name is "stat change" or "/stat change" or "stat change duration")))
            throw new InvalidDataException("Potion has unsupported extra effects or use permissions");
        var dungeons=ImmutableHashSet<uint>.Empty;
        if(oculus)
        {
            string White(string name)=>Regex.Replace(script.Section(name).Trim(),@"\s+"," ");
            bool normal=template.TemplateId is 10312870 or 10313330 or 10313331 or 10313949;
            // The matched guide movement potion alone omits this block.
            // Pin absence for that exact ID instead of making the permission optional.
            bool banRedeem=template.TemplateId!=490015883;
            string expected=normal?"100000007 100002669":"400000389";
            if(!template.PvfGiftItem||template.WeeklyDeletionDay!=4||White("weekly delete item")!="4"
                ||White("action usable place")!="`[dungeon]`"||White("action usable dungeon")!=expected
                ||(banRedeem?White("impossible contents")!="`ban redeemitem`":script.Fields.Any(f=>f.Name is "impossible contents" or "/impossible contents"))
                ||White("attach type")!="`[account]`"
                ||White("stackable type")!=(stat?"`[waste]` 1":"`[waste]` 0"))
                throw new InvalidDataException("Oculus potion has different acquisition or dungeon permissions");
            dungeons=normal?OculusNormalDungeons:OculusGuideDungeons;
            if(stat)
            {
                // This closed grammar belongs only to the six matched C44 items.
                // Unknown waste1 effects and the powder's action197 stay excluded.
                foreach(string name in new[]{"usable job","stat change","action usable place","action usable dungeon","impossible contents"})
                {
                    if(name=="impossible contents"&&!banRedeem)continue;
                    var fields=script.Fields;int at=fields.ToList().FindIndex(f=>f.Name==name);
                    if(at<0||fields.Count(f=>f.Name==name)!=1||fields.Count(f=>f.Name=="/"+name)!=1
                        ||at+1>=fields.Count||fields[at+1].Name!="/"+name||fields[at+1].Value.Length!=0)
                        throw new InvalidDataException("Native stat potion has an open or ambiguous block: "+name);
                }
                string effect=template.TemplateId switch
                {
                    10313330 or 490015881=>"`+` 20 `jump power`",
                    10313331 or 490015882=>"`+` 150 `attack speed` `+` 150 `move speed`",
                    _=>"`+` 180 `move speed`"
                };
                if(White("stat change")!=effect||White("stat change duration")!=nativeStats!.DurationMilliseconds.ToString(CultureInfo.InvariantCulture)+" `myself`"
                    ||White("usable job")!="`[all]`"||template.UsableJobs!=ushort.MaxValue
                    ||template.StackLimit!=5||White("stack limit")!="5"||template.DailyDeletion
                    ||template.RelativeLifetimeSeconds!=0||template.ResourceExpiration is not null
                    ||script.Fields.Any(f=>f.Name is "hp recovery" or "mp recovery"))
                    throw new InvalidDataException("Native stat potion differs from its matched raw values, self duration or acquisition policy");
            }
        }
        if(!Regex.IsMatch(script.Section("stackable type"),@"^`\[waste\]`\s+[014]$")
            ||script.Section("item group name") is not ("" or "`potion`"))
            throw new InvalidDataException("Potion is not a supported consumable");
        uint Number(string name,uint fallback,uint maximum=uint.MaxValue)
        {
            string value=script.Section(name);
            if(!script.Fields.Any(f=>f.Name==name))return fallback;
            return uint.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out uint result)&&result<=maximum
                ?result:throw new InvalidDataException("Invalid potion numeric field: "+name);
        }
        LocalPotionRecovery? Recovery(string name)
        {
            if(!script.Fields.Any(f=>f.Name==name))return null;
            var match=Regex.Match(script.Section(name),@"^`([+%])`\s+(\d+(?:\.\d+)?)\s+(\d+)\s+`myself`$");
            if(!match.Success||!decimal.TryParse(match.Groups[2].Value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out decimal amount)
                ||amount<=0||amount>int.MaxValue||match.Groups[1].Value=="%"&&amount>100
                ||!uint.TryParse(match.Groups[3].Value,out uint duration)||duration>int.MaxValue)
                throw new InvalidDataException("Potion recovery value, duration or target is unsupported");
            return new(match.Groups[1].Value=="%",amount,duration);
        }
        var hp=Recovery("hp recovery");var mp=Recovery("mp recovery");
        byte minimum=checked((byte)Number("minimum level",1,255)),maximum=checked((byte)Number("maximum level",255,255));
        if(hp is null&&mp is null&&nativeStats is null||minimum==0||maximum<minimum||minimum!=template.MinimumLevel
            ||stat&&(minimum!=(nativeStats!.JumpPower!=0?45:1)||maximum!=255
                ||Number("cool time",0,int.MaxValue)!=nativeStats.DurationMilliseconds
                ||!script.Fields.Any(f=>f.Name=="cooltime group")||Number("cooltime group",0)!=10))
            throw new InvalidDataException("Potion effect, level or cooldown qualification is inconsistent");
        return new(template.TemplateId,template.ResourceHash,minimum,maximum,template.UsableJobs,hp,mp,
            Number("cool time",0,int.MaxValue),script.Fields.Any(f=>f.Name=="cooltime group")?Number("cooltime group",0):null)
            {Dungeons=dungeons,WeeklyDeletionDay=oculus?(byte)4:null,NativeSelfStats=nativeStats};
    }
}
