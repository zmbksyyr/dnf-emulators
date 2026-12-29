using System.Text;
using System.Text.Json;

namespace Serve100.Host;

/// <summary>
/// GM「全服管理 / 频道管理」选择开放的频道。保存到 runtime/data/channel-settings.json，
/// 目录包与连接准入共用同一份状态，修改后立即生效；主入口 19 始终开放。
/// </summary>
public sealed class LocalChannelSettings
{
    public const ushort RequiredChannel=LocalChannelCatalog.TownId;
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private readonly object gate=new();
    private readonly string? file;
    private readonly ushort[] published;
    private readonly HashSet<ushort> known;
    private readonly HashSet<ushort> enabled;

    public LocalChannelSettings(string? file,IEnumerable<ushort> published,IEnumerable<ushort>? initial=null)
    {
        this.file=string.IsNullOrWhiteSpace(file)?null:Path.GetFullPath(file);
        this.published=published.Distinct().Order().ToArray();
        if(!this.published.Contains(RequiredChannel))
            throw new InvalidOperationException("Channel catalog lacks the required main channel "+RequiredChannel);
        known=this.published.ToHashSet();
        enabled=(initial is null?Load():Normalize(initial))??[..this.published];
    }

    public IReadOnlyList<ushort> Published=>published;

    public int EnabledCount { get { lock(gate) return enabled.Count; } }

    public bool IsEnabled(int channel)
    {
        if(channel is <1 or >ushort.MaxValue)return false;
        lock(gate)return enabled.Contains((ushort)channel);
    }

    public IReadOnlyList<ushort> EnabledChannels()
    {
        lock(gate)return enabled.Order().ToArray();
    }

    /// <summary>保存勾选的频道。未知编号拒绝；主入口自动保留。</summary>
    public (int Enabled,int Total) Save(IEnumerable<ushort> requested)
    {
        var next=requested.Distinct().ToArray();
        var unknown=next.Where(id=>!known.Contains(id)).ToArray();
        if(unknown.Length>0)throw new InvalidDataException("包含未知频道编号："+string.Join("、",unknown));
        var normalized=Normalize(next)!;
        lock(gate)
        {
            Persist(normalized);
            enabled.Clear();
            foreach(var id in normalized)enabled.Add(id);
            return(enabled.Count,published.Length);
        }
    }

    private HashSet<ushort>? Normalize(IEnumerable<ushort>? ids)
    {
        if(ids is null)return null;
        var set=ids.Where(known.Contains).ToHashSet();
        set.Add(RequiredChannel);
        return set;
    }

    private HashSet<ushort>? Load()
    {
        if(file is null||!File.Exists(file))return null;
        try
        {
            using var document=JsonDocument.Parse(File.ReadAllText(file,Encoding.UTF8));
            if(document.RootElement.ValueKind!=JsonValueKind.Object
                ||!document.RootElement.TryGetProperty("enabled",out var list)||list.ValueKind!=JsonValueKind.Array)return null;
            var ids=new List<ushort>();
            foreach(var item in list.EnumerateArray())
            {
                if(item.ValueKind!=JsonValueKind.Number||!item.TryGetUInt16(out ushort id))return null;
                ids.Add(id);
            }
            return Normalize(ids);
        }
        catch(Exception error) when(error is IOException or JsonException or UnauthorizedAccessException)
        {
            // 损坏或不可读的设置回退为全部开放，不阻止服务启动。
            return null;
        }
    }

    private void Persist(HashSet<ushort> ids)
    {
        if(file is null)return;
        string? directory=Path.GetDirectoryName(file);
        if(!string.IsNullOrEmpty(directory))Directory.CreateDirectory(directory);
        string temp=file+".tmp";
        File.WriteAllText(temp,JsonSerializer.Serialize(new {enabled=ids.Order().ToArray()},Json),new UTF8Encoding(false));
        File.Move(temp,file,overwrite:true);
    }
}
