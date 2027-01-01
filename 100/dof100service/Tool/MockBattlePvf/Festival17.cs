using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Resources.NativePvf100;

internal static partial class BuildMockBattle
{
    // 典藏 1.7 的 _variants 只提供补充项，不能用异版的 143、2107、320、427 覆盖本机活动。
    private static void BuildFestival17(string work,string source,string output,string profile,string archive,bool scripts)
    {
        const string road="dpl-road-2021-v1";
        bool includeRoad=Environment.GetEnvironmentVariable("SERVE100_DPL_RESOURCES")=="1";
        var groups=new HashSet<string>(StringComparer.Ordinal)
        {
            road,"389","615","danjin-coin","2636","2370","2637","2646","neo-supplies","4180","4181","4182","4188"
        };
        // 这两组共 12825 个战斗替身，需要支持精灵宝戒的客户端及相应的容量。
        if(Environment.GetEnvironmentVariable("SERVE100_ELF_JEWELS")=="1")
            groups.UnionWith(["elf-jewel-enchant-v1","elf-jewel-skill-v1"]);
        if(File.Exists(output))throw new IOException("请指定尚未生成的输出路径");
        Directory.CreateDirectory(Path.Combine(work,"输入"));
        var edits=new List<Edit>();
        var touched=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var expected=new Dictionary<string,Dictionary<long,string>>();
        var originalCounts=new Dictionary<string,int>();
        var text=new StringBuilder();
        var stks=new SortedDictionary<long,string>();
        using var pack=ZipFile.OpenRead(archive);
        var prefix=pack.Entries.Single(e=>e.FullName.EndsWith("/100CN启动器/内置修复/2107/pvf/stackable/490025001/chn_490025851.stk")).FullName;
        prefix=prefix[..(prefix.IndexOf("/内置修复/",StringComparison.Ordinal)+"/内置修复/".Length)];
        static string Read(ZipArchiveEntry item)
        {
            using var r=new StreamReader(item.Open(),new UTF8Encoding(false,true));
            return r.ReadToEnd().Replace("\r","").TrimStart('\uFEFF');
        }
        void Add(string owner,string path,string body,bool merge=false)
        {
            if(!touched.Add(path))throw new InvalidDataException("活动资源重复 "+path);
            byte[] payload=Encoding.UTF8.GetBytes(body);
            File.WriteAllBytes(Path.Combine(work,"输入",edits.Count+".txt"),payload);
            edits.Add(new(owner,path.ToLowerInvariant(),merge,Convert.ToHexString(SHA256.HashData(payload)),owner));
        }
        static string AllDay(string script)=>Regex.Replace(script,
            @"(?m)^[ \t]*\[(?:expiration date|usable datetime|usable period)\][ \t]*\n[ \t]*\x6020\d\d-\d\d-\d\d \d\d:\d\d:\d\d\x60[ \t]*(?:\n|$)","");
        static Dictionary<long,string> Rows(string body)=>Regex.Matches(body,@"(?<!\S)(\d+)\s+\x60([^\x60]*)\x60")
            .ToDictionary(m=>long.Parse(m.Groups[1].Value),m=>m.Groups[2].Value);
        using(var original=PvfArchive.Open(source,profile))
        {
            var items=Rows(original.ReadText(original.Find("list/stackable.lst")));
            void MergeList(string owner,string name,IDictionary<long,string> rows)
            {
                var target=$"list/{name}.lst";
                var index=name=="stackable"?items:Rows(original.ReadText(original.Find(target)));
                originalCounts.Add(name,index.Count);
                var delta=expected[name]=new();
                foreach(var (id,path) in rows)
                {
                    if(index.TryGetValue(id,out var current))
                    {
                        if(!current.Equals(path,StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException($"{target} 编号冲突 {id} {current} {path}");
                        continue;
                    }
                    delta.Add(id,path);
                }
                if(delta.Count==0)return;
                Add(owner,target,string.Concat(delta.Select(k=>$"{k.Key}\t`{k.Value}`\n")),true);
            }
            foreach(var file in pack.Entries.Where(e=>e.FullName.StartsWith(prefix,StringComparison.Ordinal)))
            {
                string part=file.FullName[prefix.Length..];
                if(part.StartsWith("_variants/"))part=part["_variants/".Length..];
                int slash=part.IndexOf('/');
                if(slash<0||!groups.Contains(part[..slash]))continue;
                var owner=part[..slash];var target=part[(slash+1)..];
                if(owner==road&&!includeRoad&&!target.EndsWith(".stk"))continue;
                if(scripts&&!target.EndsWith(".stk"))continue;
                if(target=="merge/string/stackable.chn.str")
                {
                    var words=Read(file);
                    text.AppendLine(words);
                    continue;
                }
                if(owner==road&&target.StartsWith("merge/list/"))
                {
                    MergeList(owner,Path.GetFileNameWithoutExtension(target),Rows(Read(file)));
                    continue;
                }
                if(!target.StartsWith("pvf/"))continue;
                string path=target[4..];
                if(path.EndsWith(".stk"))
                {
                    long id=long.Parse(Regex.Match(path,@"(\d+)\.stk$").Groups[1].Value);
                    if(items.ContainsKey(id))continue;
                    string contents=AllDay(Read(file));
                    bool special=contents.Contains("[booster selection]")||contents.Contains("[usable cera package]");
                    if(scripts&&!special)continue;
                    stks.Add(id,path);
                    // 先原样安装活动专用脚本。带分解、兑换限制的选择礼盒不能编成启动器的通用赠品规则。
                    // 索引在第二阶段登记，开盒仍由服务器按物品脚本判断。
                    if(scripts||!special)Add(owner,path,contents);
                    else if(original.Find(path)<0)throw new InvalidDataException("请先运行 --festival17-items 补齐 "+path);
                }
                else if(owner==road)
                {
                    // 只登记本包专用地图，保留其他赛季、未改动的同名本机界面。
                    if(original.Find(path)<0||path.EndsWith(".dgn"))Add(owner,path,Read(file));
                }
                else if(target.EndsWith(".evt")&&original.Find(path)<0)
                    Add(owner,path,Regex.Replace(Read(file),@"(?m)(^\[event period\]\s*)\x60[^\x60]+\x60\s+\x60[^\x60]+\x60",
                        "$1`2000-01-01 06:00:00` `2038-01-19 11:14:07`"));
            }
            if(!scripts)
            {
                if(includeRoad)
                {
                    var towns=new Dictionary<long,string>
                    {
                        [65]="town/chn_road_of_domination_season3.twn",
                        [129]="town/chn_road_of_domination_season3_control.twn"
                    };
                    foreach(string path in towns.Values)
                        if(original.Find(path)<0)throw new InvalidDataException("本版缺少强者城镇 "+path);
                    MergeList(road,"town",towns);
                    foreach(var (id,row) in ReadRoad17(pack))
                    {
                        // 试炼称号与光环还要配套装备，缺少内容物时不登记空盒。
                        if(items.ContainsKey(id)||id is 490024509 or 490024510)continue;
                        stks.Add(id,row.Path);
                        Add(road,row.Path,row.Body);
                    }
                }
                MergeList("festival17","stackable",stks);
                if(text.Length!=0)Add("festival17","string/stackable.chn.str",text.ToString(),true);
                foreach(long id in new long[]{490708342,490708343,490022924})
                {
                    string path=items[id];
                    string body=original.ReadText(original.Find(path));
                    string updated=AllDay(body);
                    if(updated!=body)Add("native",path,"#PVF_File\n"+updated);
                }
                const string daily="live/event/kor/2021/0624_bladespoiler/dailygiftevent.evt";
                string info=original.ReadText(original.Find(daily));
                if(!info.Contains("490022924 5"))throw new InvalidDataException("本版 EV320 无利刃之影");
                if(info.Contains("2021-07-08 06:00:00"))
                    Add("320",daily,"#PVF_File\n"+info.Replace("2021-07-08 06:00:00","2038-01-19 11:14:07"));
            }
        }
        foreach(var (type,delta) in expected)
        {
            foreach(var (id,path) in delta)
                if(!touched.Contains(path)&&type is not ("stackable" or "town"))throw new InvalidDataException($"缺少配套资源 {type} {id} {path}");
            Console.WriteLine($"{type} +{delta.Count}");
        }
        MergePreservingWindows(work,source,output,profile,edits);
        using var check=PvfArchive.Open(output,profile);
        foreach(var path in stks.Values)
            if(check.Find(path)<0)throw new InvalidDataException("缺少活动脚本 "+path);
        if(scripts){Console.WriteLine($"核对 {stks.Count} 份脚本，下一步登记索引");return;}
        foreach(var (category,delta) in expected)
        {
            var index=Rows(check.ReadText(check.Find($"list/{category}.lst")));
            if(index.Count!=originalCounts[category]+delta.Count)throw new InvalidDataException("索引数量异常 "+category);
            foreach(var (id,path) in delta)
                if(!index.TryGetValue(id,out var result)||!result.Equals(path,StringComparison.OrdinalIgnoreCase)
                    ||check.Find(path)<0)throw new InvalidDataException($"新增资源回读失败 {category} {id} {path}");
        }
        foreach(long id in new long[]{490708342,490708343,490022924})
            if(check.ReadText(check.Find(Rows(check.ReadText(check.Find("list/stackable.lst")))[id])).Contains("[expiration date]"))
                throw new InvalidDataException("过期时间仍在 "+id);
        var products=Rows(check.ReadText(check.Find("list/stackable.lst")));
        foreach(long id in new long[]{490025771,490026073,490026238,490711015,490025699,490024517})
            Console.WriteLine($"{id}: {check.ReadText(check.Find(products[id])).Split('\n',StringSplitOptions.RemoveEmptyEntries)[1]}");
        Console.WriteLine($"回读完成，新增 {stks.Count} 件活动物品");
    }
}
