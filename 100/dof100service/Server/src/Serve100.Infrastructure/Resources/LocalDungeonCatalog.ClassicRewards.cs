using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    private readonly Dictionary<uint,LocalItemTemplate> _classicRewards=[];
    public LocalItemTemplate? ClassicRewardItem(uint id)
    {
        if(id is not (10306750 or 10308559 or LocalNormalFiend.Song))return null;
        lock(_classicRewards)
        {
            if(_classicRewards.TryGetValue(id,out var value))return value;
            if(!resources.ReadCommerceIndex("stackable").Entries.TryGetValue(id,out var path))return null;
            return _classicRewards[id]=LocalPvfGiftItemTemplates.Parse(id,false,resources.ReadText(path,Budget),resources.Probe(path).Sha256);
        }
    }
}
