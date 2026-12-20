using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Resource-only construction facts. No UIDs, random seeds, serials or relative deadlines are allocated here.
public static class LocalPvfGiftSpecialResources
{
    // Gift-only base creation policy for aura resources that have no cash-price models.
    // An explicitly declared empty/broken price table is not an omitted table.
    internal static bool HasDefaultAuraModel(string definition)
    {
        var script=new GiftResourceScript(definition);
        return Regex.IsMatch(script.Section("equipment type"),@"^`\[aurora avatar\]`(?:\s+0)?$")
            &&!script.Fields.Any(f=>f.Name=="avatar type select");
    }
    public static LocalGiftSpecialProduct Parse(uint id,string definition,string hash,uint model=0,long resourcePeriod=0,
        IReadOnlyDictionary<uint,ImmutableDictionary<byte,ushort>>? cases=null,byte? attachType=null,uint verifiedLifetimeSeconds=0,bool gmDirect=false)
    {
        if(resourcePeriod is <int.MinValue or >int.MaxValue)throw new InvalidDataException("Gift resource period is outside its native field");
        var template=LocalPvfSpecialTemplates.ParseGift(id,definition,hash,out long ownPeriod,verifiedLifetimeSeconds);
        if(resourcePeriod!=0 && ownPeriod!=0 && resourcePeriod!=ownPeriod)
            throw new InvalidDataException("Gift special reward has conflicting relative period declarations");
        long period=resourcePeriod!=0?resourcePeriod:ownPeriod;
        var abilities=ImmutableDictionary<byte,ushort>.Empty;string petName="";
        if(template.Kind==LocalSpecialItemKind.Avatar)
        {
            template=AvatarModel(template,definition,model,ref period,gmDirect);
            abilities=LocalCashAvatarCatalog.ParseSelectedAbilities(definition,cases??ImmutableDictionary<uint,ImmutableDictionary<byte,ushort>>.Empty,gmDirect);
        }
        else
        {
            if(model!=0)throw new InvalidDataException("Pet and artifact gift do not use an avatar purchase model");
            if(template.Kind==LocalSpecialItemKind.Pet)
            {
                petName=new GiftResourceScript(definition).Section("name").Trim('`');
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);var encoding=Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
                while(encoding.GetByteCount(petName)>29)petName=petName[..^1];
            }
        }
        byte attachment=attachType??(byte)(new GiftResourceScript(definition).Section("attach type") switch
        {"" or "`[free]`"=>0,"`[trade]`" or "`[avatar trade]`"=>1,"`[trade delete]`"=>2,"`[sealing]`"=>3,"`[sealing trade]`"=>4,"`[account]`"=>5,
            _=>throw new InvalidDataException("Gift special attachment requires its verified native mapping")});
        return new(template,abilities,model,period,attachment){InitialPetName=petName};
    }
    private static LocalSpecialTemplate AvatarModel(LocalSpecialTemplate template,string definition,uint model,ref long resourcePeriod,bool gmDirect)
    {
        if(model==0)throw new InvalidDataException("Gift avatar needs an explicit resource creation model");
        string models=CommerceResourceTexts.Block(definition,"avatar type select");
        var rows=Regex.Matches(models,@"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)((?:\s+`\[[^\]]+\]`)*)",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int consumed=rows.Count==0?0:rows[^1].Index+rows[^1].Length;
        if(!string.IsNullOrWhiteSpace(models[consumed..]))throw new InvalidDataException("Gift avatar creation models are malformed");
        uint count;string labels;
        if(rows.Count>=model)
        {
            var selected=rows[checked((int)model)-1];
            foreach(int field in new[]{2,3,5,6})
                // Direct GM creation does not purchase the declared gold-priced model.
                // Its period and socket columns remain subject to the complete factory.
                if(selected.Groups[field].Value!="0"&&!(gmDirect&&field==2))throw new InvalidDataException("Gift avatar creation model flags are unsupported");
            if(!long.TryParse(selected.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out long selectedPeriod) || selectedPeriod>int.MaxValue)
                throw new InvalidDataException("Gift avatar creation period is invalid");
            if(selectedPeriod!=0)
            {
                if(resourcePeriod!=0 && resourcePeriod!=selectedPeriod)throw new InvalidDataException("Gift avatar period differs from its creation model");
                resourcePeriod=selectedPeriod;
                // A gift selects the row's declared days, rather than the ordinary shop's
                // restricted 7/30-day policies. The package-period column remains independent.
                long seconds=selectedPeriod*86400;
                if(seconds>int.MaxValue)throw new InvalidDataException("Gift avatar model lifetime exceeds the native seconds range");
                if(template.RelativeLifetimeSeconds!=0&&template.RelativeLifetimeSeconds!=seconds)
                    throw new InvalidDataException("Gift avatar model conflicts with its own acquisition lifetime");
                template=template with {RelativeLifetimeSeconds=(uint)seconds};
            }
            if(!uint.TryParse(selected.Groups[7].Value,NumberStyles.None,CultureInfo.InvariantCulture,out count))
                throw new InvalidDataException("Gift avatar socket count is invalid");
            labels=selected.Groups[8].Value.Trim();
        }
        else if(model==4 && template.WornSlot is 9 or 10
            ||model==3&&template.WornSlot==9&&rows.Count==0&&HasDefaultAuraModel(definition))
        {
            // These PVF aura/weapon gifts declare model4 without a fourth cash-price row.
            labels=CommerceResourceTexts.Block(definition,"emblem socket default").Trim();
            count=checked((uint)Regex.Matches(labels,@"`\[[^\]]+\]`").Count);
            if(rows.Count>0)
            {
                if(rows.Count<3)throw new InvalidDataException("Gift avatar lacks its permanent creation model");
                foreach(int field in new[]{1,2,3,5,6,7})
                    if(rows[2].Groups[field].Value!="0")throw new InvalidDataException("Gift avatar permanent model flags are unsupported");
            }
        }
        else throw new InvalidDataException("Gift avatar creation model is absent");
        var tokens=Regex.Matches(labels,@"`\[([^\]]+)\]`");
        if(count>5 || tokens.Count!=count || !string.IsNullOrWhiteSpace(Regex.Replace(labels,@"`\[[^\]]+\]`","")))
            throw new InvalidDataException("Gift avatar initial socket layout is malformed");
        ushort[] types=tokens.Select(m=>(ushort)(m.Groups[1].Value switch
        {"A socket"=>1,"B socket"=>2,"C socket"=>4,"D socket"=>8,"S socket"=>16,"M socket"=>0xFFEF,
            _=>throw new InvalidDataException("Gift avatar initial socket type is unknown")})).ToArray();
        string declared=new GiftResourceScript(definition).Section("avatar emblem socket num");
        // 套装中的皮肤可以指定永久基础款。模板同时声明的双 M 孔属于另一款，
        // 只有两个型号都明确存在时才按礼包指定的无孔款创建，不能自动升级型号。
        bool baseSkin=template.WornSlot==8 && model==3 && count==0 && declared=="2"
            && rows.Count>=4 && rows[2].Groups[1].Value=="0" && resourcePeriod==0
            && rows[3].Groups[7].Value=="2" && new[]{1,2,3,5,6}.All(i=>rows[3].Groups[i].Value=="0")
            && Regex.IsMatch(rows[3].Groups[8].Value,@"^\s*`\[M socket\]`\s+`\[M socket\]`$");
        if(declared.Length>0 && (!uint.TryParse(declared,NumberStyles.None,CultureInfo.InvariantCulture,out uint expected) || expected!=count && !baseSkin))
            throw new InvalidDataException("Gift avatar socket count differs from its explicit declaration");
        bool mixed=types.Distinct().Count()>1;
        var result=template with {InitialAvatarSocketCount=checked((byte)count),InitialAvatarSocketType=types.Length==0||mixed?(ushort)0:types[0],
            InitialAvatarSocketLayout=mixed?new(types.ElementAtOrDefault(0),types.ElementAtOrDefault(1),types.ElementAtOrDefault(2),types.ElementAtOrDefault(3),types.ElementAtOrDefault(4)):null};
        if(!LocalSpecialAssetsRules.ValidTemplate(result))throw new InvalidDataException("Gift avatar complete creation template is invalid");return result;
    }
}
