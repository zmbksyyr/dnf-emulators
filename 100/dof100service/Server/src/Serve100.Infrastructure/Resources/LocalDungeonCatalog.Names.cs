using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    private readonly ConcurrentDictionary<(string Category,uint Id),string> names=new();
    /// <summary>客户端里显示的副本名；资源里没有名字时返回编号。</summary>
    public string DungeonName(uint id)=>ResourceName("dungeon",id);
    public string MonsterName(uint id)=>ResourceName("monster",id);
    private string ResourceName(string category,uint id)=>names.GetOrAdd((category,id),key=>
    {
        string name="";
        try
        {
            if(resources.ReadIndex(key.Category,Budget).Entries.TryGetValue(key.Id,out string? path))
            {
                var match=Regex.Match(resources.ReadText(path,Budget),@"(?m)^\[name\]\s*`([^`]*)`");
                name=resources.LocalizedText(match.Groups[1].Value).Trim();
                if(name.StartsWith('<')&&name.Contains("::",StringComparison.Ordinal))name="";
            }
        }
        catch(Exception error) when(error is InvalidDataException or IOException){/* 名字只用于显示。 */}
        return name.Length!=0?name:key.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
    });
}
