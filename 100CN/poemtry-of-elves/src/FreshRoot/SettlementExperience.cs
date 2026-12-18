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
        56137 or 56139 or 56450 or 58501 or 58502 or 58503 or 59761 or 59762 or
        // Legacy named variants verified against the PVF monster paths and story placements.
        56426 or 59271 or 59758 or 70238 or 107003957 or
        // Legacy PVF Named paths without the .mob flag.
        56009 or 56427 or 58013 or 58014 or 59042 or 59043 or
        // Power station, Black Volcano and Metropolitan Center legacy story placements.
        56470 or 59517 or 56467 or 58006 or 59514 or 59038 or 56315 or 58544 or
        59031 or 59045 or 59046 or 59501 or 59511 or 59516 or 59759 or
        // Prison (59047), Meltdown and the sea route. Only normal placements
        // use these aliases, including when a later room promotes one to boss.
        59047 or 58016 or 59079 or 58528 or 107000181 or 107000178 or
        58526 or 58527 or 59053 or 59054 or 59505 or 59524 or 59525 or
        59753 or 59754 or 59755 or 59785 or 59786 or 56510 or 58018 or
        // Ghent and the Oceanic Express: individual legacy miniboss variants.
        56503 or 56501 or 56106 or 56714 or 56502 or 56713 or 56021 or
        56022 or 59015 or 59013 or 59014 or 56422 or 56001 or 56128 or
        56005 or 56002 or 56006 or 61184 or 56134 or 56135 or 56124 or 56008 or
        56030 or 59017 or 59016 or 56029 or 65473 or 65486 or 61192 or
        // Story variants with named counterparts in the PVF.
        56161 or 57051 or 56159 or 56476 or 56425 or 56468 or 58000 or 56162 or 56163 or
        56053 or 56054 or 56055 or 107000195 or 107000198 or
        56306 or 56307 or 107005002 or 56331 or 56309 or 59829 or 59824 or
        59826 or 59827 or 56805 or 56804 or 57106 or 57107 or 59828 or
        57108 or 109010967 or 109011604 or 109011606 or 109012980 or
        74625 or 75122 or 75109 or 75110 or 75119 or 74653;

    public void Record(byte kind, uint amount, uint monsterCode = 0, uint actorId = 0)
    {
        // Only override normal placements. Keep explicit ranks, combat and drops unchanged.
        if (kind >= 4) kind = 0;
        else if (kind == 0 && (NamedMonsters.Contains(monsterCode) || IsLegacyNamed(monsterCode)))
            kind = 4;
        if (kind == 4 && actorId != 0) {
            // One settlement entry per actor, independent of the XP award.
            namedActors.Add(actorId);
        }
        byType[kind] = (uint)Math.Min(uint.MaxValue, (ulong)byType[kind] + amount);
        Total = (uint)Math.Min(uint.MaxValue, (ulong)Total + amount);
    }
}
