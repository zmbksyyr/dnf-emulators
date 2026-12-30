using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
namespace DNF115CN.Game.Protocol;

public static class PvfAlchemyReinforcementElixir
{
    public const uint Item = 2600025;
    public const string Policy = "local-cn562170-alchemy-reinforcement-additive1-r1";
    public const string Path = "stackable/professional/potion/secret_reinforcement.stk";
    public const string Sha256 = "8cf1116f46353e8cf336ccc5217d46330506c3d45c08c80a68d6908ebf9beb4b";
    public static bool Validate(PvfContentRecord item)
    {
        if (item.Id != Item) return false;
        if (item.Path != Path || !item.Sha256.Equals(Sha256,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Reinforcement elixir source identity changed");
        var type=Values("[stackable type]");var expert=Values("[expert type]");var duration=Values("[stat change duration]");
        if(type.Length!=2 || type[0].GetString()!="[expert town potion]" || !Number(type[1],0)
            || expert.Length!=1 || expert[0].GetString()!="[alchemist]"
            || duration.Length!=2 || !Number(duration[0],1800000) || duration[1].GetString()!="myself"
            || !Numbers("[minimum level]",1) || !Numbers("[cool time]",1800000)
            || !Numbers("[cooltime group]",351) || !Numbers("[cooltime maintenance]",1,1,1)
            || !Numbers("[effect maintenance]",1,1,1,0) || !Numbers("[need material]",10007531,4))
            throw new InvalidDataException("Reinforcement elixir profile changed");
        // [SERVER_POLICY] Add one percentage point to an eligible ordinary roll.
        // Activation consumes one elixir. The authored material pair remains acquisition
        // metadata. Its purchase-versus-use interpretation is not asserted as official.
        return true;
        bool Numbers(string tag,params int[] expected)
        {
            var values=Values(tag);
            return values.Length==expected.Length && !values.Where((value,i)=>!Number(value,expected[i])).Any();
        }
        JsonElement[] Values(string tag)
        {
            if(!item.Sections.TryGetProperty(tag,out var rows) || rows.ValueKind!=JsonValueKind.Array
                || rows.GetArrayLength()!=1 || rows[0].ValueKind!=JsonValueKind.Array)
                throw new InvalidDataException("Ambiguous reinforcement elixir "+tag);
            return rows[0].EnumerateArray().ToArray();
        }
    }
    private static bool Number(JsonElement value,int expected)
        => value.ValueKind==JsonValueKind.Number && value.TryGetInt32(out int number) && number==expected;
}