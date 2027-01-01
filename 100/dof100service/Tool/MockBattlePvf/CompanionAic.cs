using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Infrastructure.Resources;

// Only dependencies reachable from the collection's cn100team actors. The
// launcher adapter gets the original scripts and additive .lst/.str edits.
internal static class CompanionAic
{
    private const string Package="100CN-Mobile-1.2/客户端/extend/100CN管理/作品/100CN典藏MOD/";
    private const string Team="aicharacter/cn100team/";
    private const int Budget=1024*1024;
    private static readonly Regex Row=new(@"^(\d+)\s+`([^`]+)`\s*$",RegexOptions.Multiline);
    private static readonly Regex ScriptRef=new(@"`([a-z0-9_]+)\.(ai|key)`");
    private static readonly Regex Label=new(@"\{8=`<(17|3)::([a-z0-9_]+)>`\}");
    private static readonly Regex Equipment=new(@"\[equipment\]([^\[]+)\[/equipment\]");
    private static readonly Regex Space=new(@"\s+");
    internal sealed record Asset(string Target,bool Merge,byte[] Bytes);

    internal static Plan Load(string zipPath,PvfResourceProvider original)
    {
        using var zip=ZipFile.OpenRead(zipPath);
        var entries=zip.Entries.Where(e=>e.FullName.StartsWith(Package,StringComparison.Ordinal)&&e.Name.Length!=0)
            .ToDictionary(e=>e.FullName[Package.Length..],StringComparer.OrdinalIgnoreCase);
        byte[] Read(string path)
        {
            using var source=entries[path].Open();
            using var bytes=new MemoryStream();
            source.CopyTo(bytes);
            return bytes.ToArray();
        }
        Dictionary<long,string> Index(string type)=>Row.Matches(Encoding.UTF8.GetString(Read($"merge/list/{type}.lst")))
            .ToDictionary(m=>long.Parse(m.Groups[1].Value),m=>m.Groups[2].Value);
        var actors=Index("aicharacter").Where(r=>r.Value.StartsWith(Team,StringComparison.Ordinal)).ToDictionary();
        var oldActors=original.ReadIndex("aicharacter",Budget).Entries;
        var oldEquipment=original.ReadCommerceIndex("equipment").Entries;
        var files=new List<Asset>();
        var linked=new HashSet<string>();
        var labels=new Dictionary<int,HashSet<string>> { [17]=[],[3]=[] };
        var gear=new HashSet<long>();
        string AddScript(string path)
        {
            byte[] bytes=Read("pvf/"+path);
            string script=Encoding.UTF8.GetString(bytes);
            if(!script.StartsWith("#PVF_File",StringComparison.Ordinal))throw new InvalidDataException(path);
            foreach(Match tag in Label.Matches(script))labels[int.Parse(tag.Groups[1].Value)].Add(tag.Groups[2].Value);
            files.Add(new(path,false,bytes));
            return script;
        }
        foreach(var (id,path) in actors)
        {
            if(path!=$"{Team}{id}.aic"||id is <1 or >80000)throw new InvalidDataException(path);
            string script=AddScript(path);
            foreach(Match file in ScriptRef.Matches(script))
            {
                string ext=file.Groups[2].Value;
                linked.Add($"{Team}{ext}/{file.Groups[1].Value}.{ext}");
            }
            var items=Equipment.Match(script).Groups[1].Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            if(items.Length==0||items.Length%3!=0)throw new InvalidDataException($"同行角色装备段无效 {path}");
            for(int i=0;i<items.Length;i+=3)
            {
                long code=long.Parse(items[i]);
                if(oldEquipment.ContainsKey(code))continue;
                if(items[i+1]!="2")throw new InvalidDataException($"本版缺战斗装备 {code} / {path}");
                gear.Add(code);
            }
        }
        foreach(string path in linked.Order())AddScript(path);
        var gearIndex=Index("equipment");
        var avatars=gear.Order().ToDictionary(id=>id,id=>gearIndex[id]);
        foreach(var (id,path) in avatars)
        {
            if(!path.StartsWith("equipment/character/",StringComparison.Ordinal)||!path.EndsWith($"m02g_{id}.equ",StringComparison.Ordinal))
                throw new InvalidDataException($"同行外观路径不符 {id} / {path}");
            AddScript(path);
        }
        void AddIndex(string type,IReadOnlyDictionary<long,string> old,Dictionary<long,string> rows)
        {
            var body=new StringBuilder("#PVF_File\r\n");
            foreach(var (id,path) in rows)
            {
                if(old.TryGetValue(id,out var used))throw new InvalidDataException($"现有 {type} 编号冲突 {id} / {used}");
                body.Append(id).Append("\t`").Append(path).Append("`\r\n");
            }
            files.Add(new($"list/{type}.lst",true,Encoding.UTF8.GetBytes(body.ToString())));
        }
        AddIndex("aicharacter",oldActors,actors);
        AddIndex("equipment",oldEquipment,avatars);
        var text=new Dictionary<string,string>();
        foreach(var (table,type) in new[]{(17,"aicharacter"),(3,"equipment")})
        {
            string path=$"string/{type}.chn.str";
            var rows=Encoding.UTF8.GetString(Read("merge/"+path)).Split('\n')
                .Select(line=>line.TrimEnd('\r').Split('>',2)).Where(parts=>labels[table].Contains(parts[0]))
                .ToDictionary(parts=>parts[0],parts=>parts[1]);
            var body=new StringBuilder();
            foreach(string key in labels[table].Order())
            {
                string token=$"<{table}::{key}>",value=rows[key];
                if(original.LocalizedText(token)!=token)throw new InvalidDataException($"已有同行文字键 {token}");
                text.Add(token,value);
                body.Append(key).Append('>').Append(value).Append("\r\n");
            }
            files.Add(new(path,true,Encoding.UTF8.GetBytes(body.ToString())));
        }
        if(actors.Count!=11781||linked.Count!=169||avatars.Count!=630||text.Count!=694)
            throw new InvalidDataException($"典藏 1.2 同行资源数量不符 {actors.Count}/{linked.Count}/{avatars.Count}/{text.Count}");
        Console.WriteLine($"同行 {actors.Count} AIC、{linked.Count} AI 和按键、{avatars.Count} 外观、{text.Count} 条文字，原有装备 {oldEquipment.Count} 项。");
        return new(files,oldActors,actors,oldEquipment,avatars,text);
    }

    internal sealed class Plan(IReadOnlyList<Asset> files,IReadOnlyDictionary<long,string> oldActors,
        Dictionary<long,string> actors,IReadOnlyDictionary<long,string> oldEquipment,
        Dictionary<long,string> avatars,Dictionary<string,string> labels)
    {
        internal IReadOnlyList<Asset> Files { get; }=files;
        internal void Verify(PvfResourceProvider candidate)
        {
            static void VerifyIndex(IReadOnlyDictionary<long,string> actual,IReadOnlyDictionary<long,string> old,
                Dictionary<long,string> additions)
            {
                if(actual.Count!=old.Count+additions.Count)throw new InvalidDataException("同行合并索引总数不符");
                foreach(var (id,path) in old.Concat(additions))
                    if(!actual.TryGetValue(id,out var value)||!path.Equals(value,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"同行合并索引不符 {id} / {path}");
            }
            VerifyIndex(candidate.ReadIndex("aicharacter",Budget).Entries,oldActors,actors);
            VerifyIndex(candidate.ReadCommerceIndex("equipment").Entries,oldEquipment,avatars);
            foreach(var (token,value) in labels)
                if(candidate.LocalizedText(token)!=value)throw new InvalidDataException($"同行名称回读不符 {token}");
            foreach(var file in Files.Where(f=>!f.Merge))
            {
                string actual=candidate.ReadText(file.Target,Budget);
                if(file.Target.EndsWith(".equ",StringComparison.Ordinal))
                {
                    if(!actual.Contains("[equipment type]")||!actual.Contains("[name]"))throw new InvalidDataException(file.Target);
                    continue;
                }
                string expected=Encoding.UTF8.GetString(file.Bytes)["#PVF_File".Length..];
                expected=Label.Replace(expected,m=>"`"+labels[$"<{m.Groups[1].Value}::{m.Groups[2].Value}>"]+"`");
                if(file.Target.EndsWith(".ai",StringComparison.Ordinal))expected=Regex.Replace(expected,@"(?<=\d)\.0\b","");
                if(Space.Replace(expected," ").Trim()!=Space.Replace(actual," ").Trim())
                    throw new InvalidDataException($"同行脚本回读不符 {file.Target}");
            }
            Console.WriteLine($"同行资源 {Files.Count} 项回读通过，原有角色和装备编号、路径均已保留。");
        }
    }
}
