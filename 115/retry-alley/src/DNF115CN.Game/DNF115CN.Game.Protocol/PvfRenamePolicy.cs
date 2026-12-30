#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

// 56.2.17.0 PVF name tables. [SERVER_POLICY] Free local renames, no cooldown.
public sealed class PvfRenamePolicy
{
    private static readonly Lazy<PvfRenamePolicy> Current = new(() => new(PvfGameContent.Current
        ?? throw new InvalidOperationException("PVF content is unavailable")));
    public static PvfRenamePolicy Live => Current.Value;
    private readonly HashSet<string> denied = new(StringComparer.OrdinalIgnoreCase);
    private readonly (int Low,int High)[] ranges;
    public int ReleaseSeconds { get; }
    public int PurchaseMinimumLevel { get; }
    public PvfRenamePolicy(PvfGameContent live)
    {
        JsonElement invalid=PvfDocuments.Sections(live.Documents.Tokens("etc/invalidname.etc"));
        JsonElement slang=PvfDocuments.Sections(live.Documents.Tokens("etc/slangname.etc"));
        JsonElement change=PvfDocuments.Sections(live.Documents.Tokens("etc/chn_changecharacname.etc"));
        var intervals=new List<(int,int)>();
        foreach(var field in invalid.EnumerateObject())
        {
            var values=field.Value.EnumerateArray().SelectMany(x=>x.EnumerateArray()).ToArray();
            if(field.Name is "[one byte]" or "[two byte]")
                foreach(var n in values.Where(x=>x.ValueKind==JsonValueKind.Number)) intervals.Add((n.GetInt32(),n.GetInt32()));
            if(field.Name is "[one byte range]" or "[two byte range]")
                for(int i=0;i+1<values.Length;i+=2) intervals.Add((values[i].GetInt32(),values[i+1].GetInt32()));
            foreach(var s in values.Where(x=>x.ValueKind==JsonValueKind.String))
                if(!string.IsNullOrWhiteSpace(s.GetString())) denied.Add(s.GetString()!);
        }
        foreach(var field in slang.EnumerateObject().Where(x=>x.Name=="[SLANG]"))
            foreach(var s in field.Value.EnumerateArray().SelectMany(x=>x.EnumerateArray()).Where(x=>x.ValueKind==JsonValueKind.String))
                if(!string.IsNullOrWhiteSpace(s.GetString())) denied.Add(s.GetString()!);
        ranges=intervals.ToArray();
        int First(string key,int fallback) => change.TryGetProperty(key,out var v) && v.GetArrayLength()>0
            && v[0].GetArrayLength()>0 ? v[0][0].GetInt32() : fallback;
        PurchaseMinimumLevel=First("[buy charac min level]",30);
        ReleaseSeconds=checked(86400*First("[reuse charac name interval day]",180));
    }
    public bool Accept(string text,byte[] bytes,int maximum)
    {
        if(bytes.Length<1 || bytes.Length>maximum || text.Length==0
            || text.Any(c=>!char.IsLetterOrDigit(c) && c!='_') || denied.Any(s=>text.Contains(s,StringComparison.OrdinalIgnoreCase))) return false;
        for(int i=0;i<bytes.Length;i++)
        {
            int code=bytes[i];
            if(code>=0x81 && i+1<bytes.Length) code=(code<<8)|bytes[++i];
            if(ranges.Any(r=>code>=r.Low && code<=r.High)) return false;
        }
        return true;
    }
}
