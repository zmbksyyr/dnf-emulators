using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Resources.NativePvf100;

internal static partial class BuildMockBattle
{
    // FreshRoot f1a95c5e, CompanionMaps + GameServer.CompanionRooms. Keep original
    // dungeon/map IDs in game state. Only the client N29 uses a map with extra slots.
    private sealed record Placement(uint Alias,byte First);
    private static void BuildCompanions(string work,string source,string output,string profile,string zip,string fresh,bool verifyOnly)
    {
        Directory.CreateDirectory(Path.Combine(work,"输入"));
        var edits=new List<Edit>();
        void Add(string target,bool merge,byte[] bytes)
        {
            if(verifyOnly)return;
            File.WriteAllBytes(Path.Combine(work,"输入",edits.Count+".txt"),bytes);
            edits.Add(new("MOD-0020",target.ToLowerInvariant(),merge,Convert.ToHexString(SHA256.HashData(bytes)),"companion"));
        }
        var manifest=new SortedDictionary<uint,Placement>();
        var targets=new Dictionary<uint,string>();
        CompanionAic.Plan aic;
        using(var pvf=new PvfResourceProvider(source,profile))
        {
            using var pack=ZipFile.OpenRead(zip);
            var root=pack.Entries.Single(e=>e.FullName.EndsWith("/100CN典藏MOD/merge/list/map.lst"));
            string prefix=root.FullName[..^"merge/list/map.lst".Length];
            string Read(ZipArchiveEntry item){using var r=new StreamReader(item.Open());return r.ReadToEnd();}
            var paths=Regex.Matches(Read(root),@"(?m)^(\d+)\s+\x60([^\x60]+)\x60")
                .ToDictionary(m=>uint.Parse(m.Groups[1].Value),m=>m.Groups[2].Value);
            var index=pvf.ReadIndex("map",Budget).Entries;
            var list=new StringBuilder("#PVF_File\n");
            void Insert(uint id,uint alias,byte first,string path,string text)
            {
                if(index.ContainsKey(alias)||first>61)throw new InvalidDataException($"地图别名或队友槽冲突 {id} -> {alias}");
                manifest.Add(id,new(alias,first));targets.Add(alias,path);
                Add(path,false,Encoding.UTF8.GetBytes(text));
                list.Append(alias).Append('\t').Append((char)96).Append(path).Append((char)96).Append('\n');
            }
            var table=File.ReadAllText(Path.Combine(fresh,"CompanionMaps.cs"));
            foreach(Match row in Regex.Matches(table,@"(\d+)u,\s*(\d+)u,\s*(\d+)u,"))
            {
                uint id=uint.Parse(row.Groups[1].Value),alias=uint.Parse(row.Groups[2].Value);
                if(!index.ContainsKey(id)||!paths.TryGetValue(alias,out var path))continue;
                var item=pack.GetEntry(prefix+"pvf/"+path)??throw new InvalidDataException(path);
                Insert(id,alias,byte.Parse(row.Groups[3].Value),path,Read(item));
            }
            Console.WriteLine($"普通图别名 {manifest.Count} / {paths.Count}");
            // The original collection has no attack-group aliases. Extend the same
            // three AIC slots on the local map, preserving existing actors and exits.
            var raids=new SortedSet<uint>();
            foreach(var name in new[]{"ozma-raid","prey-fiendwar","sirocco-raid"})
            {
                using var rooms=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(fresh,name+"-rooms.json")));
                foreach(var row in rooms.RootElement.EnumerateArray())raids.Add(row.GetProperty("Id").GetUInt32());
            }
            uint next=460100000;
            foreach(uint id in raids)
            {
                if(manifest.ContainsKey(id)||!index.TryGetValue(id,out var path))continue;
                string map=pvf.ReadText(path,Budget);
                var start=Regex.Match(map,@"(?m)^\[(?:dungeon start area|player 1|event monster position)\]\s+(\d+)\s+(\d+)");
                if(!start.Success){Console.WriteLine($"没有出生点 {id}");continue;}
                int x=int.Parse(start.Groups[1].Value),y=int.Parse(start.Groups[2].Value);
                var rows=Regex.Match(map,@"(?ms)^\[ai character\](.*?)^\[/ai character\]");
                int slot=Regex.Matches(rows.Groups[1].Value,@"(?<!\S)\d+\s+-?\d+\s+-?\d+\s+-?\d+\s+\x60\[").Count;
                if(rows.Success&&slot==0)throw new InvalidDataException($"无法解析原有 APC {id}");
                string Extend(string body,string section,string added)
                {
                    string end="[/"+section+"]";
                    int at=body.IndexOf(end,StringComparison.Ordinal);
                    return at>=0?body.Insert(at,added):body+"\n["+section+"]\n"+added+end+"\n";
                }
                var extra=new StringBuilder();
                for(int i=0;i<3;i++)
                    extra.Append($"4600 {x+12*i} {y+8*(i%2)} 0 \u0060[character]\u0060\n\u0060[normal]\u0060\n0 0\n");
                map=Extend(map,"ai character",extra.ToString());
                string Follow(int n,string mode)=>string.Concat(Enumerable.Repeat("\u0060"+mode+"\u0060\n",n));
                map=Extend(map,"apc follow type",(map.Contains("[apc follow type]")?"":Follow(slot,"none"))+Follow(3,"follow"));
                string filename=path.Replace('\\','/');
                string target=filename[..(filename.LastIndexOf('/')+1)]+$"team{id}.map";
                Insert(id,next++,checked((byte)slot),target,"#PVF_File\n"+map);
            }
            Console.WriteLine($"团本地图 {raids.Count(manifest.ContainsKey)} / {raids.Count}，总地图 {manifest.Count}");
            Add("list/map.lst",true,Encoding.UTF8.GetBytes(list.ToString()));
            aic=CompanionAic.Load(zip,pvf);
            foreach(var f in aic.Files)Add(f.Target,f.Merge,f.Bytes);
        }
        if(!verifyOnly)MergePreservingWindows(work,source,output,profile,edits);
        using var check=new PvfResourceProvider(output,profile);
        aic.Verify(check);
        var aliases=check.ReadIndex("map",Budget).Entries;
        var invalid=new List<string>();
        using var raw=PvfArchive.Open(output,profile);
        foreach(var (id,row) in manifest)
        {
            string path=aliases[row.Alias];
            if(!targets[row.Alias].Equals(path,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException(path);
            // Inspect the script records themselves. An unrelated map-name
            // localization entry may not be present on the server.
            string map=PvfArchive.DecodeScript(raw.ReadRaw(raw.Find(path)),raw.ResolveString);
            var slots=Regex.Match(map,@"(?ms)^\[ai character\](.*?)^\[/ai character\]").Groups[1].Value;
            var active=Regex.Matches(slots,@"(?<!\S)\d+\s+-?\d+\s+-?\d+\s+-?\d+\s+\x60\[");
            // Some ordinary maps keep their existing enemy APC and have no
            // follow list. The N29 friendly flag supplies the follow behaviour.
            if(active.Count!=row.First+3||
                Regex.Matches(slots,@"(?<!\S)4600\s+-?\d+\s+-?\d+\s+0\s+\x60\[character\]").Count<3)
                invalid.Add($"{id}/{path} {active.Count} expected {row.First+3} {slots}");
        }
        if(invalid.Count!=0)throw new InvalidDataException($"投放点回读失败 {invalid.Count}\n"+string.Join("\n",invalid.Take(5)));
        File.WriteAllBytes(Path.Combine(work,"CompanionMaps.json"),JsonSerializer.SerializeToUtf8Bytes(manifest));
        using var stream=File.OpenRead(output);
        File.WriteAllText(Path.Combine(work,"CompanionMaps.json.sha256"),Convert.ToHexString(SHA256.HashData(stream)));
        Console.WriteLine($"队友资源已回读 {manifest.Count} 个地图映射");
    }
}
