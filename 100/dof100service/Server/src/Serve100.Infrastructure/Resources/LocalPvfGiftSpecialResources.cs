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
        var template=LocalPvfSpecialTemplates.ParseGift(id,definition,hash,out long ownPeriod,verifiedLifetimeSeconds);
        // 正数是有效天数，-1 和 0 都是永久。
        long period=resourcePeriod is >0 and <=int.MaxValue/86400?resourcePeriod:Math.Max(0,ownPeriod);
        if(period>0&&(template.RelativeLifetimeSeconds==0||resourcePeriod>0))
            template=template with {RelativeLifetimeSeconds=(uint)(Math.Min(period,int.MaxValue/86400)*86400)};
        var abilities=ImmutableDictionary<byte,ushort>.Empty;string petName="";
        if(template.Kind==LocalSpecialItemKind.Avatar)
        {
            template=AvatarModel(template,definition,model,ref period);
            abilities=Abilities(definition,cases,gmDirect);
        }
        else
        {
            model=0;
            if(template.Kind==LocalSpecialItemKind.Pet)
            {
                petName=new GiftResourceScript(definition).Section("name").Trim('`');
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);var encoding=Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
                while(encoding.GetByteCount(petName)>29)petName=petName[..^1];
            }
        }
        return new(template,abilities,model,period,attachType??Attachment(new GiftResourceScript(definition).Last("attach type"))){InitialPetName=petName};
    }
    internal static byte Attachment(string value)=>value switch
    {
        "" or "`[free]`"=>0,"`[trade]`" or "`[avatar trade]`"=>1,"`[trade delete]`"=>2,"`[sealing]`"=>3,"`[sealing trade]`"=>4,
        "`[trade limit]`"=>7,"`[trade limit account]`"=>8,_=>5
    };
    // 读不出的属性表按没有可选属性处理，不影响取得装扮。
    private static ImmutableDictionary<byte,ushort> Abilities(string definition,IReadOnlyDictionary<uint,ImmutableDictionary<byte,ushort>>? cases,bool gmDirect)
    {
        try{return LocalCashAvatarCatalog.ParseSelectedAbilities(definition,cases??ImmutableDictionary<uint,ImmutableDictionary<byte,ushort>>.Empty,true);}
        catch(InvalidDataException){return ImmutableDictionary<byte,ushort>.Empty.Add(0,ushort.MaxValue);}
    }
    // 按礼包指定的型号取孔位；没有这一型号时用永久款，再没有就用默认孔位。
    private static LocalSpecialTemplate AvatarModel(LocalSpecialTemplate template,string definition,uint model,ref long period)
    {
        var script=new GiftResourceScript(definition);
        var rows=Regex.Matches(script.Last("avatar type select"),@"(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)((?:\s+`\[[^\]]+\]`)*)",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        var row=model>0&&rows.Count>=model?rows[(int)model-1]:rows.LastOrDefault(r=>r.Groups[1].Value=="0")??rows.LastOrDefault();
        string labels=row?.Groups[8].Value??script.Last("emblem socket default");
        if(period==0&&model>0&&rows.Count>=model&&uint.TryParse(row!.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint days)
            &&days is >0 and <=int.MaxValue/86400u)
        {
            period=days;template=template with {RelativeLifetimeSeconds=days*86400};
        }
        ushort[] types=Regex.Matches(labels,@"`\[([ABCDSM]) socket\]`").Take(5).Select(m=>(ushort)(m.Groups[1].Value switch
            {"A"=>1,"B"=>2,"C"=>4,"D"=>8,"S"=>16,_=>0xFFEF})).ToArray();
        bool mixed=types.Distinct().Count()>1;
        var result=template with {InitialAvatarSocketCount=(byte)types.Length,InitialAvatarSocketType=types.Length==0||mixed?(ushort)0:types[0],
            InitialAvatarSocketLayout=mixed?new(types.ElementAtOrDefault(0),types.ElementAtOrDefault(1),types.ElementAtOrDefault(2),types.ElementAtOrDefault(3),types.ElementAtOrDefault(4)):null};
        return LocalSpecialAssetsRules.ValidTemplate(result)?result:template with {InitialAvatarSocketCount=0,InitialAvatarSocketType=0,InitialAvatarSocketLayout=null};
    }
}
