using System.Globalization;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Permanent pet-effect grants only. The PVF describes the item, not an active in-game effect.</summary>
public static class GmPvfCreatureEffects
{
    // Docs/典藏版专项复查-20261222/30-物品动作逐件.tsv: all nine creature-effect
    // candidates. Verify against the loaded resource rather than trusting the ID or
    // scanning every stackable during startup. The two timed items must not be granted.
    private static readonly uint[] Candidates =
        [10156153,10158742,10306008,10309216,10310602,10317875,10321202,490014255,490022058];

    public static JsonElement Read(PvfResourceProvider resources)
    {
        var rows=new List<object>();
        IReadOnlyDictionary<long,string> index;
        try { index=resources.ReadCommerceIndex("stackable").Entries; }
        catch(Exception ex) when(ResourceUnavailable(ex)) { return JsonSerializer.SerializeToElement(rows); }
        foreach(uint itemId in Candidates)
        {
            if(!index.TryGetValue(itemId,out var path))continue;
            try
            {
                string text=resources.ReadText(path,1024*1024);
                var fields=new GiftResourceScript(text);
                const string action="`[creature effect]` ";
                string effect=fields.Section("action type");
                if(fields.Section("stackable type")!="`[unlimited waste]` 0"
                    ||!effect.StartsWith(action,StringComparison.Ordinal)
                    ||!int.TryParse(effect.AsSpan(action.Length).Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out int durationMilliseconds)
                    ||durationMilliseconds<=0
                    ||!int.TryParse(fields.Section("cool time"),NumberStyles.None,CultureInfo.InvariantCulture,out int cooldownMilliseconds)
                    ||fields.Fields.Any(f=>f.Name is "expiration date" or "usable period" or "need material"))continue;
                var template=LocalPvfItemTemplates.ParseGm(itemId,false,text,resources.Probe(path).Sha256);
                if(template is not {Kind:LocalItemKind.Stackable,FirstBagSlot:65,DailyDeletion:false,
                    WeeklyDeletionDay:null,ResourceExpiration:null,InitialSealed:false})continue;
                string name=resources.LocalizedText(fields.Section("name").Trim('`')).Trim();
                if(name.StartsWith("name_",StringComparison.Ordinal)||name.StartsWith('<'))name="";
                rows.Add(new {itemId,name,durationMilliseconds,cooldownMilliseconds});
            }
            catch(Exception ex) when(ResourceUnavailable(ex))
            {
                // A retired or malformed candidate must not hide the other valid items.
            }
        }
        return JsonSerializer.SerializeToElement(rows);
    }

    private static bool ResourceUnavailable(Exception ex)=>ex is IOException or InvalidDataException
        or ArgumentException or OverflowException or InvalidOperationException or UnauthorizedAccessException;
}
