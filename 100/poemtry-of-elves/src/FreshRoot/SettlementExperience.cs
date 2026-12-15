using System;
using System.Collections.Frozen;
using System.IO;
using System.Text.Json;

namespace FreshRoot;

// Per run. Death replays are filtered by KilledByMap before EXP is awarded.
public sealed class SettlementExperience
{
    private readonly uint[] byType = new uint[5];
    public uint Champion => byType[1];
    public uint SuperChampion => byType[2];
    public uint Boss => byType[3];
    public uint Named => byType[4];
    private readonly System.Collections.Generic.SortedSet<uint> namedActors = new();
    public System.Collections.Generic.IReadOnlyCollection<uint> NamedActors => namedActors;
    public uint Total { get; private set; }

    public void Reset()
    {
        Array.Clear(byType);
        Total = 0;
        namedActors.Clear();
    }

    // Script.pvf monster list, only .mob entries with [is named monster] 1.
    private static readonly FrozenSet<uint> NamedMonsters = LoadNamedMonsters();

    private static FrozenSet<uint> LoadNamedMonsters()
    {
        using var stream = typeof(SettlementExperience).Assembly
            .GetManifestResourceStream("FreshRoot.named-monsters.json")
            ?? throw new InvalidDataException("Missing named monster catalog");
        var ids = JsonSerializer.Deserialize<uint[]>(stream);
        if (ids is not { Length: > 0 }) throw new InvalidDataException("Empty named monster catalog");
        return ids.ToFrozenSet();
    }

    // Legacy .mob files can omit the flag, including Axion (57967) and
    // the named guards of the Despot King's altar. Do not match by display name.
    private static bool IsLegacyNamed(uint code) => code is
        50000 or 50001 or 50004 or 50006 or 50007 or 50008 or
        50023 or 50024 or 50030 or 50031 or 50032 or 50033 or 50034 or
        50062 or 50063 or 50073 or 50074 or 50075 or 50076 or 50077 or
        50078 or 50079 or 50080 or 50081 or 50082 or 50083 or 50084 or
        50085 or 50087 or 50088 or 50089 or 50090 or 50091 or 50093 or 50095 or
        56137 or 56139 or 56450 or 58502 or 58503 or 59761 or 59762 or
        // Legacy named variants verified against the PVF monster paths and story placements.
        56426 or 59271 or 59758 or 70238 or 107003957;

    public void Record(byte kind, uint amount, uint monsterCode = 0, uint actorId = 0)
    {
        // Only override normal placements. Keep explicit ranks, combat and drops unchanged.
        if (kind >= 4) kind = 0;
        else if (kind == 0 && (NamedMonsters.Contains(monsterCode) || IsLegacyNamed(monsterCode)))
            kind = 4;
        if (kind == 4 && actorId != 0) namedActors.Add(actorId);
        byType[kind] = (uint)Math.Min(uint.MaxValue, (ulong)byType[kind] + amount);
        Total = (uint)Math.Min(uint.MaxValue, (ulong)Total + amount);
    }
}
