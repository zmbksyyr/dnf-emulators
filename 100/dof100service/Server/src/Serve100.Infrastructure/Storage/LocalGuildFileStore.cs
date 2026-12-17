using System.Text.Json;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

/// <summary>
/// 公会状态文件 runtime/data/guilds.json。整份 JSON，先写临时文件再原子替换，旧文件保留为 .bak。
/// 读失败（文件损坏）时抛出，不静默清空玩家公会。
/// </summary>
public sealed class LocalGuildFileStore(string root) : ILocalGuildStore
{
    private static readonly JsonSerializerOptions Options=new(){WriteIndented=true};
    private readonly string path=Path.Combine(Path.GetFullPath(root),"runtime","data","guilds.json");
    public string FilePath=>path;
    public LocalGuildState Load()
    {
        if(!File.Exists(path))return new();
        using var stream=File.OpenRead(path);
        return JsonSerializer.Deserialize<LocalGuildState>(stream,Options)??new();
    }
    public void Save(LocalGuildState state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp=path+".tmp";
        using(var stream=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None))
        {
            JsonSerializer.Serialize(stream,state,Options);
            stream.Flush(true);
        }
        if(File.Exists(path))File.Replace(temp,path,path+".bak");
        else File.Move(temp,path);
    }
}
