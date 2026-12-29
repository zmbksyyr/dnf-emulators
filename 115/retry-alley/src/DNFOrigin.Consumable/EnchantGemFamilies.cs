using System.Globalization;

namespace DNFOrigin.Consumable;

/// <summary>
/// The eight stackable families whose op-44 "use" is neither a plain grant nor a plain acknowledge.
/// Evidence for each row was read from the archive (see work/evidence/itemtypes_enchant_gem.md);
/// no field is inferred from its name alone.
/// </summary>
public enum EnchantGemFamily
{
    None = 0,
    /// <summary>[auto enchant] — 称号附魔宝珠: [bead limited usable item] lists the titles it may enchant.</summary>
    TitleEnchantBead = 1,
    /// <summary>[flag gem] — 守护珠: [mount flag index] is the flag equipment it mounts into.</summary>
    FlagGem = 2,
    /// <summary>[monster tarot card] — [lottery use cost] + [int data] triples (item, weight, count).</summary>
    MonsterTarotCard = 3,
    /// <summary>[scale effect] — [int data] is a client-side scale/fx parameter pair.</summary>
    ScaleEffect = 4,
    /// <summary>[gold kaleido] — 品级调整箱: [usable equip type] + [action type] kaleido mode.</summary>
    GoldKaleido = 5,
    /// <summary>[primeval legacy item change tickets] — [possible job and grow type] restriction only.</summary>
    PrimevalChangeTicket = 6,
    /// <summary>[multi upgradable legacy] — the 13 items that carry [random]→[random list] box data.</summary>
    MultiUpgradableLegacyBox = 7,
    /// <summary>[only effect] — [string data] ani + [shared effect]: animation only.</summary>
    OnlyEffect = 8,
}

/// <summary>What the script says about the family, with the line each value came from.</summary>
public sealed record EnchantGemPlan(
    EnchantGemFamily Family,
    string Evidence,
    IReadOnlyList<uint> TargetItems,
    IReadOnlyList<string> TargetSlots,
    IReadOnlyList<string> JobTokens,
    long UseCost,
    string Mode,
    int Primary,
    int Secondary,
    int SecondaryCount,
    IReadOnlyList<BoosterBranch> Branches,
    string Note)
{
    public static EnchantGemPlan Empty(EnchantGemFamily family, string evidence) =>
        new(family, evidence, Array.Empty<uint>(), Array.Empty<string>(), Array.Empty<string>(), 0, string.Empty, 0, 0, 0,
            Array.Empty<BoosterBranch>(), string.Empty);
}

/// <summary>Outcome of the eight-family dispatcher; never an exception.</summary>
public sealed record EnchantGemDecision(
    ConsumableStatus Status,
    ConsumableStrategy Strategy,
    EnchantGemFamily Family,
    string Type,
    string Reason,
    string Evidence,
    string Detail,
    IReadOnlyList<ItemGrant> Grants,
    bool Unlimited,
    EnchantGemPlan Plan);

/// <summary>
/// Handles the enchant / gem / card / ticket / effect families ahead of the 79-row matrix.
/// Three of the eight can be served completely (client-side effect acknowledge, weighted box grant);
/// four need a target equipment write the host does not model yet, so they answer a structured
/// "pending target" and consume nothing; one (tarot) additionally needs a gold debit.
/// </summary>
public static class EnchantGemFamilies
{
    private static readonly Dictionary<string, EnchantGemFamily> Map = new(StringComparer.Ordinal)
    {
        ["[auto enchant]"] = EnchantGemFamily.TitleEnchantBead,
        ["[flag gem]"] = EnchantGemFamily.FlagGem,
        ["[monster tarot card]"] = EnchantGemFamily.MonsterTarotCard,
        ["[scale effect]"] = EnchantGemFamily.ScaleEffect,
        ["[gold kaleido]"] = EnchantGemFamily.GoldKaleido,
        ["[primeval legacy item change tickets]"] = EnchantGemFamily.PrimevalChangeTicket,
        ["[multi upgradable legacy]"] = EnchantGemFamily.MultiUpgradableLegacyBox,
        ["[only effect]"] = EnchantGemFamily.OnlyEffect,
    };

    /// <summary>Types owned by this dispatcher; every other type stays with the matrix.</summary>
    public static IReadOnlyCollection<string> Types => Map.Keys;

    public static EnchantGemFamily Classify(PvfScript script) =>
        script.TypeValue() is { } type && Map.TryGetValue(type, out var family) ? family : EnchantGemFamily.None;

    public static EnchantGemDecision Decide(PvfScript script, IRandomSource random)
    {
        var type = script.TypeValue() ?? "(none)";
        if (!Map.TryGetValue(type, out var family))
        {
            return new EnchantGemDecision(ConsumableStatus.Rejected, ConsumableStrategy.Unknown, EnchantGemFamily.None, type,
                ConsumableReasons.UnknownType, $"{script.Path}:1", "type not owned by the enchant/gem dispatcher",
                Array.Empty<ItemGrant>(), false, EnchantGemPlan.Empty(EnchantGemFamily.None, $"{script.Path}:1"));
        }

        return family switch
        {
            EnchantGemFamily.ScaleEffect => ClientEffect(script, family, type, ScaleEffectParser.Parse(script)),
            EnchantGemFamily.OnlyEffect => ClientEffect(script, family, type, OnlyEffectParser.Parse(script)),
            EnchantGemFamily.MonsterTarotCard => Lottery(script, family, type, random),
            EnchantGemFamily.MultiUpgradableLegacyBox => LegacyBox(script, family, type, random),
            _ => TargetOnly(script, family, type),
        };
    }

    private static EnchantGemDecision ClientEffect(PvfScript script, EnchantGemFamily family, string type, EnchantGemPlan plan)
    {
        // [scale effect] / [only effect]: the script carries no item ids at all — the whole effect is
        // rendered by the client ([int data] scale pair / [string data] ani path + [shared effect]).
        var unlimited = ConsumableTypeTable.IsUnlimitedType(type) || script.Has("[unlimited waste]");
        var outcome = unlimited ? "client effect; stack kept ([unlimited waste])" : "client effect; consume 1 + acknowledge";
        return new EnchantGemDecision(ConsumableStatus.Applied, ConsumableStrategy.ClientSide, family, type,
            ConsumableReasons.ClientSide, plan.Evidence,
            plan.Note.Length == 0 ? outcome : $"{plan.Note}; {outcome}",
            Array.Empty<ItemGrant>(), unlimited, plan);
    }

    private static EnchantGemDecision Lottery(PvfScript script, EnchantGemFamily family, string type, IRandomSource random)
    {
        var plan = TarotLotteryParser.Parse(script);
        if (plan.Branches.Count == 0)
        {
            return new EnchantGemDecision(ConsumableStatus.Rejected, ConsumableStrategy.Reject, family, type,
                ConsumableReasons.EmptyBox, plan.Evidence, "no [int data] branches", Array.Empty<ItemGrant>(), false, plan);
        }
        if (plan.UseCost > 0)
        {
            // [lottery use cost] is the price of one draw. The matrix ledger has no currency port, so a
            // draw would either be free (economy hole) or debit gold outside the atomic write. Hold.
            return new EnchantGemDecision(ConsumableStatus.PendingCost, ConsumableStrategy.ConsumeOnly, family, type,
                ConsumableReasons.PendingCost, plan.Evidence,
                $"needs {plan.UseCost} gold before drawing 1 of {plan.Branches.Count} weighted rows; ledger has no wallet port",
                Array.Empty<ItemGrant>(), false, plan);
        }
        var grant = Roll(plan.Branches, random);
        return new EnchantGemDecision(ConsumableStatus.Applied, ConsumableStrategy.Grant, family, type,
            ConsumableReasons.Applied, plan.Evidence, $"free draw from {plan.Branches.Count} rows",
            grant is null ? Array.Empty<ItemGrant>() : new[] { grant }, false, plan);
    }

    private static EnchantGemDecision LegacyBox(PvfScript script, EnchantGemFamily family, string type, IRandomSource random)
    {
        var plan = LegacyRandomBoxParser.Parse(script);
        if (plan.Branches.Count == 0)
        {
            // 26 of the 42 [multi upgradable legacy] items carry no effect section at all and 3 carry only
            // [action type]: those stay the matrix's "structure unknown" (grade C), because the script says
            // nothing to contradict it. A [random] block that exists but yields no usable row is a real
            // empty box and gets its own code. Either way nothing is consumed.
            var reason = script.Has("[random]") ? ConsumableReasons.EmptyBox : ConsumableReasons.UnknownStructure;
            return new EnchantGemDecision(ConsumableStatus.Rejected, ConsumableStrategy.Reject, family, type,
                reason, plan.Evidence, plan.Note.Length == 0 ? "no [random list] rows" : plan.Note,
                Array.Empty<ItemGrant>(), false, plan);
        }
        var pick = EnchantGemFamilies.Roll(plan.Branches, random);
        return new EnchantGemDecision(ConsumableStatus.Applied, ConsumableStrategy.Grant, family, type,
            ConsumableReasons.Applied, plan.Evidence,
            $"box draw from {plan.Branches.Count} rows ({plan.Mode})",
            pick is null ? Array.Empty<ItemGrant>() : new[] { pick }, false, plan);
    }

    private static EnchantGemDecision TargetOnly(PvfScript script, EnchantGemFamily family, string type)
    {
        var plan = family switch
        {
            EnchantGemFamily.TitleEnchantBead => TitleEnchantBeadParser.Parse(script),
            EnchantGemFamily.FlagGem => FlagGemParser.Parse(script),
            EnchantGemFamily.GoldKaleido => KaleidoParser.Parse(script),
            EnchantGemFamily.PrimevalChangeTicket => PrimevalTicketParser.Parse(script),
            _ => EnchantGemPlan.Empty(family, $"{script.Path}:1"),
        };
        return new EnchantGemDecision(ConsumableStatus.PendingTarget, ConsumableStrategy.ConsumeOnly, family, type,
            ConsumableReasons.RequiresTarget, plan.Evidence, plan.Note, Array.Empty<ItemGrant>(), false, plan);
    }

    /// <summary>One weighted pick; kept identical to the [booster info] roll so behaviour is uniform.</summary>
    private static ItemGrant? Roll(IReadOnlyList<BoosterBranch> branches, IRandomSource? random)
    {
        if (branches.Count == 0)
        {
            return null;
        }
        if (branches.Count == 1 || random is null)
        {
            return new ItemGrant(GrantTarget.Stackable, branches[0].ItemId, branches[0].Count, "[random list]", branches[0].Line);
        }
        long total = branches.Sum(b => b.Weight);
        var roll = random.NextInt64(total);
        long cursor = 0;
        foreach (var branch in branches)
        {
            cursor += branch.Weight;
            if (roll < cursor)
            {
                return new ItemGrant(GrantTarget.Stackable, branch.ItemId, branch.Count, "[random list]", branch.Line);
            }
        }
        var last = branches[^1];
        return new ItemGrant(GrantTarget.Stackable, last.ItemId, last.Count, "[random list]", last.Line);
    }
}

/// <summary><c>[lottery use cost]</c> + <c>[int data]</c> triples: 22/22 [monster tarot card] items.</summary>
public static class TarotLotteryParser
{
    public static EnchantGemPlan Parse(PvfScript script)
    {
        var costSection = script.First("[lottery use cost]");
        var costTokens = costSection?.Tokens() ?? Array.Empty<string>();
        long cost = costTokens.Count > 0 && long.TryParse(PvfValue.Normalize(costTokens[0]), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0L;

        var section = script.First("[int data]");
        var evidence = $"{script.Path}:{(section?.Line ?? costSection?.Line ?? 1)}";
        if (section is null)
        {
            return EnchantGemPlan.Empty(EnchantGemFamily.MonsterTarotCard, evidence) with { UseCost = cost, Note = "[int data] missing" };
        }

        var tokens = section.Tokens();
        if (tokens.Count == 0 || tokens.Count % 3 != 0)
        {
            throw new ConsumableFormatException("[monster tarot card] rows are not (item, weight, count) triples", script.Path, section.Line);
        }
        var branches = new List<BoosterBranch>();
        for (var i = 0; i < tokens.Count; i += 3)
        {
            if (!uint.TryParse(tokens[i], out var item) || item == 0 || item == uint.MaxValue
                || !long.TryParse(tokens[i + 1], out var weight) || weight <= 0
                || !int.TryParse(tokens[i + 2], out var count) || count <= 0)
            {
                throw new ConsumableFormatException("invalid tarot row", script.Path, section.Line);
            }
            branches.Add(new BoosterBranch(item, weight, count, section.Line));
        }

        return new EnchantGemPlan(EnchantGemFamily.MonsterTarotCard, evidence, Array.Empty<uint>(), Array.Empty<string>(),
            Array.Empty<string>(), cost, "lottery", 0, 0, 0, branches,
            $"1 weighted draw from {branches.Count} rows, cost {cost} gold");
    }
}

/// <summary>
/// <c>[random]</c> → <c>[random list]</c> rows of (item, weight, count, flag). Present on 13 of the 42
/// [multi upgradable legacy] items. Row width 4 is the only alignment divisible across every observed
/// block (408/416/164/16 tokens); item ids resolve to real stackables (7740 面包, 897 品级调整箱,
/// 2540070 白金徽章 …) while id 1 has no stackable record and is skipped as a marker row.
/// </summary>
public static class LegacyRandomBoxParser
{
    public static EnchantGemPlan Parse(PvfScript script)
    {
        var random = script.First("[random]");
        var action = script.First("[action type]");
        var evidence = $"{script.Path}:{(random?.Line ?? action?.Line ?? 1)}";
        var mode = action is null ? "(none)" : string.Join(' ', action.Tokens().Select(PvfValue.Normalize));
        if (random is null)
        {
            return EnchantGemPlan.Empty(EnchantGemFamily.MultiUpgradableLegacyBox, evidence) with
            {
                Mode = mode,
                Note = "[random] missing: item carries no reward data",
            };
        }

        var lists = random.Children.Where(c => c.Tag == "[random list]").ToArray();
        var special = random.Child("[special item]")?.Tokens().Where(t => uint.TryParse(t, out _)).Select(t => uint.Parse(t)).ToArray()
            ?? Array.Empty<uint>();
        var advanced = random.Child("[advanced item]")?.Tokens().Where(t => uint.TryParse(t, out _)).Select(t => uint.Parse(t)).ToArray()
            ?? Array.Empty<uint>();

        if (lists.Length == 0)
        {
            return EnchantGemPlan.Empty(EnchantGemFamily.MultiUpgradableLegacyBox, evidence) with
            {
                Mode = mode,
                Note = "[random] has no [random list] block",
            };
        }

        // The archive repeats [random list] twice with different weights (10353831: 408 vs 164 tokens).
        // Which block applies depends on a condition the script never states, so the first block wins —
        // the same rule BoosterInfoParser uses for repeated [etc]/[avatar] blocks, and it never over-grants.
        var use = lists.FirstOrDefault(l => l.Tokens().Count > 0) ?? lists[0];
        var tokens = use.Tokens();
        var skipped = 0;
        var branches = new List<BoosterBranch>();
        if (tokens.Count == 0 || tokens.Count % 4 != 0)
        {
            throw new ConsumableFormatException("[random list] rows are not (item, weight, count, flag) quads", script.Path, use.Line);
        }
        for (var i = 0; i < tokens.Count; i += 4)
        {
            if (!uint.TryParse(tokens[i], out var item)
                || !long.TryParse(tokens[i + 1], out var weight) || weight <= 0
                || !int.TryParse(tokens[i + 2], out var count) || count <= 0
                || !int.TryParse(tokens[i + 3], out var flag) || (flag != 0 && flag != 1))
            {
                throw new ConsumableFormatException("invalid [random list] row", script.Path, use.Line);
            }
            if (item < 2)
            {
                // id 1 has no stackable record in the archive: a marker/currency row, never an item grant.
                skipped++;
                continue;
            }
            branches.Add(new BoosterBranch(item, weight, count, use.Line));
        }

        return new EnchantGemPlan(EnchantGemFamily.MultiUpgradableLegacyBox, evidence, special, Array.Empty<string>(),
            Array.Empty<string>(), 0, mode, lists.Length, skipped, advanced.Length, branches,
            $"1 weighted draw from {branches.Count} rows of block 1/{lists.Length}; {skipped} marker rows skipped; "
            + $"[special item] {special.Length}, [advanced item] {advanced.Length}");
    }
}

/// <summary><c>[auto enchant]</c>: 2063 items with [random title enchant] N, 210 with [choice title enchant] N M.</summary>
public static class TitleEnchantBeadParser
{
    public static EnchantGemPlan Parse(PvfScript script)
    {
        var beads = script.First("[bead limited usable item]");
        var targets = (beads?.Tokens() ?? Array.Empty<string>())
            .Where(t => uint.TryParse(PvfValue.Normalize(t), out _))
            .Select(t => uint.Parse(PvfValue.Normalize(t)))
            .ToArray();

        var random = script.First("[random title enchant]");
        var choice = script.First("[choice title enchant]");
        var expert = script.First("[expert type]");
        var evidence = $"{script.Path}:{(beads?.Line ?? random?.Line ?? choice?.Line ?? 1)}";

        var tokens = ((choice ?? random)?.Tokens() ?? Array.Empty<string>()).Select(PvfValue.Normalize).ToArray();
        // tokens 是数组（ToArray()），数组没有 Count 属性 —— 用 Length；写 Count 会解析成 LINQ 方法组并编译失败。
        var primary = tokens.Length > 0 && int.TryParse(tokens[0], out var p) ? p : 0;
        var secondary = tokens.Length > 1 && int.TryParse(tokens[1], out var s) ? s : 0;
        var mode = choice is not null ? "choice" : random is not null ? "random" : "(none)";

        var note = targets.Length == 0
            ? "bead without [bead limited usable item]: no legal target list"
            : $"applies a {mode} title enchant (index {primary}"
              + (mode == "choice" ? $", choices {secondary}" : string.Empty)
              + $") to one of {targets.Length} whitelisted titles"
              + (expert is null ? string.Empty : $"; expert {string.Join(' ', expert.Tokens().Select(PvfValue.Normalize))}")
              + "; needs the equipment-enchant write channel (title enchant slot), which the host does not model";

        return new EnchantGemPlan(EnchantGemFamily.TitleEnchantBead, evidence, targets, Array.Empty<string>(),
            Array.Empty<string>(), 0, mode, primary, secondary, targets.Length, Array.Empty<BoosterBranch>(), note);
    }
}

/// <summary><c>[flag gem]</c>: [mount flag index] names the flag equipment (equipment/character/common/flag/*.equ, [check mount gem]).</summary>
public static class FlagGemParser
{
    public static EnchantGemPlan Parse(PvfScript script)
    {
        var mount = script.First("[mount flag index]");
        var stat = script.First("[enchant]");
        var skill = script.First("[skill data up]") ?? stat?.Child("[skill data up]");
        var evidence = $"{script.Path}:{(mount?.Line ?? stat?.Line ?? 1)}";

        var ids = (mount?.Tokens() ?? Array.Empty<string>())
            .Where(t => uint.TryParse(PvfValue.Normalize(t), out _))
            .Select(t => uint.Parse(PvfValue.Normalize(t)))
            .ToArray();

        var note = (ids.Length == 0
                       ? "no [mount flag index]: mounts into any flag equipment"
                       : $"mounts into flag equipment {string.Join(',', ids)}")
                   + (stat is null ? "; no [enchant] stat block (mount-only material)" : $"; [enchant] carries {stat.Children.Count} stat rows")
                   + (skill is null ? string.Empty : "; [skill data up] carries a skill bonus")
                   + "; needs the flag-gem mount channel (flag equipment socket), which the host does not model";

        return new EnchantGemPlan(EnchantGemFamily.FlagGem, evidence, ids, Array.Empty<string>(), Array.Empty<string>(),
            0, "mount", stat?.Children.Count ?? 0, 0, 0, Array.Empty<BoosterBranch>(), note);
    }
}

/// <summary><c>[gold kaleido]</c>: [action type] kaleido mode + [usable equip type] + optional [check usable itemlevel].</summary>
public static class KaleidoParser
{
    public static EnchantGemPlan Parse(PvfScript script)
    {
        var action = script.First("[action type]");
        var slots = script.First("[usable equip type]");
        var level = script.First("[check usable itemlevel]");
        var evidence = $"{script.Path}:{(action?.Line ?? slots?.Line ?? 1)}";

        var actionTokens = (action?.Tokens() ?? Array.Empty<string>()).Select(PvfValue.Normalize).ToArray();
        var mode = actionTokens.Length == 0 ? "(none)" : actionTokens[0];
        var primary = actionTokens.Length > 1 && int.TryParse(actionTokens[1], out var p) ? p : 0;
        var secondary = actionTokens.Length > 2 && int.TryParse(actionTokens[2], out var s) ? s : 0;

        var slotTokens = (slots?.Tokens() ?? Array.Empty<string>()).Select(PvfValue.Normalize).ToArray();
        var levelTokens = (level?.Tokens() ?? Array.Empty<string>()).Select(PvfValue.Normalize).ToArray();

        var note = $"kaleido mode {mode} ({primary}"
                   + (actionTokens.Length > 2 ? $"/{secondary}" : string.Empty)
                   + $") on {string.Join(' ', slotTokens)}"
                   + (levelTokens.Length >= 2 ? $", item level {levelTokens[0]}..{levelTokens[1]}" : string.Empty)
                   + "; rewrites the target equipment's quality field, which the host stores opaquely — blocked";

        return new EnchantGemPlan(EnchantGemFamily.GoldKaleido, evidence, Array.Empty<uint>(), slotTokens,
            Array.Empty<string>(), 0, mode, primary, secondary, 0, Array.Empty<BoosterBranch>(), note);
    }
}

/// <summary><c>[primeval legacy item change tickets]</c>: [possible job and grow type] pairs, no reward data.</summary>
public static class PrimevalTicketParser
{
    public static EnchantGemPlan Parse(PvfScript script)
    {
        var action = script.First("[action type]");
        var possible = script.First("[possible job and grow type]");
        var data = script.First("[string data]");
        var evidence = $"{script.Path}:{(possible?.Line ?? action?.Line ?? 1)}";

        var tokens = (possible?.Tokens() ?? Array.Empty<string>()).Select(PvfValue.Normalize).ToArray();
        var jobs = tokens.Where(t => t.StartsWith('[') && !t.StartsWith("[/", StringComparison.Ordinal)).ToArray();
        var numbers = tokens.Where(t => int.TryParse(t, out _)).Select(int.Parse).ToArray();
        var mode = data is null ? (action is null ? "(none)" : string.Join(' ', action.Tokens().Select(PvfValue.Normalize)))
                                : string.Join(' ', data.Tokens().Select(PvfValue.Normalize));

        var note = $"changes the grow type of a primeval legacy weapon; allowed jobs/grow types "
                   + $"{(jobs.Length == 0 ? "(none listed)" : string.Join(' ', jobs))}"
                   + (numbers.Length == 0 ? string.Empty : $" indices {string.Join('/', numbers)}")
                   + (data is null ? string.Empty : $" ; [string data] {mode}")
                   + "; needs a target legacy equipment and the legacy-change write, which the host does not model";

        return new EnchantGemPlan(EnchantGemFamily.PrimevalChangeTicket, evidence, Array.Empty<uint>(), Array.Empty<string>(),
            jobs, 0, mode, 0, 0, 0, Array.Empty<BoosterBranch>(), note);
    }
}

/// <summary><c>[scale effect]</c>: [int data] holds two integers (e.g. 150 30, 75 30, 150 241).</summary>
public static class ScaleEffectParser
{
    public static EnchantGemPlan Parse(PvfScript script)
    {
        var section = script.First("[int data]");
        var evidence = $"{script.Path}:{(section?.Line ?? 1)}";
        var tokens = (section?.Tokens() ?? Array.Empty<string>()).Select(PvfValue.Normalize).ToArray();
        var numbers = tokens.Where(t => int.TryParse(t, out _)).Select(int.Parse).ToArray();
        var note = numbers.Length >= 2
            ? $"client scale/fx parameters {numbers[0]} {numbers[1]}"
            : "client scale/fx parameters (unparsed)";
        if (script.Has("[unlimited waste]"))
        {
            note += "; [unlimited waste] keeps the stack";
        }
        return new EnchantGemPlan(EnchantGemFamily.ScaleEffect, evidence, Array.Empty<uint>(), Array.Empty<string>(),
            Array.Empty<string>(), 0, "client fx", numbers.ElementAtOrDefault(0), numbers.ElementAtOrDefault(1), 0,
            Array.Empty<BoosterBranch>(), note);
    }
}

/// <summary><c>[only effect]</c>: [string data] ani path + label, [shared effect], optional [sub type].</summary>
public static class OnlyEffectParser
{
    public static EnchantGemPlan Parse(PvfScript script)
    {
        var data = script.First("[string data]");
        var sub = script.First("[sub type]");
        var evidence = $"{script.Path}:{(data?.Line ?? 1)}";
        var tokens = (data?.Tokens() ?? Array.Empty<string>()).Select(PvfValue.Normalize).ToArray();
        var note = tokens.Length > 0 ? $"client animation {tokens[0]}" : "client animation (no [string data])";
        if (sub is not null && int.TryParse((sub.Tokens().FirstOrDefault() ?? string.Empty).Trim('`'), out var subtype))
        {
            note += $"; [sub type] {subtype}";
        }
        if (script.Has("[shared effect]"))
        {
            note += "; [shared effect] broadcast by the client";
        }
        return new EnchantGemPlan(EnchantGemFamily.OnlyEffect, evidence, Array.Empty<uint>(), Array.Empty<string>(),
            Array.Empty<string>(), 0, "client animation", 0, 0, 0, Array.Empty<BoosterBranch>(), note);
    }
}
