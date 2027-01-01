using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PvfCode;
using PvfCode.LoggerBase;
using ServiceLocator;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Resources.NativePvf100;

internal static partial class BuildMockBattle
{
    private sealed record Edit(string Owner,string Target,bool Merge,string Hash,string RepairKey);
    private const int Budget=1024*1024;
    private const string Gate="map/common/(r)gate_seria.map";
    private const string Nolan="npc/chn_monstercolosseum_nolan.npc";

    [STAThread]
    private static void Main(string[] args)
    {
        string work=args[0],source=args[1],output=args[2],profile=args[3];
        string sdk=Path.Combine(work,"Runtime");
        AssemblyLoadContext.Default.Resolving+=(_,name)=>
        {
            string file=Path.Combine(sdk,name.Name+".dll");
            return File.Exists(file)?AssemblyLoadContext.Default.LoadFromAssemblyPath(file):null;
        };
        AssemblyLoadContext.Default.ResolvingUnmanagedDll+=(_,name)=>
        {
            string file=Path.Combine(sdk,name.EndsWith(".dll")?name:name+".dll");
            return File.Exists(file)?System.Runtime.InteropServices.NativeLibrary.Load(file):IntPtr.Zero;
        };
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        if(args is [_,_,_,_,"--festival17" or "--festival17-items",var archive])
        {
            BuildFestival17(Path.Combine(work,"Festival17"),source,output,profile,archive,args[4]=="--festival17-items");
            return;
        }
        if(args is [_,_,_,_,"--blade-towns"])
        {
            AddBladeTowns(Path.Combine(work,"BladeTowns"),source,output,profile);
            return;
        }
        if(args is [_,_,_,_,"--companions" or "--verify-companions",var zip,var fresh])
        {
            BuildCompanions(Path.Combine(work,"Companions"),source,output,profile,zip,fresh,args[4]=="--verify-companions");
            return;
        }
        if(args is [_,_,_,_,"--watcher-text"])
        {
            UpdateWatcherText(Path.Combine(work,"Watcher"),source,output,profile);
            return;
        }
        var edits=JsonSerializer.Deserialize<List<Edit>>(File.ReadAllBytes(Path.Combine(work,"配方.json")))!;
        var lists=new Dictionary<string,Dictionary<int,string>>();
        foreach(string type in new[]{"map","npc","stackable","itemshop"})
        {
            int index=edits.FindIndex(e=>e.Target==$"list/{type}.lst");
            if(index<0)continue;
            var lines=File.ReadAllLines(Path.Combine(work,"输入",index+".txt"));
            lists[type]=lines.Where(s=>s.Trim().Length>0).Select(s=>s.Split('`')).ToDictionary(p=>int.Parse(p[0]),p=>p[1]);
        }
        string gate;
        using(var original=new PvfResourceProvider(source,profile))
        {
            foreach(var (type,rows) in lists)
            {
                var index=type=="stackable"?original.ReadCommerceIndex(type).Entries:original.ReadIndex(type,Budget).Entries;
                foreach(var (id,path) in rows)
                {
                    original.Probe(path);
                    if(index.TryGetValue(id,out var old)&&!old.Equals(path,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"已有不同的 {type} 路径 {id} / {old}");
                }
            }
            // 本版网吧四档每日与四档累计，另含礼包内部引用的四件限时物品。
            var stackables=original.ReadCommerceIndex("stackable").Entries;
            foreach(long id in new long[]{490014341,490014342,490014343,490014344,490014345,490014347,
                490014353,490014354,490014355,490014173,490014356,490014608})
            {
                string path=stackables[id];
                string body=original.ReadText(path,Budget);
                string updated=Regex.Replace(body,@"(?m)^\[expiration date\][ \t]*\r?\n\u00602020-(?:04-23|06-19) 06:00:00\u0060[ \t]*\r?\n","");
                if(body==updated)continue;
                byte[] bytes=Encoding.UTF8.GetBytes("#PVF_File\n"+updated);
                File.WriteAllBytes(Path.Combine(work,"输入",edits.Count+".txt"),bytes);
                edits.Add(new("228",path,false,Convert.ToHexString(SHA256.HashData(bytes)),"228"));
            }
            foreach(var edit in edits.Where(e=>!e.Merge))original.Probe(edit.Target);
            if(!original.ReadIndex("itemshop",Budget).Entries.ContainsKey(400000132))throw new InvalidDataException("缺二季商店");
            gate=original.ReadText(Gate,Budget);
            int end=gate.IndexOf("[/NPC]",StringComparison.Ordinal);
            if(end<0||!gate.Contains("[NPC]"))throw new InvalidDataException("本版旅馆缺 NPC 段");
            // ActivityRepairSchedule.Merchant uses three same-location airship NPCs.
            // Their individual scripts determine which one is visible in each city.
            var merchants=new (int Id,int X,int Y,string Look)[]{
                (20325,702,312,"left"),(20472,538,340,"left"),(3121,444,313,"right"),(400001107,678,352,"left"),(400001218,330,313,"right"),
                (400001263,655,182,"left"),(400001262,655,182,"left"),(400001249,655,182,"left")};
            string additions=string.Concat(merchants.Where(m=>!gate.Contains($"{m.Id} "))
                .Select(m=>$"{m.Id} `[{m.Look}]` {m.X} {m.Y} 0\n"));
            if(additions.Length>0)
            {
                // 保留本版原有 NPC 及其坐标。台湾版同名地图中的其余活动 NPC 不适用于本版。
                gate=gate.Insert(end,additions);
                string sourceText="#PVF_File\n"+gate.Replace("`PVP无名`","{8=`<6::map_name_455>`}");
                byte[] body=Encoding.UTF8.GetBytes(sourceText);
                File.WriteAllBytes(Path.Combine(work,"输入",edits.Count+".txt"),body);
                edits.Add(new("2532",Gate,false,Convert.ToHexString(SHA256.HashData(body)),"2532"));
            }
        }
        MergePreservingWindows(work,source,output,profile,edits);
        VerifyFestival(output,profile,lists,gate,edits);
    }

    private static void UpdateWatcherText(string work,string source,string output,string profile)
    {
        const string path="event/specevent.evt";
        const string originalLabel="`每天登录游戏`",label="`每日登录（100级领取）`";
        string script;
        using(var original=new PvfResourceProvider(source,profile))script=original.ReadText(path,Budget);
        if(!Regex.IsMatch(script,@"\[minimum level\]\s+100\s")||!script.Contains("490023471 5")
            ||script.Split(originalLabel).Length!=4)
            throw new InvalidDataException("快车道领取条件或登录任务文案与本版不符");
        string updated=script.Replace(originalLabel,label);
        byte[] bytes=Encoding.UTF8.GetBytes("#PVF_File\n"+updated);
        Directory.CreateDirectory(Path.Combine(work,"输入"));
        File.WriteAllBytes(Path.Combine(work,"输入","0.txt"),bytes);
        MergePreservingWindows(work,source,output,profile,[new("143",path,false,Convert.ToHexString(SHA256.HashData(bytes)),"143")]);
        using var candidate=new PvfResourceProvider(output,profile);
        if(candidate.ReadText(path,Budget)!=updated)throw new InvalidDataException("快车道脚本回读不一致");
        Console.WriteLine("快车道登录任务文案已更新，其他字段一致");
    }

    private static Dictionary<string,Dictionary<long,string>> BladeSelectorFiles(PvfResourceProvider pvf)
    {
        var worlds=pvf.ReadIndex("worldmap",Budget).Entries;
        var dungeons=new Dictionary<long,string>();
        var rooms=new Dictionary<long,string>();
        foreach(int gate in new[]{320,321,322})
        {
            string world=pvf.ReadText(worlds[gate],Budget);
            string block=Regex.Match(world,@"(?s)\[dungeon\](.*?)(?:\[|$)").Groups[1].Value;
            var ids=Regex.Matches(block,@"(\d+)\s+-1\b").Select(m=>uint.Parse(m.Groups[1].Value)).ToArray();
            if(!ids.SequenceEqual(Enumerable.Range(400001401+(gate-320)*50,50).Select(i=>(uint)i)))
                throw new InvalidDataException($"选图区域 {gate} 的阶段与本版不符");
            foreach(uint id in ids)
            {
                var paths=BladeDungeonResources.Paths(id);
                var text=pvf.ReadText(paths.Dungeon,Budget);
                dungeons.Add(id,paths.Dungeon);
                var maps=Regex.Matches(text,@"(?s)\[map specification\](.*?)\[/map specification\]")
                    .SelectMany(m=>Regex.Matches(m.Groups[1].Value,@"\b\d{9}\b").Select(n=>uint.Parse(n.Value))).Distinct().ToArray();
                if(maps.Length==0)throw new InvalidDataException($"刃影副本缺少房间 {id}");
                foreach(uint map in maps)
                {
                    string path=paths.Room(map);
                    if(rooms.TryGetValue(map,out var prior)&&prior!=path)throw new InvalidDataException($"房间冲突 {map}");
                    rooms[map]=path;
                }
            }
        }
        return new(){["dungeon"]=dungeons,["map"]=rooms};
    }

    // 本版保留了刃影场景的脚本，但客户端依据 list/town.lst 实例化城镇。
    // 只补缺少的引用，原地图、活动、选角资料和组队地图不重编。
    private static void AddBladeTowns(string work,string source,string output,string profile)
    {
        var additions=new Dictionary<long,string>
        {
            [130]="Town/NamelessTown.twn",[131]="Town/Chantri_Blade.twn",
            [132]="Town/NamelessTown_132.twn",[133]="Town/NamelessTown_133.twn"
        };
        using var original=new PvfResourceProvider(source,profile);
        var index=original.ReadIndex("town",Budget);
        var expected=index.Entries.ToDictionary();
        var body=new StringBuilder("#PVF_File\n");
        foreach(var (id,path) in additions)
        {
            string script=original.ReadText(path,Budget);
            if(!script.Contains("[area]")||!Regex.IsMatch(script,@"\[event id\]\s*368\s*\[/event id\]"))
                throw new InvalidDataException($"刃影城镇脚本不符 {path}");
            if(expected.TryGetValue(id,out var prior))
            {
                if(!prior.Equals(path,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException($"城镇编号冲突 {id}: {prior}");
                continue;
            }
            expected.Add(id,path);
            body.Append(id).Append('\t').Append((char)96).Append(path).Append((char)96).Append('\n');
        }
        string oldRoot=original.ReadText("town.lst",Budget);
        var rootText=new StringBuilder("#PVF_File\n").AppendLine(oldRoot);
        foreach(var (id,path) in additions)
        {
            var existing=Regex.Match(oldRoot,$@"(?<!\S){id}\s+\x60([^\x60]+)\x60");
            if(!existing.Success)rootText.Append(id).Append('\t').Append((char)96).Append(path).Append((char)96).Append('\n');
            else if(!existing.Groups[1].Value.Equals(path,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"根目录城镇编号冲突 {id}");
        }
        var edits=new List<Edit>();
        if(File.Exists(output))throw new IOException("候选文件已存在 "+output);
        Directory.CreateDirectory(Path.Combine(work,"输入"));
        void Add(string target,bool merge,string content)
        {
            var input=Encoding.UTF8.GetBytes(content);
            File.WriteAllBytes(Path.Combine(work,"输入",edits.Count+".txt"),input);
            edits.Add(new("Blade",target,merge,Convert.ToHexString(SHA256.HashData(input)),"town"));
        }
        if(expected.Count!=index.Entries.Count)Add(index.SourcePath,true,body.ToString());
        if(rootText.ToString().Trim()!="#PVF_File\n"+oldRoot.TrimEnd())Add("town.lst",false,rootText.ToString());
        var selectors=BladeSelectorFiles(original);
        foreach(var (category,rows) in selectors)
        {
            var prior=original.ReadIndex(category,Budget);
            var delta=new StringBuilder("#PVF_File\n");
            int added=0;
            foreach(var (id,path) in rows.OrderBy(r=>r.Key))
            {
                if(prior.Entries.TryGetValue(id,out string? existing))
                {
                    if(!existing.Equals(path,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"{category} 编号冲突 {id} {existing}");
                    continue;
                }
                delta.Append(id).Append('\t').Append((char)96).Append(path).Append((char)96).Append('\n');
                added++;
            }
            if(added>0)Add(prior.SourcePath,true,delta.ToString());
            Console.WriteLine($"刃影 {category} 共 {rows.Count}，新增 {added}");
        }
        if(edits.Count==0){Console.WriteLine("已有刃影城镇索引。");return;}
        MergePreservingWindows(work,source,output,profile,edits);
        using var check=new PvfResourceProvider(output,profile);
        if(Regex.Replace(check.ReadText("town.lst",Budget),@"\s+"," ").Trim()!=Regex.Replace(rootText.ToString()["#PVF_File\n".Length..],@"\s+"," ").Trim())
            throw new InvalidDataException("根目录城镇索引回读不一致");
        var result=check.ReadIndex("town",Budget).Entries;
        if(result.Count!=expected.Count||expected.Any(p=>!result.TryGetValue(p.Key,out var v)||!v.Equals(p.Value,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("城镇目录回读不一致");
        using var oldPack=PvfArchive.Open(source,profile);
        using var newPack=PvfArchive.Open(output,profile);
        foreach(var (category,rows) in selectors)
        {
            var before=original.ReadIndex(category,Budget).Entries;
            var after=check.ReadIndex(category,Budget).Entries;
            if(after.Count!=before.Keys.Union(rows.Keys).Count()||before.Concat(rows).Any(
                row=>!after.TryGetValue(row.Key,out var path)||!path.Equals(row.Value,StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException($"{category} 原索引或刃影索引回读不一致");
        }
        foreach(var path in additions.Values.Concat(selectors.Values.SelectMany(s=>s.Values))
            .Append("UI/WarpGate/WarpGate.xui").Append("list/worldmap.lst").Append("list/aicharacter.lst"))
            if(!oldPack.ReadRaw(oldPack.Find(path)).AsSpan().SequenceEqual(newPack.ReadRaw(newPack.Find(path))))
                throw new InvalidDataException("原资源发生意外变化 "+path);
        string manifest=Path.Combine(Path.GetDirectoryName(profile)!,"CompanionMaps.json");
        if(File.Exists(manifest))
        {
            var maps=check.ReadIndex("map",Budget).Entries;
            var rows=JsonSerializer.Deserialize<Dictionary<uint,Placement>>(File.ReadAllBytes(manifest))!;
            foreach(var row in rows.Values)
            {
                string path=maps[row.Alias];
                if(!oldPack.ReadRaw(oldPack.Find(path)).AsSpan().SequenceEqual(newPack.ReadRaw(newPack.Find(path))))
                    throw new InvalidDataException("队友地图改变 "+path);
            }
            Console.WriteLine($"队友地图 {rows.Count} 项已核对");
        }
        Console.WriteLine($"刃影城镇 130–133 齐全，索引 {index.Entries.Count} → {result.Count}");
    }

    private static void MergePreservingWindows(string work,string source,string output,string profile,List<Edit> edits)
    {
        // The reference launcher's global label resolver skips author-supplied windows.
        // Reassert original text for every other XUI with label references and compare all
        // non-target XUI byte digests on readback. The monster information and juice machine windows are version-specific.
        var windows=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var targets=edits.Where(e=>e.Target.EndsWith(".xui")).Select(e=>e.Target).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int count=edits.Count;
        try
        {
            using(var original=PvfArchive.Open(source,profile))
            {
                var marker=Encoding.Unicode.GetBytes("&lt;");
                foreach(int id in original.FindFuzzy(".xui",int.MaxValue))
                {
                    var path=original.GetPath(id).Replace('\\','/').ToLowerInvariant();
                    if(targets.Contains(path)||!path.EndsWith(".xui"))continue;
                    var raw=original.ReadRaw(id);
                    windows.Add(path,Convert.ToHexString(SHA256.HashData(raw)));
                    if(original.Items[id].DataType!=3||raw.AsSpan().IndexOf(marker)<0)continue;
                    var bytes=Encoding.UTF8.GetBytes(Encoding.Unicode.GetString(raw));
                    File.WriteAllBytes(Path.Combine(work,"输入",edits.Count+".txt"),bytes);
                    edits.Add(new("原始界面",path,false,Convert.ToHexString(SHA256.HashData(bytes)),"original"));
                }
            }
            File.WriteAllBytes(Path.Combine(work,"请求.json"),JsonSerializer.SerializeToUtf8Bytes(edits));
            Console.WriteLine($"合并 {count} 项到独立候选文件 {output}，保留 {edits.Count-count} 个引用界面");
            Merge(work,source,output);
        }
        finally
        {
            for(int i=count;i<edits.Count;i++)File.Delete(Path.Combine(work,"输入",i+".txt"));
        }
        using(var archive=PvfArchive.Open(output,profile))
        {
            foreach(var (path,digest) in windows)
                if(Convert.ToHexString(SHA256.HashData(archive.ReadRaw(archive.Find(path))))!=digest)
                    throw new InvalidDataException($"非目标界面已变更 {path}");
            Console.WriteLine($"其余 {windows.Count} 个 XUI 原始字节均与输入一致");
        }
    }

    private static void VerifyFestival(string output,string profile,Dictionary<string,Dictionary<int,string>> lists,string gate,List<Edit> edits)
    {
        using var candidate=new PvfResourceProvider(output,profile);
        foreach(var (type,rows) in lists)
        {
            var index=type=="stackable"?candidate.ReadCommerceIndex(type).Entries:candidate.ReadIndex(type,Budget).Entries;
            foreach(var (id,path) in rows)
                if(!index.TryGetValue(id,out var merged)||!merged.Equals(path,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"索引核对失败 {type} {id}");
            Console.WriteLine($"{type} 核对通过 {rows.Count} 行");
        }
        if(!candidate.ReadText("itemshop/chn_masang_shop_2017.shp",Budget).Contains("490009188"))
            throw new InvalidDataException("骑士商店商品核对失败");
        var juice=candidate.ReadText("event/juicemakeevent.evt",Budget);
        if(!juice.Contains("490008889")||!juice.Contains("490008900")||!juice.Contains("2038-01-19 11:14:07")
            ||!candidate.ReadText("npc/event_npc_juice.npc",Budget).Contains("juice make event machine"))
            throw new InvalidDataException("消暑果汁机脚本核对失败");
        var npc=candidate.ReadText(Nolan,Budget);
        if(!npc.Contains("400000132")||!npc.Contains("[open monster mock battle]")||!npc.Contains("2532"))
            throw new InvalidDataException("诺兰商店或活动号不符");
        if(Regex.Replace(candidate.ReadText(Gate,Budget),@"\s+"," ")!=Regex.Replace(gate,@"\s+"," "))
            throw new InvalidDataException("旅馆场景与预期不符");
        foreach(var edit in edits.Where(e=>e.Target.EndsWith(".stk")))
            if(candidate.ReadText(edit.Target,Budget).Contains("[expiration date]"))throw new InvalidDataException(edit.Target);
        Console.WriteLine("诺兰、旅馆和活动道具有效期回读通过");
    }

    private static void Merge(string work,string source,string output)
    {
        ServiceContainer.Instance.AddService<Ilogger>(DispatchProxy.Create<Ilogger,ModLogger>());
        AppSetting.Instance=new AppSetting();
        AppSetting.Instance.PvfConfig.LoadMode=PvfLoadMode.Lazy;
        AppSetting.Instance.TreeSetting.EnableNameIndexOnOpen=false;
        AppSetting.Instance.PvfConfig.AutoTheBackupPvfConfig.AutoTheBackupPvfIsOpen=false;
        ModArchiveAdapter.Build(source,work,output);
    }
}
