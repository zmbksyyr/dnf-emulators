using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115GmDungeonRules
{
    public sealed partial record Rule
    {
        public string? BossHpMode { get; init; }
        public int BossHpPercent { get; init; } = 100;
        public string? BossDefenseMode { get; init; }
        public int BossDefensePercent { get; init; } = 100;
    }

    public sealed partial record Match
    {
        public int BossHpPercent { get; init; } = 100;
        public int BossDefensePercent { get; init; } = 100;
    }

    private static bool ValidBossFactor(string? mode, int percent) =>
        mode is (null or "inherit" or "pvf" or "custom") && percent >= 100;

    private static int BossFactor(string? mode, int value, int legacyValue) =>
        mode switch { "custom" => value, "pvf" => 100, _ => legacyValue };

    private static Match WithBossFactors(Match match, Rule rule) => match with
    {
        BossHpPercent = BossFactor(rule.BossHpMode, rule.BossHpPercent, match.Percent),
        BossDefensePercent = BossFactor(rule.BossDefenseMode, rule.BossDefensePercent, match.DefensePercent)
    };

    private State AlignCatalog(State state)
    {
        if (state.SchemaVersion != 1 || string.IsNullOrWhiteSpace(state.CatalogVersion))
            throw new InvalidOperationException("无法识别副本规则版本。");

        var known = Dungeons.Select(d => d.Id).ToHashSet();
        bool changed = state.CatalogVersion != CatalogVersion;
        ValidateRules(state.Rules, known, changed);
        if (!changed)
            return state;

        var retained = new List<Rule>();
        foreach (var rule in state.Rules)
        {
            var ids = rule.DungeonIds.Where(known.Contains).ToArray();
            if (rule.Mode == "selected" && ids.Length == 0)
                continue;
            retained.Add(rule with { DungeonIds = ids, ExcludedIds = rule.ExcludedIds.Where(known.Contains).ToArray() });
        }
        return state with { CatalogVersion = CatalogVersion, Rules = retained.ToArray() };
    }

    private static byte[] ExtendPolicy(byte[] legacy, int bossHp, int bossDefense)
    {
        Array.Resize(ref legacy, 116);
        "HP10"u8.CopyTo(legacy);
        BinaryPrimitives.WriteInt32LittleEndian(legacy.AsSpan(108), bossHp);
        BinaryPrimitives.WriteInt32LittleEndian(legacy.AsSpan(112), bossDefense);
        return legacy;
    }

    private static byte[] EmptyPolicy(int dungeonId, uint revision, int version)
    {
        var record = EncodePolicy(dungeonId, 100, 0, revision, version == 10 ? 9 : version);
        return version == 10 ? ExtendPolicy(record, 100, 100) : record;
    }

    public byte[] PolicyBundle(State state, int version)
    {
        if (version != 10)
            return PolicyBundle(state);

        var ordered = Dungeons.OrderBy(d => d.Id).ToArray();
        var bundle = new byte[checked(8 + ordered.Length * 116)];
        "HPA2"u8.CopyTo(bundle);
        BinaryPrimitives.WriteInt32LittleEndian(bundle.AsSpan(4), ordered.Length);
        for (int i = 0; i < ordered.Length; i++)
            DungeonPolicy(state, ordered[i], ordered[i].Id, 10).CopyTo(bundle, 8 + i * 116);
        return bundle;
    }
}
