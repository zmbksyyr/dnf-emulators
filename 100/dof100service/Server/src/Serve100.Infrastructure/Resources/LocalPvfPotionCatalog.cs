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
        "item group name","move wav","stack limit","hp recovery","mp recovery","active status recovery","cool time","cooltime group",
        "expiration date","usable period","daily delete item","weekly delete item",
        "impossible contents","/impossible contents","item category","/item category"
    };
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
        if(script.Fields.Any(f=>!Allowed.Contains(f.Name)))throw new InvalidDataException("Potion has unsupported extra effects or use permissions");
        foreach(string field in new[]{"impossible contents","item category"})
        {
            int opens=script.Fields.Count(f=>f.Name==field),closes=script.Fields.Count(f=>f.Name=="/"+field);
            if(opens!=closes||opens>1||script.Section("/"+field).Length!=0)
                throw new InvalidDataException("Potion metadata block is incomplete or repeated: "+field);
        }
        // These are acquisition/transfer metadata, not additional healing effects.
        // Content restrictions that name dungeons, channels or other unknown uses
        // must not be discarded merely because an item also restores HP/MP.
        if(script.Section("impossible contents") is not ("" or "`gift`" or "`ban redeemitem`")
            ||script.Section("item category").Length!=0)
            throw new InvalidDataException("Potion has unsupported content or category restrictions");
        if(script.Fields.Any(f=>f.Name is "expiration date" or "usable period" or "daily delete item" or "weekly delete item"))
        {
            var acquired=LocalPvfGiftItemTemplates.Parse(template.TemplateId,false,definition,template.ResourceHash);
            if(!template.PvfGiftItem||template.ResourceExpiration!=acquired.ResourceExpiration
                ||template.RelativeLifetimeSeconds!=acquired.RelativeLifetimeSeconds||template.DailyDeletion!=acquired.DailyDeletion
                ||template.WeeklyDeletionDay!=acquired.WeeklyDeletionDay)
                throw new InvalidDataException("Potion lifetime differs from its complete acquisition template");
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
        uint? statusRecovery=null;
        LocalPotionSpecificStatusRecovery? specificRecovery=null;
        if(script.Fields.Any(f=>f.Name=="active status recovery"))
        {
            // Parser052EE335 -> resource+BE8 -> instance+8E0 -> use03B13FA0.
            // Any18 retains its native exclusions. Single-status03B14A1C
            // builds effectDA, whose040F94E0 callback removes only that index.
            // Repeated blocks, all19, party, other subtypes and negative levels
            // require their own complete contract and remain rejected.
            var cure=Regex.Match(script.Section("active status recovery"),@"^`([^`]+)`\s+(\d+)\s+`myself`$");
            if(!cure.Success||!uint.TryParse(cure.Groups[2].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint level)
                ||level>int.MaxValue||script.Section("stackable type")!="`[waste]` 0")
                throw new InvalidDataException("Potion abnormal-status recovery requires a verified self ordinary-use contract");
            if(cure.Groups[1].Value=="any")statusRecovery=level;
            else specificRecovery=new(cure.Groups[1].Value switch
            {
                "freeze"=>LocalPotionNativeAbnormalStatus.Freeze,"poison"=>LocalPotionNativeAbnormalStatus.Poison,
                "stun"=>LocalPotionNativeAbnormalStatus.Stun,"blind"=>LocalPotionNativeAbnormalStatus.Blind,
                "stone"=>LocalPotionNativeAbnormalStatus.Stone,"sleep"=>LocalPotionNativeAbnormalStatus.Sleep,
                "burn"=>LocalPotionNativeAbnormalStatus.Burn,"bleeding"=>LocalPotionNativeAbnormalStatus.Bleeding,
                "confuse"=>LocalPotionNativeAbnormalStatus.Confuse,
                _=>throw new InvalidDataException("Potion single abnormal-status recovery type is unsupported")
            },level);
        }
        if(template.TemplateId==8)
        {
            // Factory039E35D0 ->039E71D1 installs the item8-specific vtable.
            // Its use035B5020 grants actor maxHP/maxMP * float0.3 for1000ms.
            // These constants come from code; do not infer missing effects from display text.
            if(script.Section("stackable type")!="`[waste]` 0"||hp is not null||mp is not null||statusRecovery is not null||specificRecovery is not null)
                throw new InvalidDataException("Native built-in potion8 has an incompatible resource effect layout");
            hp=new(true,30,1000){NativeFloatPercent=true,NativeWideMaximum=true};
            mp=new(true,30,1000){NativeFloatPercent=true};
        }
        byte minimum=checked((byte)Number("minimum level",1,255)),maximum=checked((byte)Number("maximum level",255,255));
        if(hp is null&&mp is null&&statusRecovery is null&&specificRecovery is null||minimum==0||maximum<minimum||minimum!=template.MinimumLevel)
            throw new InvalidDataException("Potion has no recovery effect or its level qualification is inconsistent");
        return new(template.TemplateId,template.ResourceHash,minimum,maximum,template.UsableJobs,hp,mp,
            Number("cool time",0,int.MaxValue),script.Fields.Any(f=>f.Name=="cooltime group")?Number("cooltime group",0):null)
        {AcquisitionTemplate=template,NativeAnyStatusRecoveryLevel=statusRecovery,NativeSelfStatusRecovery=specificRecovery};
    }
}
