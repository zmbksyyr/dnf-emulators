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
        bool oculus=IsOculusRecovery(template.TemplateId);
        if(script.Fields.Any(f=>!Allowed.Contains(f.Name)&&!(oculus&&OculusPermissions.Contains(f.Name))))
            throw new InvalidDataException("Potion has unsupported extra effects or use permissions");
        var dungeons=ImmutableHashSet<uint>.Empty;
        if(oculus)
        {
            string White(string name)=>Regex.Replace(script.Section(name).Trim(),@"\s+"," ");
            string expected=template.TemplateId==10312870?"100000007 100002669":"400000389";
            if(!template.PvfGiftItem||template.WeeklyDeletionDay!=4||White("weekly delete item")!="4"
                ||White("action usable place")!="`[dungeon]`"||White("action usable dungeon")!=expected
                ||White("impossible contents")!="`ban redeemitem`"||White("attach type")!="`[account]`"
                ||White("stackable type")!="`[waste]` 0")
                throw new InvalidDataException("Oculus recovery item has different acquisition or dungeon permissions");
            dungeons=template.TemplateId==10312870?OculusNormalDungeons:OculusGuideDungeons;
        }
        if(!Regex.IsMatch(script.Section("stackable type"),@"^`\[waste\]`\s+[014]$")
            ||script.Section("item group name") is not ("" or "`potion`"))
            throw new InvalidDataException("Potion is not an ordinary recovery consumable");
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
        if(hp is null&&mp is null||minimum==0||maximum<minimum||minimum!=template.MinimumLevel)
            throw new InvalidDataException("Potion has no recovery effect or its level qualification is inconsistent");
        return new(template.TemplateId,template.ResourceHash,minimum,maximum,template.UsableJobs,hp,mp,
            Number("cool time",0,int.MaxValue),script.Fields.Any(f=>f.Name=="cooltime group")?Number("cooltime group",0):null)
            {Dungeons=dungeons,WeeklyDeletionDay=oculus?(byte)4:null};
    }
}
