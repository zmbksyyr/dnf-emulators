using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.RegularExpressions;

internal static class LocalPvfIndex
{
    static string Field(string text, string tag)
    {
        int i=text.IndexOf(tag,StringComparison.OrdinalIgnoreCase);
        if(i<0)return "";
        i+=tag.Length;
        while(i<text.Length && char.IsWhiteSpace(text[i]))i++;
        if(i>=text.Length||text[i]!='`')return "";
        int end=text.IndexOf('`',i+1);
        return end<0?"":text[(i+1)..end].Trim();
    }

    public static string Kind(string s) => Field(s,"[stackable type]").Trim('[',']') switch
    {
        "material"=>"material", "quest"=>"questitem",
        "waste" or "consumable"=>"consumable", _=>"stackable"
    };

    // Use the bundled offline reader when the standalone GM profile is absent.
    public static void Build(string pvf, Action<int,int> progress)
    {
        string? reader = null;
        for(var root = new DirectoryInfo(AppContext.BaseDirectory); root != null; root = root.Parent)
        {
            var path = Path.Combine(root.FullName,"单机","Server100-v1.2.8","runtime","bin","Serve100.dll");
            if(File.Exists(path)){ reader=path; break; }
        }
        if(reader==null) throw new FileNotFoundException("没有找到本机 Serve100 读取组件或 Client100Profile.json。");
        var context=new AssemblyLoadContext("GM-PVF",isCollectible:true);
        context.Resolving+=(ctx,n)=>{
            var file=Path.Combine(Path.GetDirectoryName(reader)!, n.Name+".dll");
            return File.Exists(file)?ctx.LoadFromAssemblyPath(file):null;
        };
        try
        {
            var type=context.LoadFromAssemblyPath(reader).GetType("Serve100.GameWorld.NativePvf100.PvfArchive",true)!;
            const BindingFlags flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance;
            var archive=type.GetMethod("Open",flags)!.Invoke(null,new object[]{pvf})!;
            using var disposable=archive as IDisposable;
            var find=type.GetMethod("Find",flags)!;
            var read=type.GetMethod("ReadText",flags)!;
            string Text(string p){
                int i=(int)find.Invoke(archive,new object[]{p})!;
                return i<0?"":(string?)read.Invoke(archive,new object[]{i})??"";
            }
            var rows=new List<(int id,string path,string kind)>();
            foreach(var kind in new[]{"equipment","stackable","creature","skin","quest"}){
                string data=Text("list/"+kind+".lst");
                if(kind=="creature" && data.Length==0)data=Text("creature/creature.lst");
                foreach(Match m in Regex.Matches(data,@"(\d+)\s+`([^`]+)`"))
                    if(int.TryParse(m.Groups[1].Value,out int id))rows.Add((id,m.Groups[2].Value.Replace('\\','/'),kind));
            }
            var items=new List<(int id,string name,string kind)>();
            var quests=new List<(int id,string name,string type,string grade)>();
            int n=0;
            foreach(var row in rows){
                if(n++%500==0)progress(n,rows.Count);
                string s;
                try{s=Text(row.path);}catch(TargetInvocationException){continue;}
                var name=Field(s,"[name]");
                if(name.Length==0)continue;
                if(row.kind=="quest"){quests.Add((row.id,name,Field(s,"[type]").Trim('[',']'),Field(s,"[grade]").Trim('[',']')));continue;}
                string kind=row.kind;
                if(kind=="stackable") kind=Kind(s);
                items.Add((row.id,name,kind));
            }
            int qt=rows.Count(r=>r.kind=="quest"), it=rows.Count-qt;
            if(items.Count==0||quests.Count==0||!items.Any(i=>i.id==3166&&i.kind=="material"&&i.name=="下级元素结晶"))
                throw new InvalidDataException($"PVF 目录校验失败，物品 {items.Count}/{it}，任务 {quests.Count}/{qt}，未覆盖旧索引。");
            var generatedAtUtc=DateTime.UtcNow;
            void Save(string file,object data){
                var dest=Path.Combine(AppContext.BaseDirectory,file);
                using(var output=File.Create(dest+".tmp")) JsonSerializer.Serialize(output,data);
                File.Move(dest+".tmp",dest,true);
            }
            Save("items.json",new{pvfPath=pvf,generatedAtUtc,count=items.Count,total=it,skipped=it-items.Count,items=items.OrderBy(i=>i.id).Select(i=>new{i.id,i.name,i.kind})});
            Save("quests.json",new{pvfPath=pvf,generatedAtUtc,count=quests.Count,total=qt,skipped=qt-quests.Count,quests=quests.OrderBy(i=>i.id).Select(i=>new{i.id,i.name,i.type,i.grade})});
            progress(n,n);
        }
        finally{context.Unload();}
    }
}
