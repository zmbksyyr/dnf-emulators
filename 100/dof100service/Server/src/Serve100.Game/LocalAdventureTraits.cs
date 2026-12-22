using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

// The native adventure_arad document carries four trait levels. Unknown fields stay in Extra
// because the ability action only writes Traits.
public sealed record LocalAdventureArad
{
    public ImmutableArray<int> Traits {get;init;}=[0,0,0,0];
    [JsonExtensionData] public Dictionary<string,JsonElement>? Extra {get;init;}

    [JsonIgnore] public long Points
    {
        get
        {
            if(Traits.IsDefault||Traits.Length!=4)throw new InvalidDataException("Invalid adventure trait list");
            long points=0;
            foreach(int level in Traits)
            {
                if(level<0)throw new InvalidDataException("Invalid adventure trait level");
                points=checked(points+level);
            }
            return points;
        }
    }

    public static LocalAdventureArad Normalize(LocalAdventureArad state)
    {
        if(state.Traits.IsDefault)state=state with {Traits=[0,0,0,0]};
        _=state.Points;
        return state;
    }
}

public static class LocalAdventureAradRules
{
    public const ushort Opcode=1795;
    // C1/1795 是 u32 能力序号 + u16 目标等级（绝对值）。序号 0..3 为四项能力，4 为初始化。
    // 每级花 1 点，总点数等于冒险团等级（成品服 7 级冒险团加到 1、5 后剩 1 点）。
    public const int TraitCount=4,Initialize=4;
    public static int Argument(int index,int level)=>index|level<<3;
    public static int Index(int argument)=>argument&7;

    public static LocalAdventureArad? Apply(LocalAdventureArad before,int argument,int adventureLevel)
    {
        long spent=before.Points;
        if(argument==Initialize)return before with {Traits=[0,0,0,0]};
        int index=Index(argument),level=argument>>3;
        // 降低单项等级没有成功样本，只能整体初始化。
        if(argument<0||index>=TraitCount||level<=before.Traits[index]||spent-before.Traits[index]+level>adventureLevel)return null;
        return before with {Traits=before.Traits.SetItem(index,level)};
    }
}
