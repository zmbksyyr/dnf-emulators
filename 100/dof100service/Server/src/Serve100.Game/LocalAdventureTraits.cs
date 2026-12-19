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
    // C1/1795 carries a u32 trait index followed by a u8 level. Only stamina (index 0)
    // level 1 apply and the initialize request (index 4) are accepted.
    public const int ApplyStamina=1,Initialize=4;

    public static LocalAdventureArad? Apply(LocalAdventureArad before,int argument)
    {
        _=before.Points;
        if(argument==Initialize)return before with {Traits=[0,0,0,0]};
        if(argument!=ApplyStamina||before.Traits[0]!=0)return null;
        return before with {Traits=before.Traits.SetItem(0,1)};
    }
}
