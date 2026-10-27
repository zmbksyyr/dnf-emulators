using System.Globalization;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

/// <summary>Intact action sources; acquisition does not execute their later target or slot action.</summary>
internal static class LocalPvfActionSourceAcquisition
{
    private static readonly HashSet<string> Fields=new(StringComparer.Ordinal)
    {
        "name","explain","explain detail","flavor text","grade","rarity","usable job","/usable job",
        "attach type","minimum level","stack limit","usable period","expiration date","daily delete item","weekly delete item",
        "icon","icon mark","field image","move wav","stackable type","action type","/action type","use action packet",
        "action usable place","/action usable place","need material","/need material","daily purchase limit","purchase limit","/purchase limit",
        "string data","/string data","int data","/int data","stackable action limit indexes","/stackable action limit indexes","cool time","cooltime group",
        "item category","/item category","price","value"
    };

    internal static bool RequireMetadata(GiftResourceScript script)
    {
        // Other existing source families keep their own acquisition contracts.
        bool candidate=script.Fields.Any(field=>field.Name=="action type"
            &&Regex.IsMatch(field.Value,@"^`\[(?:open creature skin slot|change avatar)\]`(?:\s|$)",RegexOptions.CultureInvariant));
        if(!candidate)return false;
        if(script.Fields.FirstOrDefault(field=>!Fields.Contains(field.Name)) is {} unsupported)
            throw new InvalidDataException("Action source has unsupported acquisition metadata: "+unsupported.Name);
        if(script.Fields.GroupBy(field=>field.Name,StringComparer.Ordinal).Any(group=>group.Key!="int data"&&group.Count()!=1))
            throw new InvalidDataException("Action source has duplicated metadata");
        foreach(string field in new[]{"price","value"})
            if(script.Fields.Any(f=>f.Name==field)
                &&!uint.TryParse(script.Section(field),NumberStyles.None,CultureInfo.InvariantCulture,out _))
                throw new InvalidDataException("Action source monetary metadata must be an unsigned integer: "+field);
        string action=Block(script,"action type",true);
        bool skin=action=="`[open creature skin slot]`";
        var conversion=Regex.Match(action,@"^`\[change avatar\]`\s+(.+)$",RegexOptions.CultureInvariant|RegexOptions.Singleline);
        if(!skin&&!conversion.Success)throw new InvalidDataException("Action source parameters are incomplete");
        string category=Block(script,"item category");
        if(category.Length!=0&&(!skin||category!="`event`"))
            throw new InvalidDataException("Action source item category is outside the verified event-ticket metadata");
        if(script.Section("stackable type")!=(skin?"`[etc]` 1":"`[etc]` 0"))
            throw new InvalidDataException("Action source requires its complete native stackable type");

        if(skin)
        {
            if(script.Fields.Any(field=>field.Name is "stackable action limit indexes" or "/stackable action limit indexes" or "int data" or "/int data" or "string data" or "/string data"))
                throw new InvalidDataException("Pet skin-slot source has unsupported additional action data");
        }
        else
        {
            // 052F211B reads the action and consecutive signed I32 parameters into resource7F0.
            // This acquisition class covers the complete fixed conversion rows observed here.
            int[] values=SignedList(conversion.Groups[1].Value);
            if(values.Length%4!=0||Enumerable.Range(0,values.Length/4).Any(index=>values[index*4]<=0||values[index*4+1]<=0
                ||values[index*4+2]!=0||values[index*4+3]!=5)
                ||Enumerable.Range(0,values.Length/4).Select(index=>values[index*4]).Distinct().Count()!=values.Length/4)
                throw new InvalidDataException("Avatar conversion source requires unique complete native conversion rows");
            string limits=Block(script,"stackable action limit indexes");
            if(limits.Length!=0)
            {
                int[] indexes=SignedList(limits);
                if(indexes.Any(value=>value<=0)||indexes.Distinct().Count()!=indexes.Length
                    ||!Enumerable.Range(0,values.Length/4).Select(index=>values[index*4]).ToHashSet().IsSupersetOf(indexes))
                    throw new InvalidDataException("Avatar conversion source action indexes do not match its conversion rows");
            }
            string strings=Block(script,"string data");
            if(strings.Length!=0&&!Regex.IsMatch(strings,@"^(?:`[^`]*`\s*)+$",RegexOptions.CultureInvariant))
                throw new InvalidDataException("Action source string-data block is malformed");
            var data=script.Fields.Where(field=>field.Name is "int data" or "/int data").ToArray();
            if(data.Length!=0)
            {
                var fields=script.Fields.ToArray();
                // Native052F0FA3 reads I32 until a non-integer token; this PVF also uses
                // a repeated empty [int data] marker to terminate that same resource list.
                if(data.Length!=2||data[0].Name!="int data"||data[1].Value.Length!=0
                    ||Array.IndexOf(fields,data[1])!=Array.IndexOf(fields,data[0])+1)
                    throw new InvalidDataException("Action source integer-data block is incomplete");
                SignedList(data[0].Value);
            }
        }
        if(script.Fields.Any(field=>field.Name=="use action packet")&&script.Section("use action packet") is not ("0" or "1"))
            throw new InvalidDataException("Action source use-packet flag is outside the verified boolean grammar");
        string places=Block(script,"action usable place");
        if(places.Length!=0&&!Regex.IsMatch(places,@"^(?:`\[(?:village|seria room|dont use assult)\]`\s*)+$",RegexOptions.CultureInvariant))
            throw new InvalidDataException("Action source use-place list is outside the verified resource grammar");
        string materials=Block(script,"need material");
        if(materials.Length!=0)
        {
            var values=SignedList(materials);
            if(values.Length%2!=0||values.Any(value=>value<=0)
                ||Enumerable.Range(0,values.Length/2).Select(index=>values[index*2]).Distinct().Count()!=values.Length/2)
                throw new InvalidDataException("Action source NPC materials are invalid or duplicated");
        }
        LocalPvfNpcSourcePurchaseMetadata.RequireCashAcquisition(script);
        return true;
    }

    private static string Block(GiftResourceScript script,string name,bool required=false)
    {
        var fields=script.Fields.ToArray();var starts=fields.Where(field=>field.Name==name).ToArray();
        var ends=fields.Where(field=>field.Name=="/"+name).ToArray();
        if(starts.Length==0&&ends.Length==0&&!required)return "";
        if(starts.Length!=1||ends.Length!=1||starts[0].Value.Length==0||ends[0].Value.Length!=0
            ||Array.IndexOf(fields,ends[0])!=Array.IndexOf(fields,starts[0])+1)
            throw new InvalidDataException("Action source block is absent, duplicated or incomplete: "+name);
        return starts[0].Value;
    }

    private static int[] SignedList(string value)
    {
        if(!Regex.IsMatch(value,@"^[+-]?\d+(?:\s+[+-]?\d+)*$",RegexOptions.CultureInvariant))
            throw new InvalidDataException("Action source integer-list grammar is invalid");
        string[] values=value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(values.Length>65536)throw new InvalidDataException("Action source integer list exceeds its acquisition bound");
        return values.Select(text=>int.TryParse(text,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int result)
            ?result:throw new InvalidDataException("Action source integer exceeds native signed I32")).ToArray();
    }
}
