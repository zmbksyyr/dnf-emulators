#nullable enable
using System;
using System.IO;
using System.Text.Json;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn110VirtualLottery
{
    // C27 historically rejected every jar containing a virtual candidate. Only
    // open the observed layouts whose item effects already have a delivery path.
    public static void Validate(PvfContentRecord jar, PvfContentRecord carrier)
    {
        if (jar.Sections.EnumerateObject().Any(p=>!Supported(p.Name, false)) ||
            carrier.Sections.EnumerateObject().Any(p=>!Supported(p.Name, true)))
            throw new InvalidDataException("Unverified virtual jar item, binding or disassembly rule");
    }

    public static Cn115ContentRewards.Draw[]? Resolve(Cn115ContentRewards? rewards,
        PvfContentRewardRecipe.Selection[] selections, CharacterRecord character, bool virtualDraw)
    {
        try { return rewards?.ResolveSelections(selections, "lottery", Random.Shared, character); }
        catch (Exception e) when (virtualDraw && e is InvalidOperationException or FormatException or JsonException)
        {
            throw new InvalidDataException("Ambiguous or malformed virtual lottery pool", e);
        }
    }

    static bool Supported(string name, bool carrier)
    {
        if (name.StartsWith("[/")) name = "[" + name.Substring(2);
        if (name is "[name]" or "[explain]" or "[grade]" or "[rarity]" or "[usable job]" or
            "[attach type]" or "[minimum level]" or "[weight]" or "[price]" or "[icon]" or
            "[field image]" or "[stackable type]" or "[move wav]" or "[instantly open]") return true;
        if (carrier) return name is "[smart drop group id]" or "[booster info]" or "[etc]" or "[mulit open limit]";
        return name is "[use reform ui]" or "[fix upgrade]" or "[int data]" or "[broadcast type]" or
            "[action type]" or "[prob control log item]" or "[expiration date]" or "[flavor text]" or
            "[icon marks]" or "[need material]" or "[detail explain for stackable]" or "[minimum fame value]" or
            "[lottery use cost]" or "[lottery use material]" or "[effective random option booster]" or "[action usable place]";
    }
}
