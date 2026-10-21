using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalTeleportCatalog : ILocalTeleportCatalog
{
    private readonly LocalTeleportDefinition? _definition;
    public string? UnavailableReason {get;}
    public LocalTeleportCatalog(PvfResourceProvider provider)
    {
        try
        {
            var texts=new CommerceResourceTexts(provider);const uint id=490701707;
            string path=texts.Resolve("stackable",id),text=texts.Text(path);
            var script=new GiftResourceScript(text);
            if(script.Section("stackable type")!="`[teleport potion]` 0")
                throw new InvalidDataException("Teleport potion classification changed");
            var template=LocalPvfItemTemplates.ParseGm(id,false,text,texts.Hash(path))!;
            uint cooldown=uint.Parse(script.Section("cool time"),NumberStyles.None,CultureInfo.InvariantCulture);
            const string destinations="etc/seriaroom/seriaroomwarpinfo.etc";
            var points=ParseDestinations(texts.Text(destinations));
            _definition=new(template,cooldown,points,texts.Hash(destinations));
        }
        catch(Exception e) when(e is InvalidDataException or IOException or KeyNotFoundException or OverflowException or FormatException)
        {UnavailableReason=e.Message;}
    }
    public LocalTeleportDefinition? Get(uint id)=>_definition is not null&&id==_definition.Item.TemplateId?_definition:null;
    public static ImmutableArray<LocalTownPoint> ParseDestinations(string text)
    {
        var script=new GiftResourceScript(text);var rows=script.Fields.Where(f=>f.Name=="warp town").ToArray();
        if(rows.Length is <1 or >256)throw new InvalidDataException("Teleport destinations are missing or exceed their bounded capacity");
        var points=rows.Select(row=>
        {
            uint[] n=GiftResourceScript.Integers(row.Value);
            if(n.Length!=4||n[0]>255||n[1]>255||n[2]>short.MaxValue||n[3]>short.MaxValue)
                throw new InvalidDataException("Teleport destination tuple is invalid");
            return new LocalTownPoint((ushort)n[0],(ushort)n[1],(ushort)n[2],(ushort)n[3],5);
        }).ToImmutableArray();
        if(points.DistinctBy(p=>(p.Town,p.Area)).Count()!=points.Length)throw new InvalidDataException("Teleport destination is ambiguous");
        return points;
    }
}
