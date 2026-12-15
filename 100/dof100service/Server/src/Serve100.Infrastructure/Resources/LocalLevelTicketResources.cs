using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>等级券资源定义的解析与缓存。</summary>
public sealed class LocalLevelTicketResources:ILocalLevelTicketCatalog
{
    private ImmutableDictionary<uint,LocalLevelTicketDefinition> _definitions=ImmutableDictionary<uint,LocalLevelTicketDefinition>.Empty;
    public LocalLevelTicketDefinition? GetLevelTicket(uint template)=>_definitions.GetValueOrDefault(template);
    public void Prepare(LocalItemTemplate template,string text)
    {
        if(!IsTicket(text))return;
        try{_definitions=_definitions.SetItem(template.TemplateId,Parse(template,text));}
        catch(InvalidDataException){/* Acquisition does not imply a supported use contract. */}
    }
    public static LocalLevelTicketDefinition Parse(LocalItemTemplate template,string text)
    {
        var script=new GiftResourceScript(text);
        RequireMetadata(script);
        var acquired=LocalPvfGiftItemTemplates.Parse(template.TemplateId,false,text,template.ResourceHash);
        if(!LocalItemRules.ValidTemplate(template)||!LocalItemRules.SameBoxSourceTemplate(template,acquired))
            throw new InvalidDataException("Level ticket differs from its complete acquisition identity");
        return new(template,(byte)Number(script,"maximum level",99,99),Number(script,"cool time",0,int.MaxValue));
    }
    internal static bool IsTicket(string text)=>text.Contains("[level up ticket]",StringComparison.Ordinal)
        &&new GiftResourceScript(text).Section("action type")=="`[level up ticket]`";
    internal static bool CanAcquire(GiftResourceScript script)
    {
        if(script.Section("action type")!="`[level up ticket]`")return false;
        try{RequireMetadata(script);return true;}catch(InvalidDataException){return false;}
    }
    internal static void RequireMetadata(GiftResourceScript script)
    {
        string[] fields=["name","explain","flavor text","grade","rarity","usable job","attach type","cool time","icon","icon mark",
            "stackable type","move wav","minimum level","maximum level","action type","usable game server type","levelup range","stack limit","impossible contents",
            "expiration date","usable period","daily delete item","weekly delete item"];
        if(script.Fields.Any(f=>!fields.Contains(f.Name.TrimStart('/'),StringComparer.Ordinal))
            ||script.Fields.GroupBy(f=>f.Name).Any(g=>g.Count()!=1))throw new InvalidDataException("Level ticket has unsupported or repeated fields");
        foreach(string field in new[]{"usable job","action type","impossible contents"})
            if(script.Fields.Count(f=>f.Name==field)!=script.Fields.Count(f=>f.Name=="/"+field)||script.Section("/"+field).Length!=0)
                throw new InvalidDataException("Level ticket block is incomplete");
        if(script.Section("stackable type")!="`[etc]` 1"
            ||script.Section("action type")!="`[level up ticket]`"||script.Section("levelup range")!="1"
            ||script.Section("usable game server type") is not ("" or "-1")
            ||!Regex.IsMatch(script.Section("impossible contents"),@"^(?:`(?:hardcore mode|gift|ban redeemitem)`\s*)*$"))
            throw new InvalidDataException("Level ticket requires an unsupported action, range or server qualification");
        uint minimum=Number(script,"minimum level",1,99),maximum=Number(script,"maximum level",99,99);
        if(minimum==0||maximum<minimum)throw new InvalidDataException("Level ticket level range is invalid");
        Number(script,"cool time",0,int.MaxValue);
    }
    private static uint Number(GiftResourceScript script,string field,uint fallback,uint maximum)
        =>!script.Fields.Any(f=>f.Name==field)?fallback:uint.TryParse(script.Section(field),NumberStyles.None,CultureInfo.InvariantCulture,out uint n)&&n<=maximum
            ?n:throw new InvalidDataException("Level ticket scalar is invalid: "+field);
}
