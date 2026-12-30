using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Encodings.Web;
using System.Security.Cryptography;

namespace FreshRoot;

internal sealed record RobotZone(uint Town,uint Area,int Count);

// Shared by the server and the Windows manager. Save the original PascalCase schema.
internal sealed record RobotConfig(bool Enabled, bool AllowFollow, int ShoutSeconds,
    string[] Names, string[] Messages, RobotZone[] Zones)
{
    internal static readonly JsonSerializerOptions Json=new(){
        PropertyNameCaseInsensitive=true,WriteIndented=true,Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    internal static (RobotConfig Config,string Revision) Read(string path)
    {
        var text=File.ReadAllText(path);
        var config=JsonSerializer.Deserialize<RobotConfig>(text,Json) ?? throw new InvalidDataException("假人配置为空。");
        return (config,RevisionOf(text));
    }
    private static string RevisionOf(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    internal void Validate()
    {
        if(Zones==null || Zones.Length is 0 or >128 || Zones.Any(z=>z==null || z.Count is <0 or >24) ||
           Zones.Select(z=>(z.Town,z.Area)).Distinct().Count()!=Zones.Length)
            throw new InvalidDataException("每个区域可以配置 0 至 24 个假人，区域不可重复。");
        int total=Zones.Sum(z=>z.Count);
        if(total>128 || Enabled && total==0) throw new InvalidDataException("开启时每频道需有 1 至 128 个假人。");
        if(ShoutSeconds is <0 or >86400 || ShoutSeconds is >0 and <30)
            throw new InvalidDataException("发言间隔请填 30 至 86400 秒，填 0 关闭。");
        if(Names==null || Names.Length>512 || Names.Any(n=>string.IsNullOrWhiteSpace(n)||n.Length>8||!n.All(char.IsLetterOrDigit))
           || Names.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=Names.Length)
            throw new InvalidDataException("名字须唯一，每个名字用 1 至 8 个汉字、字母或数字。");
        if(Enabled && total>Names.Length)throw new InvalidDataException($"配置了 {total} 个假人，只有 {Names.Length} 个名字。");
        if(Messages==null || Messages.Length>128 || Messages.Any(m=>string.IsNullOrWhiteSpace(m)||m.Length>60||m.Any(char.IsControl)))
            throw new InvalidDataException("每条发言须在 60 字以内，最多 128 条。");
    }

    internal string Save(string path,string revision)
    {
        Validate();
        string text=JsonSerializer.Serialize(this,Json)+Environment.NewLine;
        if(Encoding.UTF8.GetByteCount(text)>55000)throw new InvalidDataException("配置过大，请减少名字或发言。");
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllText(temp,text);
            using var guard=new FileStream(path+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None,1,FileOptions.DeleteOnClose);
            var previous=Read(path);
            if(previous.Revision!=revision)throw new IOException("配置已被修改，请重新读取后再保存。");
            if(!previous.Config.Zones.Select(z=>(z.Town,z.Area)).SequenceEqual(Zones.Select(z=>(z.Town,z.Area))))
                throw new InvalidDataException("区域列表已变化，请重新读取。");
            File.Replace(temp,path,path+".bak");
            return RevisionOf(text);
        }
        finally { if(File.Exists(temp))File.Delete(temp); }
    }
}
