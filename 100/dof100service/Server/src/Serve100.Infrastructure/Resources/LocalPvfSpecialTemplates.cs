using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Explicit startup IDs only; no PVF parsing or resource lookup inside a move owner.</summary>
public sealed class LocalPvfSpecialTemplates(PvfResourceProvider provider)
{
    private readonly CommerceResourceTexts _resources=new(provider);
    private ImmutableDictionary<uint,LocalSpecialTemplate> _templates=ImmutableDictionary<uint,LocalSpecialTemplate>.Empty;
    public LocalSpecialTemplate? Get(uint template)=>_templates.GetValueOrDefault(template);
    public int Prepare(IEnumerable<uint> ids)
    {
        var next=_templates.ToBuilder();foreach(uint id in ids.Distinct())
        {
            if(next.ContainsKey(id))continue;string path=_resources.Resolve("equipment",id);
            try{next[id]=Parse(id,_resources.Text(path),_resources.Hash(path));}catch(InvalidDataException){ }
        }
        _templates=next.ToImmutable();return _templates.Count;
    }
    public static LocalSpecialTemplate Parse(uint id,string definition,string hash)
    {
        definition=definition.Replace("\r","");
        var script=new GiftResourceScript(definition);
        var type=Regex.Match(script.Last("equipment type"),@"^`\[([^\]]+)\]`(?:\s+\d+)?$");
        if(!type.Success)throw new InvalidDataException("Special equipment type grammar is unsupported");
        string label=type.Groups[1].Value.ToLowerInvariant();string[] avatars=["hat avatar","hair avatar","face avatar","coat avatar","pants avatar","shoes avatar","breast avatar","waist avatar","skin avatar","aurora avatar","weapon avatar","aura skin avatar"];
        int avatar=Array.IndexOf(avatars,label);LocalSpecialItemKind kind;ushort slot;
        if(avatar>=0){kind=LocalSpecialItemKind.Avatar;slot=(ushort)avatar;}
        else if(label=="creature"){kind=LocalSpecialItemKind.Pet;slot=26;}
        else{kind=LocalSpecialItemKind.PetArtifact;slot=label switch{"artifact red"=>27,"artifact blue"=>28,"artifact green"=>29,_=>throw new InvalidDataException("Unknown special detail owner")};}
        uint Read(string section,uint fallback,uint maximum)
            =>uint.TryParse(script.Last(section),NumberStyles.None,CultureInfo.InvariantCulture,out uint value)&&value>0?Math.Min(value,maximum):fallback;
        // The ordinary source move supports a complete instance regardless of missing creation options; exact subtype owns its slot.
        ushort jobs=ushort.MaxValue;string usable=CommerceResourceTexts.Section(definition,"usable job");
        if(usable.Trim().Length>0)
        {
            var ordinary="[stackable type]\n`[material]` 0\n[usable job]\n"+usable+"\n";
            jobs=LocalPvfItemTemplates.Parse(id,false,ordinary,hash).UsableJobs;
        }
        var result=new LocalSpecialTemplate(id,kind,slot,kind==LocalSpecialItemKind.Pet?(ushort)0:(ushort)Read("durability",45,ushort.MaxValue),(byte)Read("minimum level",1,255),jobs,hash);
        if(!LocalSpecialAssetsRules.ValidTemplate(result))throw new InvalidDataException("Special template is invalid");return result;
    }
    public static LocalSpecialTemplate ParseGift(uint id,string definition,string hash,out long resourcePeriod,uint verifiedLifetimeSeconds=0)
    {
        definition=definition.Replace("\r","");
        var script=new GiftResourceScript(definition);string period=script.Last("usable period");
        resourcePeriod=long.TryParse(period,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out long days)&&days is >=0 and <=int.MaxValue/86400?days:0;
        long? absolute=LocalPvfItemTemplates.Deadline(script.Last("expiration date"))??LocalPvfItemTemplates.Deadline(period);
        bool daily=script.Fields.Any(f=>f.Name=="daily delete item")&&script.Last("daily delete item")!="0";
        byte? weekly=!daily&&byte.TryParse(script.Last("weekly delete item"),NumberStyles.None,CultureInfo.InvariantCulture,out byte day)&&day<=6?day:null;
        string plain=definition;
        foreach(var field in script.Fields.Where(f=>f.Name is "usable period" or "expiration date" or "daily delete item" or "weekly delete item").OrderByDescending(f=>f.Start))
            plain=plain.Remove(field.Start,field.End-field.Start);
        var result=Parse(id,plain,hash) with {ResourceExpiration=absolute,RelativeLifetimeSeconds=verifiedLifetimeSeconds,
            DailyDeletion=daily,WeeklyDeletionDay=weekly,InitialSealed=script.Last("attach type") is "`[sealing]`" or "`[sealing trade]`"};
        if(!LocalSpecialAssetsRules.ValidTemplate(result))throw new InvalidDataException("Gift special lifetime is invalid");return result;
    }
}
