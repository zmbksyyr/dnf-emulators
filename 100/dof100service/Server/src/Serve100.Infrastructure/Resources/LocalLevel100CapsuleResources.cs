using System.Collections.Immutable;
using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public static class LocalLevel100CapsuleResources
{
    public static LocalLevel100CapsuleDefinition Parse(LocalItemTemplate template,string definition)
    {
        var script=new GiftResourceScript(definition);
        uint Number(string field)=>uint.TryParse(script.Section(field),NumberStyles.None,CultureInfo.InvariantCulture,out uint value)
            ?value:throw new InvalidDataException("Capsule scalar is malformed: "+field);
        if(template.TemplateId!=LocalLevel100CapsuleRules.TemplateId||!template.PvfGiftItem
            ||script.Section("stackable type")!="`[etc]` 0"||script.Section("action type")!="`[jumping lv]`"
            ||script.Section("usable job")!="`[all]`"||Number("minimum level")!=1)
            throw new InvalidDataException("Unsupported level100 capsule identity or native action");
        uint maximum=Number("maximum level");
        if(maximum is not (85 or 99)||script.Section("increase status type")!=$"`[levelUpByTable]` 1 {maximum} 100"
            ||script.Section("action usable place")!="`[seria room]`")
            throw new InvalidDataException("Unsupported level100 capsule growth or scene policy");
        string[] known=["name","explain","flavor text","grade","rarity","usable job","attach type","minimum level","icon",
            "stackable type","item group name","move wav","maximum level","expiration date","action type","increase status type",
            "action usable place","display exp up result level","display new area ui","stack limit","price","value","cool time"];
        var unknown=script.Fields.Where(f=>!f.Name.StartsWith('/')&&!known.Contains(f.Name,StringComparer.Ordinal)).Select(f=>f.Name).Distinct().ToArray();
        return new(template,LocalLevel100CapsuleRules.NativeAction,100,script.Section("cool time").Length==0?0:Number("cool time"),["seria room"])
        {MaximumLevel=(byte)maximum,UnsupportedReason=unknown.Length==0?null:"Unsupported capsule metadata: "+string.Join(", ",unknown)};
    }
}
