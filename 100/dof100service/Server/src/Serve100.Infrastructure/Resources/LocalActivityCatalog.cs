using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>活动进度用到的 PVF 事实。按需读取并缓存；读不到时按“不计进度”处理，不影响玩法。</summary>
public sealed partial class LocalActivityCatalog(PvfResourceProvider resources,ILocalEquipmentCraftCatalog? equipment):ILocalActivityCatalog
{
    private readonly ConcurrentDictionary<uint,(int Low,int High)?> _levels=[];
    public bool JoustReady
    {
        get
        {
            try
            {
                return resources.ReadIndex("monster",1024*1024).Entries.TryGetValue(LocalJoustHunt.Monster,out var mob)
                    &&resources.ReadIndex("stackable",1024*1024).Entries.TryGetValue(LocalJoustHunt.Fragment,out var fragment)
                    &&resources.ReadText(mob,1024*1024).Length>0&&resources.ReadText(fragment,1024*1024).Length>0;
            }
            catch(Exception ex) when(ex is IOException or InvalidDataException){return false;}
        }
    }
    public bool Recommended(uint dungeon,byte level)
        =>_levels.GetOrAdd(dungeon,Levels) is {} range&&level>=range.Low&&level<=range.High;
    public int? Rarity(uint template)=>equipment?.FindEquipment(template)?.Rarity;
    private (int,int)? Levels(uint dungeon)
    {
        try
        {
            if(!resources.ReadIndex("dungeon",1024*1024).Entries.TryGetValue(dungeon,out var path))return null;
            var match=RecommendedLevel().Match(resources.ReadText(path,1024*1024));
            return match.Success?(int.Parse(match.Groups[1].Value),int.Parse(match.Groups[2].Value)):null;
        }
        catch(Exception error) when(error is InvalidDataException or IOException){return null;}
    }
    [GeneratedRegex(@"\[recommended level\]\s+(\d{1,3})\s+(\d{1,3})",RegexOptions.IgnoreCase)]
    private static partial Regex RecommendedLevel();
}
