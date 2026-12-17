using System.Security.Cryptography;
using System.Text;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    // This is a raid-only map. Never put it in Available() for an ordinary town.
    private static LocalDungeonDefinition? PrepareOzmaGuide(string world,string text,
        Func<uint,string> readMap,Func<uint,bool> knownMonster)
    {
        if(!Numbers(world).Contains((long)LocalOzmaGuide.Entrance)
            ||Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))!=
              "6FF1E9042E5C3477AE90200F63A293F3F9B9830EC9C6AD4F9A885397A7928776")return null;
        var parsed=ParseDefinition(LocalOzmaGuide.Entrance,text,readMap,knownMonster,0);
        if(parsed is not {MinimumLevel:100,Difficulty:0,Start:{X:0,Y:0,MapId:400004342},
            BossX:4,BossY:0,DisableDrops:true,DisableClearReward:true}
            ||!parsed.Rooms.Any(r=>r is {X:1,Y:0,MapId:400004343,Monsters.Length:6}))return null;
        // [no fatigue], [disable exp], [disable drop item] and [disable clear reward].
        return parsed with {EntryFatigueCost=0,RoomFatigueCost=0,DisableExperience=true,
            UsesOrdinaryRewards=false,ExperienceMultiplier=0};
    }
}
