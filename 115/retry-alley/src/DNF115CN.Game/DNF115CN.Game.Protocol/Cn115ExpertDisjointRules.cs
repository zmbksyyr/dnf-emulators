using System;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>First positive player-machine slice. Native wire and EXJ identity are proved.
/// Settlement arithmetic is SERVER_POLICY. Additional/big-win and variant rows remain gated.</summary>
public sealed class Cn115ExpertDisjointRules(PvfExpertJobCatalog catalog)
{
    public (uint Item, uint Count) Quote(PvfContentRecord source, byte machineLevel)
    {
        var definition = catalog.Find(ExpertJobCn115.Extraction)
            ?? throw new InvalidDataException("Missing player EXJ definition");
        var rule = PvfEquipmentRules.Read(source) ?? throw new InvalidDataException("Equipment rules unavailable");
        if (machineLevel == 0 || rule.Durability is not > 0 || rule.Type == "[odd]"
            || rule.Type.EndsWith(" avatar]", StringComparison.Ordinal) || rule.Type == "[creature]"
            || rule.Type.StartsWith("[artifact ", StringComparison.Ordinal)
            || PvfNpcShopCatalog.Scalar(source, "[rarity]") != 0
            || source.Sections.EnumerateObject().Any(p => p.Name.Contains("disjoint", StringComparison.Ordinal)
                || p.Name.Contains("growth", StringComparison.Ordinal) || p.Name.Contains("remodel", StringComparison.Ordinal))
            || (source.Sections.TryGetProperty("[impossible contents]", out var impossible)
                && impossible.ToString().Contains("disjoint", StringComparison.Ordinal)))
            throw new InvalidDataException("Player disjoint source needs an independent result contract");
        var group = definition.DisjointRules?.FindGroup(rule.MinimumLevel)
            ?? throw new InvalidDataException("Missing player EXJ level group");
        // 082d9a20 stores machineLevel-1, rarity, variant. Only normal variant zero is enabled.
        var row = group.Results.SingleOrDefault(r => r.Key0 == machineLevel - 1 && r.Key1 == 0 && r.Key2 == 0);
        if (row == null || row.AdditionalKey != 0 || row.BigWinKey != 0 || row.Parameter != 0
            || group.BaseConstant <= 0 || row.Coefficient <= 0)
            throw new InvalidDataException("Player disjoint result contract unavailable");
        // [SERVER_POLICY] Deterministic base yield from this player's EXJ row.
        // Never use NPC disjoint.etc or claim the unresolved native random formula.
        double amount = Math.Floor((double)PvfNpcShopCatalog.SaleValue(source) * row.Coefficient / group.BaseConstant);
        if (!double.IsFinite(amount) || amount > uint.MaxValue) throw new InvalidDataException("Player result overflow");
        return (row.Item, Math.Max(1u, checked((uint)Math.Max(0, amount))));
    }
}
