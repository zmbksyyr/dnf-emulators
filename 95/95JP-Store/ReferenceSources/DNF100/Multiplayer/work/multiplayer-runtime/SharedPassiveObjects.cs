using System.Security.Cryptography;
using System.Text.Json;

namespace Dnf100.Multiplayer;

// The per-room fingerprint and resource-slot bound follow ServerS5A9
// GameSession.QuestScene.cs and PartyDungeonInstance.ObservePassive (b113652),
// adapted to the 100 native carrier. Ordinary scenes accept any admitted member;
// only specific raid mechanisms in the upstream impose a leader requirement.
// Only native C39 commits quest/clear effects; this ledger never creates assets.
internal sealed class SharedPassiveObjects
{
    internal sealed class Fact(Guid world,uint map,NativePassiveDeathReport report)
    {
        internal readonly Guid Id=Guid.NewGuid(),World=world;
        internal readonly uint Map=map;
        internal readonly NativePassiveDeathReport Report=report;
        internal bool Completed;
    }
    private static readonly Dictionary<uint,Dictionary<uint,int>> catalog=Load();
    private readonly Dictionary<(Guid World,string Fingerprint),Fact> facts=[];
    private readonly Dictionary<(Guid World,uint Code),int> counts=[];
    internal static int Capacity(uint map,uint code)=>catalog.TryGetValue(map,out var codes)?codes.GetValueOrDefault(code):0;

    internal Fact? Report(Guid world,uint map,NativePassiveDeathReport report,bool reporterAdmitted,out bool fresh,int? authoredCapacity=null)
    {
        fresh=false;if(world==Guid.Empty||!reporterAdmitted)return null;
        var key=(world,Convert.ToHexString(SHA256.HashData(report.ForCarrier())));
        if(facts.TryGetValue(key,out var existing))return existing.Map==map?existing:null;
        int capacity=authoredCapacity??Capacity(map,report.Code);
        var quota=(world,report.Code);
        if(capacity==0||counts.GetValueOrDefault(quota)>=capacity||facts.Count>=4096)return null;
        var fact=new Fact(world,map,report);facts.Add(key,fact);counts[quota]=counts.GetValueOrDefault(quota)+1;fresh=true;
        return fact;
    }

    private static Dictionary<uint,Dictionary<uint,int>> Load()
    {
        using var doc=JsonDocument.Parse(typeof(SharedPassiveObjects).Assembly.GetManifestResourceStream("Dnf100.StaticPassiveMaps")!);
        if(doc.RootElement.GetProperty("schema").GetString()!="Dnf100.StaticPassiveMaps/v1")throw new InvalidDataException("Static object resource schema differs");
        var result=new Dictionary<uint,Dictionary<uint,int>>();
        foreach(var row in doc.RootElement.GetProperty("maps").EnumerateArray())
        {
            uint map=row.GetProperty("map").GetUInt32();
            if(map==0||row.GetProperty("source").GetProperty("ResourceId").GetUInt32()!=map)throw new InvalidDataException("Static object map identity differs");
            var objects=row.GetProperty("objects").EnumerateArray().ToArray();
            if(objects.Length>4096||objects.Select(r=>r.GetProperty("DefinitionIndex").GetUInt32()).Distinct().Count()!=objects.Length)
                throw new InvalidDataException("Static object resource slots differ");
            var codes=objects.GroupBy(o=>o.GetProperty("Code").GetUInt32()).ToDictionary(g=>g.Key,g=>g.Count());
            if(codes.Keys.Any(k=>k is 0 or >int.MaxValue))throw new InvalidDataException("Static object resource code differs");
            result.Add(map,codes);
        }
        return result;
    }
}
