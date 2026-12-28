using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Star;

// Only the six known switches are exposed to the WebView. All paths are local and fixed.
internal static class PluginSettings
{
    private const string OnHash = "A8BF9CCEA0CA8E6856B9CFC6AF9E3D160D2A3335A90E2ED1C191AC81CBEACA2A";
    private const string OffHash = "67B2697997ABCA139CE0242561C7E9DB189DCD25A9AF5ED517A9CB3BEBC58C65";
    private static readonly string[] Names =
        ["AutoFire", "DpsMeter", "CombatPower", "EquipmentSwap", "PreventMinimize", "MultiInstance"];
    private static string Root => Path.GetFullPath(Path.Combine(Settings.Home, "..", "100Plugins"));
    private static string Module => Path.Combine(Root, "100CNPlugins.dll");
    private static string Profile(bool on) => Path.Combine(Settings.Home, "PluginProfiles", on ? "AutoFireOn.bin" : "AutoFireOff.bin");
    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
    private static readonly Regex Entry = new(@"^[ \t]*Enabled[ \t]*=[ \t]*([01])[ \t]*(?:[;#].*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static byte[] ReadFile(string path, int max)
    {
        var file=new FileInfo(path);
        if(!file.Exists || file.Length>max || file.LinkTarget!=null ||
           file.Directory?.LinkTarget!=null || new DirectoryInfo(Root).LinkTarget!=null)
            throw new InvalidDataException("文件缺失或不兼容");
        return File.ReadAllBytes(path);
    }

    // Replace the one ASCII digit in the selected section. Preserve BOM, comments, CRLF,
    // custom shortcuts, and the independent mouse and combo switches in AutoFire.ini.
    private sealed record Ini(string Path, byte[] Bytes, Encoding Codec, int Offset, bool Enabled)
    {
        public byte[] With(bool enabled)
        {
            var copy=Bytes.ToArray();
            Codec.GetBytes(enabled?"1":"0").CopyTo(copy,Offset);
            return copy;
        }
    }

    private static Ini ReadIni(string name)
    {
        string path=Path.Combine(Root,name,name+".ini");
        byte[] bytes=ReadFile(path,256*1024);
        Encoding codec=Encoding.Latin1; int prefix=0;
        if(bytes.AsSpan().StartsWith(Encoding.Unicode.Preamble)){codec=Encoding.Unicode;prefix=2;}
        else if(bytes.AsSpan().StartsWith(Encoding.BigEndianUnicode.Preamble)){codec=Encoding.BigEndianUnicode;prefix=2;}
        else if(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble)){codec=Encoding.UTF8;prefix=3;}
        string text=codec.GetString(bytes,prefix,bytes.Length-prefix);
        if(!bytes.AsSpan(prefix).SequenceEqual(codec.GetBytes(text)))throw new InvalidDataException("配置编码异常");
        string section=name is "MultiInstance" or "PreventMinimize" ? name : "General";
        bool active=false;
        Ini? result=null;
        int pos=0;
        foreach(var line in text.Split('\n'))
        {
            var trimmed=line.Trim();
            if(trimmed.StartsWith('['))active=trimmed.Equals("["+section+"]",StringComparison.OrdinalIgnoreCase);
            else if(active && Entry.Match(line.TrimEnd('\r')) is {Success:true} match)
            {
                if(result!=null)throw new InvalidDataException("配置包含重复开关");
                var flag=match.Groups[1];
                result=new(path,bytes,codec,prefix+codec.GetByteCount(text.AsSpan(0,pos+flag.Index)),flag.Value=="1");
            }
            pos+=line.Length+1;
        }
        return result??throw new InvalidDataException("未找到启用项");
    }

    private static byte[] Version(bool enabled)
    {
        var bytes=ReadFile(Profile(enabled),2*1024*1024);
        if(Hash(bytes)!=(enabled?OnHash:OffHash))throw new InvalidDataException("连发组件校验失败");
        return bytes;
    }

    private sealed record Switch(Ini Ini, bool Enabled, string Revision, byte[]? ModuleData=null);

    private static Switch Inspect(string name)
    {
        var ini=ReadIni(name);
        string version=Hash(ini.Bytes);
        if(name!="AutoFire")return new(ini,ini.Enabled,version);
        var dll=ReadFile(Module,2*1024*1024);
        string current=Hash(dll);
        if(current is not (OnHash or OffHash))throw new InvalidDataException("保留现有插件，版本不匹配");
        // Enabled=0 alone still starts AutoFire. The DLL profile determines whether it loads.
        _=Version(true);_=Version(false);
        return new(ini,current==OnHash,version+current,dll);
    }

    public static Dictionary<string,object> Read()
    {
        var items=new Dictionary<string,object>();
        foreach(string name in Names)
        {
            try
            {
                var entry=Inspect(name);
                items.Add(name,new {enabled=entry.Enabled,revision=entry.Revision});
            }
            catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                items.Add(name,new {error=e is InvalidDataException?e.Message:"配置不可读"});
            }
        }
        return items;
    }

    private sealed record Change(string Path, byte[] Before, byte[] After);

    private static void Replace(Change file)
    {
        string temp=file.Path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {stream.Write(file.After);stream.Flush(true);}
            if(!ReadFile(file.Path,2*1024*1024).AsSpan().SequenceEqual(file.Before))
                throw new InvalidOperationException("文件已变更，请重新打开插件设置");
            File.Replace(temp,file.Path,null);
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
    }

    public static void Save(JsonObject edits)
    {
        if(edits.Count==0||edits.Any(k=>!Names.Contains(k.Key)))throw new InvalidDataException("未识别的插件选项");
        var changes=new List<Change>();
        foreach(var (name,node) in edits)
        {
            var before=Inspect(name);
            if(node?["revision"]?.GetValue<string>()!=before.Revision)
                throw new InvalidOperationException("配置已变更，请重新打开插件设置");
            bool enable=node?["enabled"]?.GetValue<bool>()??throw new InvalidDataException("缺少开关状态");
            if(enable==before.Enabled)continue;
            var ini=before.Ini;
            if(enable!=ini.Enabled)changes.Add(new(ini.Path,ini.Bytes,ini.With(enable)));
            if(before.ModuleData!=null)changes.Add(new(Module,before.ModuleData,Version(enable)));
        }
        if(changes.Count==0)return;
        Bridge.RequireClosed();
        var committed=new Stack<Change>();
        try
        {
            foreach(var file in changes)
            {
                Replace(file);
                committed.Push(file);
                if(!File.ReadAllBytes(file.Path).AsSpan().SequenceEqual(file.After))
                    throw new IOException("插件设置回读失败");
            }
        }
        catch
        {
            bool ok=true;
            foreach(var file in committed)
            {
                try{Replace(new(file.Path,file.After,file.Before));}
                catch{ok=false;}
            }
            if(!ok)throw new IOException("部分文件未能还原，请退出游戏并检查插件目录");
            throw;
        }
    }
}
