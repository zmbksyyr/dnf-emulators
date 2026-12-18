using System.Reflection;
using System.Text.Json;

namespace Dnf100.Multiplayer;
internal static class TownSceneCatalog
{
    internal static readonly string[] PublicAreas=Load();
    private static string[] Load()
    {
        using var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Dnf100.TownScenes")??throw new InvalidDataException("Missing PVF town scene manifest");
        using var document=JsonDocument.Parse(stream);var root=document.RootElement;
        if(root.GetProperty("pvfSha256").GetString()!="8d305cf207b2372a4e73fd308f3964eccfcdcd65f7a2f097b22c42c70ef3a465")throw new InvalidDataException("Town catalog resource identity differs");
        var scenes=root.GetProperty("scenes").EnumerateArray().ToArray();
        var areas=root.GetProperty("publicAreas").EnumerateArray().Select(x=>x.GetString()!).ToArray();
        var expected=scenes.Where(x=>x.GetProperty("kind").GetString()=="public-town").Select(x=>$"{x.GetProperty("town").GetInt32()}/{x.GetProperty("area").GetInt32()}").ToHashSet();
        if(areas.Length!=expected.Count||!expected.SetEquals(areas)||areas.Contains("38/1"))throw new InvalidDataException("Invalid public town manifest");
        return areas;
    }
    internal static async Task Test()
    {
        int delivered=0;var a=new MirrorPeer(Guid.NewGuid(),_=>Task.CompletedTask);
        var b=new MirrorPeer(Guid.NewGuid(),rows=>{delivered+=rows.Count(r=>r.Opcode==2&&r.Body[0]==0);return Task.CompletedTask;});
        var mirror=new TownMirror(PublicAreas,_=>{});
        await mirror.Add(a);await mirror.Add(b);
        await mirror.Server(a,0,2,TownMirrorTests.Profile(41));await mirror.Server(b,0,2,TownMirrorTests.Profile(42));
        foreach(string value in PublicAreas){
            var parts=value.Split('/');uint town=uint.Parse(parts[0]);byte area=byte.Parse(parts[1]);
            await mirror.Server(a,0,23,TownMirrorTests.Placement(41,town,area));await mirror.Server(a,0,24,TownMirrorTests.ActorList(41,town,area));
            int before=delivered;
            await mirror.Server(b,0,23,TownMirrorTests.Placement(42,town,area));await mirror.Server(b,0,24,TownMirrorTests.ActorList(42,town,area));
            if(delivered<=before)throw new Exception("Public native town did not publish its peer: "+value);
        }
        foreach(var (town,area) in new[]{(38u,(byte)1),(8u,(byte)0),(10u,(byte)1),(39u,(byte)8),(83u,(byte)0),(98u,(byte)0),(101u,(byte)0)}){
            await mirror.Server(a,0,23,TownMirrorTests.Placement(41,town,area));await mirror.Server(a,0,24,TownMirrorTests.ActorList(41,town,area));
            int before=delivered;await mirror.Server(b,0,23,TownMirrorTests.Placement(42,town,area));await mirror.Server(b,0,24,TownMirrorTests.ActorList(42,town,area));
            if(delivered!=before)throw new Exception("Private or content-owned scene leaked into ordinary presence");
        }
        await mirror.Remove(a);await mirror.Remove(b);
        Console.WriteLine(JsonSerializer.Serialize(new{townCatalogPassed=true,pvfIdentityPinned=true,publicAreas=PublicAreas.Length,publicTowns=PublicAreas.Select(x=>x.Split('/')[0]).Distinct().Count(),privateSceneIsolation=true}));
    }
}
