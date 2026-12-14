using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>直升 100 级胶囊的资源定义解析。</summary>
public static class LocalLevel100CapsuleResources
{
    public static LocalLevel100CapsuleDefinition Parse(LocalItemTemplate template,string definition)
    {
        var script=new GiftResourceScript(definition);
        foreach(var field in script.Fields.GroupBy(f=>f.Name,StringComparer.Ordinal))
            if(field.Count()!=1)throw new InvalidDataException("Capsule field is repeated: "+field.Key);
        foreach(string field in new[]{"usable job","action type","increase status type","action usable place","item category","impossible contents","need material"})
        {
            int opens=script.Fields.Count(f=>f.Name==field),closes=script.Fields.Count(f=>f.Name=="/"+field);
            if(opens!=closes||script.Section("/"+field).Length!=0)
                throw new InvalidDataException("Capsule block is incomplete: "+field);
        }
        uint Number(string field,uint? fallback=null,uint maximum=uint.MaxValue)
        {
            if(!script.Fields.Any(f=>f.Name==field)&&fallback is {} missing)return missing;
            return uint.TryParse(script.Section(field),NumberStyles.None,CultureInfo.InvariantCulture,out uint value)&&value<=maximum
                ?value:throw new InvalidDataException("Capsule scalar is malformed: "+field);
        }
        if(!LocalItemRules.ValidTemplate(template)||!template.PvfGiftItem||template.Kind!=LocalItemKind.Stackable
            ||template.FirstBagSlot!=65||template.LastBagSlot!=120||script.Section("stackable type")!="`[etc]` 0"
            ||script.Section("action type")!="`[jumping lv]`"||script.Section("item group name") is not ("" or "`potion`"))
            throw new InvalidDataException("Unsupported level capsule core or native action");
        var acquired=LocalPvfGiftItemTemplates.Parse(template.TemplateId,false,definition,template.ResourceHash);
        if(!LocalItemRules.SameBoxSourceTemplate(template,acquired))
            throw new InvalidDataException("Capsule differs from its complete acquisition template");
        uint minimum=Number("minimum level",1,99),maximum=Number("maximum level",maximum:99);
        var effect=Regex.Match(script.Section("increase status type"),@"^`\[levelUpByTable\]`\s+(\d+)\s+(\d+)\s+(\d+)$");
        if(!effect.Success)throw new InvalidDataException("Capsule requires one complete verified level target row");
        uint[] row=GiftResourceScript.Integers(string.Join(" ",effect.Groups.Cast<Group>().Skip(1).Select(g=>g.Value)));
        if(row[0]==0||row[0]>row[1]||row[1]!=maximum||row[2]<=maximum||row[2]>LocalProgressionRules.MaximumLevel
            ||minimum!=template.MinimumLevel||minimum<row[0]||minimum>maximum)
            throw new InvalidDataException("Capsule target and usable level range are inconsistent");
        var places=Tags(script.Section("action usable place"));
        bool forbidScene8=places.Contains("[dont use assult]");
        if(!places.Where(p=>p!="[dont use assult]").SequenceEqual(new[]{"[seria room]"}))
            throw new InvalidDataException("Capsule requires an unsupported scene restriction");
        foreach(string content in Tags(script.Section("impossible contents")))
            if(content is not ("ban redeemitem" or "hardcore mode"))
                throw new InvalidDataException("Capsule requires an unsupported content restriction");
        if(Tags(script.Section("item category")).Any(t=>t!="event"))
            throw new InvalidDataException("Capsule requires an unsupported item category");
        if(Number("display exp up result level",1,1)>1||Number("display new area ui",0)!=0)
            throw new InvalidDataException("Capsule preview policy is unsupported");
        if(script.Fields.Any(f=>f.Name=="need material"))
        {
            uint[] materials=GiftResourceScript.Integers(script.Section("need material"));
            if(materials.Length==0||materials.Length%2!=0||materials.Any(n=>n is 0 or >int.MaxValue))
                throw new InvalidDataException("Capsule purchase material metadata is malformed");
        }
        if(script.Fields.Any(f=>f.Name=="daily purchase limit"))
        {
            var limit=Regex.Match(script.Section("daily purchase limit"),@"^`account` ([1-9]\d*)$");
            if(!limit.Success||!uint.TryParse(limit.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint count)||count>int.MaxValue)
                throw new InvalidDataException("Capsule daily purchase limit is unsupported");
        }
        string[] known=["name","explain","flavor text","grade","rarity","usable job","attach type","minimum level","icon","icon mark","field image",
            "stackable type","item group name","move wav","maximum level","expiration date","action type","increase status type",
            "action usable place","display exp up result level","display new area ui","stack limit","price","value","cool time","cooltime group",
            "usable period","item category","impossible contents","need material","daily purchase limit"];
        var unknown=script.Fields.Where(f=>!known.Contains(f.Name.TrimStart('/'),StringComparer.Ordinal)).Select(f=>f.Name).Distinct().ToArray();
        return new(template,LocalLevel100CapsuleRules.NativeAction,(byte)row[2],Number("cool time",0,int.MaxValue),["seria room"])
        {MaximumLevel=(byte)maximum,ForbidScene8=forbidScene8,CooldownGroup=script.Fields.Any(f=>f.Name=="cooltime group")?Number("cooltime group"):null,
            UnsupportedReason=unknown.Length==0?null:"Unsupported capsule metadata: "+string.Join(", ",unknown)};
    }
    private static ImmutableArray<string> Tags(string text)
    {
        if(text.Length==0)return [];
        var matches=Regex.Matches(text,@"\G\s*`([^`]+)`\s*");
        if(matches.Count==0||matches[^1].Index+matches[^1].Length!=text.Length)
            throw new InvalidDataException("Capsule tag list is malformed");
        var tags=matches.Select(m=>m.Groups[1].Value).ToImmutableArray();
        if(tags.Distinct().Count()!=tags.Length)throw new InvalidDataException("Capsule tag is repeated");
        return tags;
    }
}
