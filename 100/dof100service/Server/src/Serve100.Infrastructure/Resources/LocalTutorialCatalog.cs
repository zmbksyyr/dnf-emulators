using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Prepared before admission. Get performs no resource IO on the session owner.
public sealed class LocalTutorialCatalog(PvfResourceProvider resources):ILocalTutorialCatalog
{
    private ImmutableDictionary<byte,LocalTutorialDefinition>? _definitions;
    public LocalTutorialDefinition? Get(byte job)=>(_definitions??throw new InvalidOperationException("Tutorial catalog is not prepared")).GetValueOrDefault(job);
    public int Prepare()
    {
        if(_definitions is not null)return _definitions.Count;
        const int budget=1024*1024;
        string flow=resources.ReadText("etc/tutorial/tutorialflow.etc",budget);
        var dungeonIndex=resources.ReadIndex("dungeon",budget).Entries;
        var maps=resources.ReadIndex("map",budget).Entries;
        var monsters=resources.ReadIndex("monster",budget).Entries;
        var result=ImmutableDictionary.CreateBuilder<byte,LocalTutorialDefinition>();
        string[] jobs=["swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter","at mage","ds swordman","creator","at swordman","knight","demonic lancer","at priest","gun blader"];
        foreach(Match row in Regex.Matches(flow,@"(?is)\[tutorial flow\](.*?)\[/tutorial flow\]"))
        {
            string text=row.Groups[1].Value;
            var jobName=Regex.Match(text,@"^\s*`\[([^\]]+)\]`",RegexOptions.Singleline);
            int job=Array.IndexOf(jobs,jobName.Groups[1].Value);
            if(job<0||result.ContainsKey((byte)job))throw new InvalidDataException("Unknown or duplicate tutorial job");
            uint id=Number(text,@"\[dungeon index\]\s*(\d+)");
            var town=Regex.Match(text,@"\[town\]\s*(\d+)\s+(\d+)",RegexOptions.IgnoreCase);
            var pos=Regex.Match(text,@"\[startPos\]\s*(\d+)\s+(\d+)",RegexOptions.IgnoreCase);
            if(!town.Success||!pos.Success)throw new InvalidDataException("Tutorial return point is missing");
            Add((byte)job,id,new(checked((byte)Parse(town.Groups[1].Value)),checked((byte)Parse(town.Groups[2].Value)),
                checked((ushort)Parse(pos.Groups[1].Value)),checked((ushort)Parse(pos.Groups[2].Value)),5),text);
        }
        // Native 04F210A0/02B4A6AD: these jobs have a built-in fallback rather
        // than a tutorialflow row. The local empty-cell policy below is separate.
        if(!result.ContainsKey(9))Add(9,10001,new(38,0,1677,222,5),"native-timegate-9");
        if(!result.ContainsKey(10))Add(10,10002,new(38,0,1677,222,5),"native-timegate-10");
        _definitions=result.ToImmutable();return _definitions.Count;
        void Add(byte job,uint id,LocalTownPoint point,string source)
        {
            if(!dungeonIndex.TryGetValue(id,out var path))throw new InvalidDataException("Tutorial dungeon is absent");
            string raw=resources.ReadText(path,budget);
            if(!Regex.IsMatch(raw,@"\[tutorial dungeon\]\s*1\b",RegexOptions.IgnoreCase))throw new InvalidDataException("Not a tutorial dungeon");
            string parsed=raw;
            if(job is 9 or 10)parsed=NormalizeTimegate(id,raw);
            var dungeon=LocalDungeonCatalog.ParseDefinition(id,parsed,map=>maps.TryGetValue(map,out var mapPath)
                ?resources.ReadDungeonMapText(mapPath,budget):throw new InvalidDataException("Tutorial map is absent"),code=>monsters.ContainsKey(code))
                ??throw new InvalidDataException("Tutorial maze is absent");
            // Opening scenes use their client scripts; ordinary economy pools
            // must not be invented for an opening that has no clear reward.
            // Independent world materials also require DisableDrops; tutorial
            // definitions are not members of their frozen ordinary source pool.
            dungeon=dungeon with {UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,DisableDrops=true,DisableClearReward=true};
            string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source+"\n"+raw+"\n"+dungeon.ResourceHash)));
            result.Add(job,new(job,dungeon,point,hash));
        }
    }
    public static string NormalizeTimegate(uint id,string raw)
    {
        if(id is not (10001 or 10002))throw new InvalidDataException("Unknown timegate fallback");
        // Explicit local compatibility policy: this resource declares an empty
        // start cell (0,0). Enter its first declared map (1,0), without guessing
        // an absent map ID or editing PVF. Other malformed layouts fail closed.
        var specs=Regex.Matches(raw,@"`map`\s+(\d+)\s+(\d+)\s+(\d+)").ToArray();
        int count=id==10001?6:7;
        if(specs.Length!=count||specs.Where((m,i)=>Parse(m.Groups[1].Value)!=i+1||Parse(m.Groups[2].Value)!=0).Any()
            ||!Regex.IsMatch(raw,@"\[start map\]\s*0\s+0\s*\[/start map\]",RegexOptions.IgnoreCase))
            throw new InvalidDataException("Unsupported timegate empty-start layout");
        return Regex.Replace(raw,@"(\[start map\]\s*)0\s+0(\s*\[/start map\])","${1}1 0${2}",RegexOptions.IgnoreCase);
    }
    private static uint Number(string text,string pattern)
    {var match=Regex.Match(text,pattern,RegexOptions.IgnoreCase);return match.Success?Parse(match.Groups[1].Value):throw new InvalidDataException("Tutorial field is missing");}
    private static uint Parse(string value)=>uint.Parse(value,CultureInfo.InvariantCulture);
}
