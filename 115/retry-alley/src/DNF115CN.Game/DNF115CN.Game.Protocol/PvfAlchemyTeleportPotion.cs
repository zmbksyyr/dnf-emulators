using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>Baseline 56.2.17.0 alchemy teleport profile. Movement needs its native request handler.</summary>
public static class PvfAlchemyTeleportPotion
{
    public const uint Item = 2600014;
    public const string Path = "stackable/professional/potion/ptn_instantmovement.stk";
    public const string Sha256 = "19ff79019ff52ae5eb17deda26c0bb09c73a8d153a42fedf9e5fe1abb57e125d";
    private static readonly int[] Destinations = [1,2,3,4,5,6,9,11,14,17,18,20,21,22,30,31];
    public sealed record Rule(int MinimumLevel, int CooldownMilliseconds, IReadOnlyList<int> Towns);

    public static Rule? Read(PvfContentRecord source)
    {
        if (source.Id != Item) return null;
        if (source.Path != Path || !source.Sha256.Equals(Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Alchemy teleport source changed");
        var type = Tokens(source, "[stackable type]");
        if (type.Length != 2 || type[0].GetString() != "[teleport potion]" || type[1].GetInt32() != 0)
            throw new InvalidDataException("Alchemy teleport type changed");
        int minimum = Number(source, "[minimum level]");
        int cooldown = Number(source, "[cool time]");
        if (minimum != 60 || cooldown != 10000)
            throw new InvalidDataException("Alchemy teleport level or cooldown changed");
        var destinations = Tokens(source, "[int data]");
        if (destinations.Any(x => x.ValueKind != JsonValueKind.Number || !x.TryGetInt32(out _))
            || !destinations.Select(x => x.GetInt32()).SequenceEqual(Destinations))
            throw new InvalidDataException("Alchemy teleport destination list changed");
        var strings = Tokens(source, "[string data]");
        if (strings.Length != 16 || strings.Any(x => x.ValueKind != JsonValueKind.String || x.GetString() != ""))
            throw new InvalidDataException("Alchemy teleport destination labels changed");
        var expert = Tokens(source, "[expert type]");
        if (expert.Length != 1 || expert[0].GetString() != "[alchemist]")
            throw new InvalidDataException("Alchemy teleport profession metadata changed");
        var places = Tokens(source, "[action usable place]");
        if (places.Any(x => x.ValueKind != JsonValueKind.String)
            || !places.Select(x => x.GetString()).SequenceEqual(new[] { "[seria room]", "[village]" }))
            throw new InvalidDataException("Alchemy teleport allowed places changed");
        return new Rule(minimum, cooldown, Array.AsReadOnly(Destinations.ToArray()));
    }

    private static int Number(PvfContentRecord source, string tag)
    {
        var values = Tokens(source, tag);
        if (values.Length != 1 || values[0].ValueKind != JsonValueKind.Number || !values[0].TryGetInt32(out int value))
            throw new InvalidDataException("Alchemy teleport invalid number " + tag);
        return value;
    }

    private static JsonElement[] Tokens(PvfContentRecord source, string tag)
    {
        if (!source.Sections.TryGetProperty(tag, out var section) || section.ValueKind != JsonValueKind.Array
            || section.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.Array))
            throw new InvalidDataException("Alchemy teleport missing or invalid section " + tag);
        return section.EnumerateArray().SelectMany(x => x.EnumerateArray()).ToArray();
    }
}
