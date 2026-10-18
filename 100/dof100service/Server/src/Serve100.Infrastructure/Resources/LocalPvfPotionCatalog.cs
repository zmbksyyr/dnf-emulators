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
        "stat change","/stat change","stat change duration",
        "summon apc","expert type","sub type","icon mark","usable expired item",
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
        foreach(string field in new[]{"impossible contents","item category","stat change"})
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
            var fields=script.Fields.Where(f=>f.Name==name).ToArray();
            if(fields.Length==0)return fallback;
            // Hot parser4097 ->052F161C writes resource+134, and409A
            // ->052F15C9 writes resource+758. Each occurrence overwrites the
            // same scalar before052DECC5 reads the next field. Only these two
            // verified fields use last-write; every occurrence must be valid.
            if(fields.Length>1&&name is not ("cool time" or "cooltime group"))
                throw new InvalidDataException("Ambiguous potion numeric field: "+name);
            uint result=fallback;
            foreach(var field in fields)
                if(!uint.TryParse(field.Value,NumberStyles.None,CultureInfo.InvariantCulture,out result)||result>maximum)
                    throw new InvalidDataException("Invalid potion numeric field: "+name);
            return result;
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
        LocalPotionNativeApcSummon? summon=null;
        if(script.Fields.Any(f=>f.Name=="summon apc"))
        {
            // Parser052ED3C9 writes five I32s at resource+C64..C74; constructor
            // 03B09802 copies them into instance+920. Ordinary use03B106F9
            // dispatches that complete structure to the native summon callback.
            if(script.Section("summon apc")!="5409 60 60 900000 1"
                ||script.Section("stackable type")!="`[waste]` 0"
                ||script.Section("expert type")!="`[doll_controller]`"||script.Section("sub type")!="2"
                ||script.Section("usable expired item").Length!=0
                ||template.ResourceExpiration is not null||template.RelativeLifetimeSeconds!=0||template.DailyDeletion||template.WeeklyDeletionDay is not null
                ||Number("cool time",0,int.MaxValue)!=900000||Number("cooltime group",uint.MaxValue)!=100)
                throw new InvalidDataException("APC summon resource is outside the qualified No.28 native contract");
            summon=new(5409,60,900000,1);
        }
        else if(script.Fields.Any(f=>f.Name is "expert type" or "sub type" or "usable expired item"))
            throw new InvalidDataException("Potion has unsupported profession or expiry-use rules");
        LocalPotionNativeSelfStatChanges? nativeStats=null;
        if(script.Fields.Any(f=>f.Name is "stat change" or "/stat change" or "stat change duration"))
        {
            // Parser052ED8F2 -> resource+CE8 -> instance+918. The ordinary
            // use03B10527 self branch03B1362C builds one effect63 per row,
            // passing raw I32->float and the same actor as source and target.
            // Party, percent, special skill properties and unverified labels
            // have their own native branches and are not silently discarded.
            var duration=Regex.Match(script.Section("stat change duration"),@"^(\d+)\s+`myself`$");
            string rows=script.Section("stat change");
            const string row=@"`\+`\s+\d+\s+`[^`]+`";
            if(script.Section("stackable type")!="`[waste]` 0"
                ||script.Fields.Count(f=>f.Name=="stat change")!=1
                ||!Regex.IsMatch(rows,@"^"+row+@"(?:\s+"+row+@")*$")
                ||!duration.Success||!uint.TryParse(duration.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint milliseconds)
                ||milliseconds is 0 or >int.MaxValue)
                throw new InvalidDataException("Potion stat changes require complete fixed-value finite self ordinary-use effects");
            var changes=ImmutableArray.CreateBuilder<LocalPotionNativeStatChange>();
            foreach(Match match in Regex.Matches(rows,@"`\+`\s+(\d+)\s+`([^`]+)`"))
            {
                if(!int.TryParse(match.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out int amount)||amount<=0)
                    throw new InvalidDataException("Potion native stat amount is outside positive signed I32");
                var stat=match.Groups[2].Value switch
                {
                    "all activestatus resistance"=>LocalPotionNativeStat.AllActiveStatusResistance,
                    "physical attack"=>LocalPotionNativeStat.PhysicalAttack,"magical attack"=>LocalPotionNativeStat.MagicalAttack,
                    "hp max"=>LocalPotionNativeStat.HpMaximum,"mp max"=>LocalPotionNativeStat.MpMaximum,
                    "move speed"=>LocalPotionNativeStat.MoveSpeed,"cast speed"=>LocalPotionNativeStat.CastSpeed,
                    "attack speed"=>LocalPotionNativeStat.AttackSpeed,
                    // Parser05362480 returns native3/2/15/16. Effect63's
                    // vt18 cases040C982A/040CA5A8/040D2875/040D2C63 update
                    // the same local derived-attribute buffer and native timer.
                    "physical defense"=>LocalPotionNativeStat.PhysicalDefense,"magical defense"=>LocalPotionNativeStat.MagicalDefense,
                    "physical critical hit" or "physical critical hit rate"=>LocalPotionNativeStat.PhysicalCriticalHit,
                    "magical critical hit" or "magical critical hit rate"=>LocalPotionNativeStat.MagicalCriticalHit,
                    _=>throw new InvalidDataException("Potion native stat property is unsupported")
                };
                if(changes.Any(c=>c.Stat==stat))throw new InvalidDataException("Potion repeats a native stat property");
                changes.Add(new(stat,amount));
            }
            nativeStats=new(milliseconds,changes.ToImmutable());
        }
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
            if(script.Section("stackable type")!="`[waste]` 0"||hp is not null||mp is not null||statusRecovery is not null||specificRecovery is not null||nativeStats is not null)
                throw new InvalidDataException("Native built-in potion8 has an incompatible resource effect layout");
            hp=new(true,30,1000){NativeFloatPercent=true,NativeWideMaximum=true};
            mp=new(true,30,1000){NativeFloatPercent=true};
        }
        byte minimum=checked((byte)Number("minimum level",1,255)),maximum=checked((byte)Number("maximum level",255,255));
        if(summon is not null&&(hp is not null||mp is not null||statusRecovery is not null||specificRecovery is not null||nativeStats is not null))
            throw new InvalidDataException("APC summon cannot discard additional item effects");
        if(hp is null&&mp is null&&statusRecovery is null&&specificRecovery is null&&nativeStats is null&&summon is null||minimum==0||maximum<minimum||minimum!=template.MinimumLevel)
            throw new InvalidDataException("Potion has no supported effect or its level qualification is inconsistent");
        return new(template.TemplateId,template.ResourceHash,minimum,maximum,template.UsableJobs,hp,mp,
            Number("cool time",0,int.MaxValue),script.Fields.Any(f=>f.Name=="cooltime group")?Number("cooltime group",0):null)
        {AcquisitionTemplate=template,NativeAnyStatusRecoveryLevel=statusRecovery,NativeSelfStatusRecovery=specificRecovery,NativeSelfStatChanges=nativeStats,NativeApcSummon=summon};
    }
}
