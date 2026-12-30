using System.Globalization;

namespace DNFOrigin.Consumable;

/// <summary>
/// The strengthen / amplify / recipe / creature-exp families owned by this dispatcher.
/// Every field below was read from the 474 real scripts dumped out of Script.pvf
/// (see work/evidence/itemtypes_upgrade.md); nothing is inferred from an item's name.
/// </summary>
public enum UpgradeFamily
{
    None = 0,
    /// <summary>[upgrade limit cube] with [upgrade limit cube info] — 129 items: A/B condition + [result item].</summary>
    LimitCube = 1,
    /// <summary>[upgrade limit cube] with [condition vector info] — 29 items: N × [condition].</summary>
    ConditionCube = 2,
    /// <summary>[upgrade limit cube] with [condition vector info] + [cera item changer custom window] — 10 items.</summary>
    CeraChangerCube = 3,
    /// <summary>[item upgrad buff usual upgrade] — 22 items, [stat change duration] 强化 buff.</summary>
    UsualUpgradeBuff = 4,
    /// <summary>[item upgrad buff amplify upgrade] — 17 items, 增幅 buff.</summary>
    AmplifyUpgradeBuff = 5,
    /// <summary>[dungeon and life recipe] — 138 items, 130 with [action type] + [use action packet].</summary>
    DungeonLifeRecipe = 6,
    /// <summary>[dungeon and life booster] — 73 items, [booster info]/[dungeon and life items].</summary>
    DungeonLifeBooster = 7,
    /// <summary>[booster item crafting] — 27 items, two [etc] blocks (guaranteed + N draws).</summary>
    CraftingBooster = 8,
    /// <summary>[aeterna recipe] — 18 items, [result info] + one [etc] block.</summary>
    AeternaRecipe = 9,
    /// <summary>[creature expitem] — 11 items, no exp amount anywhere in the script.</summary>
    CreatureExpItem = 10,
}

/// <summary>One "item × count" condition/cost line with the line it was read from.</summary>
public sealed record UpgradeCostLine(uint ItemId, int Count, int Line);

/// <summary>[condition result bonus] line: fires when the drawn result equals <see cref="KeyItemId"/>.</summary>
public sealed record CubeBonusLine(uint KeyItemId, uint ItemId, int Count, int Line);

/// <summary>One [condition] branch of a [condition vector info] cube.</summary>
public sealed record CubeBranch(
    IReadOnlyList<uint> Inputs,
    IReadOnlyList<BoosterBranch> Results,
    IReadOnlyList<CubeBonusLine> Bonuses,
    IReadOnlyList<BoosterBranch> SealedResults,
    int Line);

/// <summary>What the script says about one upgrade/crafting/creature item.</summary>
public sealed record UpgradePlan(
    UpgradeFamily Family,
    string Evidence,
    string Shape,
    IReadOnlyList<uint> AcceptedTargets,
    IReadOnlyList<UpgradeCostLine> ExtraCost,
    IReadOnlyList<BoosterBranch> Results,
    IReadOnlyList<CubeBranch> Branches,
    IReadOnlyList<BoosterGroup> Groups,
    IReadOnlyList<UpgradeCostLine> Cost,
    int BuffValue,
    int BuffDurationMs,
    int BuffCooldownMs,
    int BuffCooldownGroup,
    IReadOnlyList<string> BuffConditions,
    string Note)
{
    public static UpgradePlan Empty(UpgradeFamily family, string evidence) =>
        new(family, evidence, string.Empty, Array.Empty<uint>(), Array.Empty<UpgradeCostLine>(),
            Array.Empty<BoosterBranch>(), Array.Empty<CubeBranch>(), Array.Empty<BoosterGroup>(),
            Array.Empty<UpgradeCostLine>(), 0, 0, 0, -1, Array.Empty<string>(), string.Empty);

    public int TotalDraws => Groups.Sum(g => g.Slots);
}

/// <summary>Outcome of the upgrade dispatcher; never an exception.</summary>
public sealed record UpgradeDecision(
    ConsumableStatus Status,
    ConsumableStrategy Strategy,
    UpgradeFamily Family,
    string Type,
    string Reason,
    string Evidence,
    string Detail,
    IReadOnlyList<ItemGrant> Grants,
    bool Unlimited,
    UpgradePlan Plan);

/// <summary>
/// Handles [upgrade limit cube] / [item upgrad buff * upgrade] / [dungeon and life recipe] /
/// [dungeon and life booster] / [booster item crafting] / [aeterna recipe] / [creature expitem]
/// ahead of the 79-row matrix.
///
/// Why these families need a dedicated branch:
///   · the cube's outcome depends on the *selected* target item, which the op-44 body does not carry,
///     so it answers "pending target" with the accepted list instead of a bare matrix reject;
///   · [booster item crafting] and [dungeon and life booster] must roll **every** block of [booster info]
///     (27/27 crafting items carry two [etc] blocks = 1 guaranteed + N draws; 6/73 boosters carry 2-4
///     groups), while the matrix's default BoosterRollMode keeps one block per category and under-grants;
///   · [aeterna recipe] is a plain weighted grant that the matrix never mapped;
///   · [creature expitem] and [dungeon and life recipe] carry no amount/product at all, so they must fail
///     closed with an explicit reason instead of silently consuming the item.
/// </summary>
public static class UpgradeFamilies
{
    private static readonly Dictionary<string, UpgradeFamily> Map = new(StringComparer.Ordinal)
    {
        ["[upgrade limit cube]"] = UpgradeFamily.LimitCube,
        ["[item upgrad buff usual upgrade]"] = UpgradeFamily.UsualUpgradeBuff,
        ["[item upgrad buff amplify upgrade]"] = UpgradeFamily.AmplifyUpgradeBuff,
        ["[dungeon and life recipe]"] = UpgradeFamily.DungeonLifeRecipe,
        ["[dungeon and life booster]"] = UpgradeFamily.DungeonLifeBooster,
        ["[booster item crafting]"] = UpgradeFamily.CraftingBooster,
        ["[aeterna recipe]"] = UpgradeFamily.AeternaRecipe,
        ["[creature expitem]"] = UpgradeFamily.CreatureExpItem,
    };

    /// <summary>Types owned by this dispatcher; every other type stays with the matrix.</summary>
    public static IReadOnlyCollection<string> Types => Map.Keys;

    public static UpgradeFamily Classify(PvfScript script)
    {
        if (script.TypeValue() is not { } type || !Map.TryGetValue(type, out var family))
        {
            return UpgradeFamily.None;
        }
        if (family != UpgradeFamily.LimitCube)
        {
            return family;
        }
        // The cube's three grammars are told apart by their sections, not by the type line.
        if (script.Has("[upgrade limit cube info]"))
        {
            return UpgradeFamily.LimitCube;
        }
        if (script.Has("[condition vector info]"))
        {
            return script.Has("[cera item changer custom window]")
                ? UpgradeFamily.CeraChangerCube
                : UpgradeFamily.ConditionCube;
        }
        return UpgradeFamily.None;
    }

    public static UpgradeDecision Decide(PvfScript script, IRandomSource random)
        => Decide(script, random, materialCostsAvailable: false);

    public static UpgradeDecision Decide(PvfScript script, IRandomSource random, bool materialCostsAvailable)
    {
        var type = script.TypeValue() ?? "(none)";
        var family = Classify(script);
        if (family == UpgradeFamily.None)
        {
            return new UpgradeDecision(ConsumableStatus.Rejected, ConsumableStrategy.Unknown, UpgradeFamily.None, type,
                ConsumableReasons.UnknownType, $"{script.Path}:1",
                "type not owned by the upgrade dispatcher, or its grammar is absent",
                Array.Empty<ItemGrant>(), false, UpgradePlan.Empty(UpgradeFamily.None, $"{script.Path}:1"));
        }

        UpgradePlan plan;
        try
        {
            plan = Parse(script, family);
        }
        catch (ConsumableFormatException ex)
        {
            return new UpgradeDecision(ConsumableStatus.Rejected, ConsumableStrategy.Unknown, family, type,
                ConsumableReasons.UnknownStructure, $"{ex.Path}:{ex.Line}", ex.Message,
                Array.Empty<ItemGrant>(), false, UpgradePlan.Empty(family, $"{ex.Path}:{ex.Line}"));
        }

        return family switch
        {
            UpgradeFamily.LimitCube or UpgradeFamily.ConditionCube or UpgradeFamily.CeraChangerCube => TargetHold(family, type, plan),
            UpgradeFamily.AeternaRecipe => GrantAll(family, type, plan, random),
            UpgradeFamily.DungeonLifeBooster or UpgradeFamily.CraftingBooster => Boosters(family, type, plan, random, materialCostsAvailable),
            UpgradeFamily.UsualUpgradeBuff or UpgradeFamily.AmplifyUpgradeBuff => Buff(family, type, plan),
            UpgradeFamily.CreatureExpItem => CreatureExp(type, plan),
            _ => Recipe(type, plan),
        };
    }

    // ---------------------------------------------------------------- decisions

    private static UpgradeDecision TargetHold(UpgradeFamily family, string type, UpgradePlan plan)
    {
        // op 44 carries no target slot, so a cube can only be planned, never committed, from here.
        var preview = plan.Results.Count > 0
            ? $" first result row {plan.Results[0].ItemId}x{plan.Results[0].Count} (weight {plan.Results[0].Weight} of {plan.Results.Sum(r => r.Weight)})"
            : string.Empty;
        var cost = plan.ExtraCost.Count == 0
            ? "no extra material"
            : "plus " + string.Join('+', plan.ExtraCost.Select(c => $"{c.ItemId}x{c.Count}"));
        var detail = family == UpgradeFamily.CeraChangerCube
            ? $"{plan.AcceptedTargets.Count} accepted targets, {plan.Shape}; needs [use transformation gauge] + the [cera item changer custom window] protocol"
            : $"{plan.AcceptedTargets.Count} accepted targets, {plan.Shape}; consumes 1 cube {cost};{preview}; target slot arrives with the UI packet, not with op 44";

        return new UpgradeDecision(ConsumableStatus.PendingTarget, ConsumableStrategy.ConsumeOnly, family, type,
            ConsumableReasons.RequiresTarget, plan.Evidence, detail, Array.Empty<ItemGrant>(), false, plan);
    }

    private static UpgradeDecision GrantAll(UpgradeFamily family, string type, UpgradePlan plan, IRandomSource random)
    {
        var grants = Draw(plan.Groups, random);
        if (grants.Count == 0)
        {
            return new UpgradeDecision(ConsumableStatus.Rejected, ConsumableStrategy.Reject, family, type,
                ConsumableReasons.EmptyBox, plan.Evidence, "no weighted row in the script",
                Array.Empty<ItemGrant>(), false, plan);
        }
        return new UpgradeDecision(ConsumableStatus.Applied, ConsumableStrategy.Grant, family, type,
            ConsumableReasons.Applied, plan.Evidence,
            $"{grants.Count} draw(s) from {plan.Groups.Count} block(s); [result info] lists {plan.AcceptedTargets.Count} ids",
            grants, false, plan);
    }

    private static UpgradeDecision Boosters(UpgradeFamily family, string type, UpgradePlan plan, IRandomSource random, bool materialCostsAvailable)
    {
        if (plan.Groups.Count == 0)
        {
            return new UpgradeDecision(ConsumableStatus.Rejected, ConsumableStrategy.Reject, family, type,
                ConsumableReasons.UnknownStructure, plan.Evidence, "no [booster info] group",
                Array.Empty<ItemGrant>(), false, plan);
        }

        // A declared material the ledger cannot debit would turn into free items, so the draw holds.
        if (plan.Cost.Count > 0 && !materialCostsAvailable)
        {
            var cost = string.Join('+', plan.Cost.Select(c => $"{c.ItemId}x{c.Count}"));
            return new UpgradeDecision(ConsumableStatus.PendingCost, ConsumableStrategy.ConsumeOnly, family, type,
                ConsumableReasons.PendingCost, plan.Evidence,
                $"needs {cost} before drawing {plan.TotalDraws} row(s); ledger has no material-debit port",
                Array.Empty<ItemGrant>(), false, plan);
        }

        var grants = Draw(plan.Groups, random);
        return new UpgradeDecision(ConsumableStatus.Applied, ConsumableStrategy.Grant, family, type,
            ConsumableReasons.Applied, plan.Evidence,
            $"{grants.Count} draw(s) from {plan.Groups.Count} block(s) ({string.Join(',', plan.Groups.Select(g => g.Category).Distinct())})",
            grants, false, plan);
    }

    private static UpgradeDecision Buff(UpgradeFamily family, string type, UpgradePlan plan)
    {
        
        // [stat change duration]; the server only has to keep the item accounting honest.
        var detail = string.Format(CultureInfo.InvariantCulture,
            "buff value {0}, {1:0.##} min, cooldown group {2} ({3:0.##} min); client applies the effect",
            plan.BuffValue, plan.BuffDurationMs / 60000.0, plan.BuffCooldownGroup, plan.BuffCooldownMs / 60000.0);
        if (plan.Cost.Count > 0)
        {
            // Atomic material debit alone does not establish the guild prerequisites and shared
            // buff cooldown contract. Keep this family held until those host effects are wired.
            return new UpgradeDecision(ConsumableStatus.PendingCost, ConsumableStrategy.ConsumeOnly, family, type,
                ConsumableReasons.PendingCost, plan.Evidence,
                "needs " + string.Join('+', plan.Cost.Select(c => $"{c.ItemId}x{c.Count}"))
                    + " before applying buff; host buff prerequisites and cooldown are not wired",
                Array.Empty<ItemGrant>(), false, plan);
        }
        return new UpgradeDecision(ConsumableStatus.Applied, ConsumableStrategy.ClientSide, family, type,
            ConsumableReasons.ClientSide, plan.Evidence, detail, Array.Empty<ItemGrant>(), false, plan);
    }

    private static UpgradeDecision CreatureExp(string type, UpgradePlan plan) =>
        // No exp amount exists in any of the 11 scripts and the PVF has no item→exp table
        // (creature/exptable.tbl is the level curve), so consuming would destroy the item for nothing.
        new(ConsumableStatus.Rejected, ConsumableStrategy.Reject, UpgradeFamily.CreatureExpItem, type,
            ConsumableReasons.UnknownStructure, plan.Evidence,
            "no exp amount in the script and no item-exp table in the PVF; nothing consumed",
            Array.Empty<ItemGrant>(), false, plan);

    private static UpgradeDecision Recipe(string type, UpgradePlan plan) =>
        // [action type] + [need material] + [use action packet] only: the product is neither in the script
        // nor in etc/itemdictionary/(r)recipelistmakeequip.etc, so the use only opens the crafting UI.
        new(ConsumableStatus.Rejected, ConsumableStrategy.Reject, UpgradeFamily.DungeonLifeRecipe, type,
            ConsumableReasons.RequiresTarget, plan.Evidence,
            plan.Cost.Count == 0
                ? "no product mapping in the script; the use only opens the crafting UI"
                : $"no product mapping in the script; cost {string.Join('+', plan.Cost.Select(c => $"{c.ItemId}x{c.Count}"))}",
            Array.Empty<ItemGrant>(), false, plan);

    private static List<ItemGrant> Draw(IReadOnlyList<BoosterGroup> groups, IRandomSource? random)
    {
        var grants = new List<ItemGrant>();
        foreach (var group in groups)
        {
            for (int i = 0; i < group.Slots; i++)
            {
                var grant = Roll(group.Branches, group.Target, random);
                if (grant is not null)
                {
                    grants.Add(grant);
                }
            }
        }
        return grants;
    }

    // ---------------------------------------------------------------- parsing

    public static UpgradePlan Parse(PvfScript script, UpgradeFamily family)
    {
        var reader = new StreamReader(script.Path);
        return family switch
        {
            UpgradeFamily.LimitCube => LimitedCube(script, reader),
            UpgradeFamily.ConditionCube or UpgradeFamily.CeraChangerCube => ConditionCube(script, reader, family),
            UpgradeFamily.UsualUpgradeBuff or UpgradeFamily.AmplifyUpgradeBuff => BuffPlan(script, reader, family),
            UpgradeFamily.DungeonLifeRecipe => RecipePlan(script, reader, family),
            UpgradeFamily.DungeonLifeBooster => BoosterPlan(script, reader, family, "[dungeon and life items]"),
            UpgradeFamily.CraftingBooster => BoosterPlan(script, reader, family, "[etc]"),
            UpgradeFamily.AeternaRecipe => AeternaPlan(script, reader),
            UpgradeFamily.CreatureExpItem => CreaturePlan(script, reader),
            _ => throw new ConsumableFormatException(
                $"type {script.TypeValue() ?? "(none)"} is not an upgrade family", script.Path, 1),
        };
    }

    private static UpgradePlan LimitedCube(PvfScript script, StreamReader reader)
    {
        var info = script.First("[upgrade limit cube info]")
                   ?? throw new ConsumableFormatException("missing [upgrade limit cube info]", script.Path, 1);

        var targets = reader.Pairs(info.Child("[A condition item]"), "[A condition item]");
        var extra = reader.Pairs(info.Child("[B condition item]"), "[B condition item]");
        var results = reader.Weighted(info.Child("[result item]"), "[result item]");
        if (results.Count == 0)
        {
            throw new ConsumableFormatException("[result item] has no weighted row", script.Path, info.Line);
        }

        var note = results.All(r => targets.Any(t => t.ItemId == r.ItemId))
            ? "re-roll: every result is also an accepted target"
            : "transmute: results differ from the accepted targets";
        return new UpgradePlan(UpgradeFamily.LimitCube, $"{script.Path}:{info.Line}", "A/B condition + [result item]",
            targets.Select(t => t.ItemId).ToArray(), extra, results, Array.Empty<CubeBranch>(),
            Array.Empty<BoosterGroup>(), Array.Empty<UpgradeCostLine>(), 0, 0, 0, -1, Array.Empty<string>(), note);
    }

    private static UpgradePlan ConditionCube(PvfScript script, StreamReader reader, UpgradeFamily family)
    {
        var vector = script.First("[condition vector info]")
                     ?? throw new ConsumableFormatException("missing [condition vector info]", script.Path, 1);

        var list = new List<CubeBranch>();
        foreach (var condition in vector.Children.Where(c => c.Tag == "[condition]"))
        {
            var inputs = reader.Pairs(condition.Child("[condition input item]"), "[condition input item]");
            var results = reader.Weighted(condition.Child("[condition result item]"), "[condition result item]");
            var bonuses = reader.Bonuses(condition.Child("[condition result bonus]"));
            var sealedResults = reader.Weighted(condition.Child("[condition seal result item]"), "[condition seal result item]");
            if (inputs.Count == 0 || results.Count == 0)
            {
                throw new ConsumableFormatException("[condition] without input/result rows", script.Path, condition.Line);
            }
            list.Add(new CubeBranch(inputs.Select(i => i.ItemId).ToArray(), results, bonuses, sealedResults, condition.Line));
        }
        if (list.Count == 0)
        {
            throw new ConsumableFormatException("[condition vector info] has no [condition] block", script.Path, vector.Line);
        }

        return new UpgradePlan(family, $"{script.Path}:{vector.Line}",
            $"{list.Count} [condition] branches" + (family == UpgradeFamily.CeraChangerCube ? " + cera changer window" : string.Empty),
            list.SelectMany(b => b.Inputs).Distinct().ToArray(), Array.Empty<UpgradeCostLine>(),
            Array.Empty<BoosterBranch>(), list, Array.Empty<BoosterGroup>(), Array.Empty<UpgradeCostLine>(),
            0, 0, 0, -1, Array.Empty<string>(),
            family == UpgradeFamily.CeraChangerCube
                ? "drives [use transformation gauge]; the state machine is client-side"
                : "one branch per accepted target set");
    }

    private static UpgradePlan BoosterPlan(PvfScript script, StreamReader reader, UpgradeFamily family, string blockTag)
    {
        var info = script.First("[booster info]")
                   ?? throw new ConsumableFormatException("missing [booster info]", script.Path, 1);

        var groups = new List<BoosterGroup>();
        foreach (var block in info.Children.Where(c => c.Tag == blockTag))
        {
            var numbers = Numbers(block);
            if (numbers.Count < 4 || (numbers.Count - 1) % 3 != 0)
            {
                throw new ConsumableFormatException($"malformed {blockTag} block", script.Path, block.Line);
            }
            var slots = numbers[0];
            if (slots is < 1 or > 1024)
            {
                throw new ConsumableFormatException($"{blockTag} draw count out of range", script.Path, block.Line);
            }
            var branches = new List<BoosterBranch>();
            for (int i = 1; i + 2 < numbers.Count; i += 3)
            {
                var itemId = numbers[i];
                var weight = numbers[i + 1];
                var count = numbers[i + 2];
                if (itemId is <= 0 or > uint.MaxValue || weight < 0 || count is <= 0 or > int.MaxValue)
                {
                    throw new ConsumableFormatException($"{blockTag} row out of range", script.Path, block.Line);
                }
                if (weight == 0)
                {
                    continue;
                }
                branches.Add(new BoosterBranch((uint)itemId, weight, (int)count, block.Line));
            }
            if (branches.Count == 0)
            {
                throw new ConsumableFormatException($"empty {blockTag} block", script.Path, block.Line);
            }
            groups.Add(new BoosterGroup(blockTag, GrantTarget.Stackable, (int)slots, branches, block.Line));
        }
        if (groups.Count == 0)
        {
            throw new ConsumableFormatException($"no {blockTag} block inside [booster info]", script.Path, info.Line);
        }

        var cost = family == UpgradeFamily.DungeonLifeBooster
            ? reader.Pairs(script.First("[need material]"), "[need material]")
            : reader.Pairs(script.First("[booster material]"), "[booster material]");

        return new UpgradePlan(family, $"{script.Path}:{info.Line}",
            $"{groups.Count} x {blockTag} (draws {string.Join('+', groups.Select(g => g.Slots))})",
            Array.Empty<uint>(), Array.Empty<UpgradeCostLine>(), Array.Empty<BoosterBranch>(),
            Array.Empty<CubeBranch>(), groups, cost, 0, 0, 0, -1, Array.Empty<string>(),
            family == UpgradeFamily.CraftingBooster
                ? "every [etc] block is drawn (guaranteed block + weighted block)"
                : "[dungeon and life items] blocks");
    }

    private static UpgradePlan AeternaPlan(PvfScript script, StreamReader reader)
    {
        var results = reader.Plain(script.First("[result info]"));
        var info = script.First("[booster info]")
                   ?? throw new ConsumableFormatException("missing [booster info]", script.Path, 1);
        var block = info.Child("[etc]")
                    ?? throw new ConsumableFormatException("missing [etc] block", script.Path, info.Line);

        var numbers = Numbers(block);
        if (numbers.Count < 4 || (numbers.Count - 1) % 3 != 0)
        {
            throw new ConsumableFormatException("malformed [etc] block", script.Path, block.Line);
        }
        var slots = numbers[0];
        var branches = new List<BoosterBranch>();
        for (int i = 1; i + 2 < numbers.Count; i += 3)
        {
            branches.Add(new BoosterBranch((uint)numbers[i], numbers[i + 1], (int)numbers[i + 2], block.Line));
        }
        if (branches.Count == 0)
        {
            throw new ConsumableFormatException("[etc] has no weighted row", script.Path, block.Line);
        }

        var group = new BoosterGroup("[etc]", GrantTarget.Stackable, (int)slots, branches, block.Line);
        var same = results.Count == branches.Count && results.All(id => branches.Any(b => b.ItemId == id));
        return new UpgradePlan(UpgradeFamily.AeternaRecipe, $"{script.Path}:{block.Line}",
            "[result info] + one [etc] block", results, Array.Empty<UpgradeCostLine>(),
            branches, Array.Empty<CubeBranch>(), new[] { group }, Array.Empty<UpgradeCostLine>(),
            0, 0, 0, -1, Array.Empty<string>(),
            same ? "[result info] equals the weighted rows" : "[result info] differs from the weighted rows");
    }

    private static UpgradePlan BuffPlan(PvfScript script, StreamReader reader, UpgradeFamily family)
    {
        var typeSection = script.First("[stackable type]");
        var typeNumbers = Numbers(typeSection);
        var value = typeNumbers.Count > 1 ? (int)typeNumbers[1] : 0;
        var duration = script.Int("[stat change duration]") ?? 0;
        var cooldown = script.Int("[cool time]") ?? 0;
        var group = script.Int("[cooltime group]") ?? -1;
        var conditions = script.Tokens("[action usable condition]").Select(PvfValue.Normalize)
            .Where(t => t.StartsWith('[')).ToArray();
        var cost = reader.Pairs(script.First("[need material]"), "[need material]");

        return new UpgradePlan(family, $"{script.Path}:{typeSection?.Line ?? 1}",
            $"[stat change duration] {duration}ms, [cooltime group] {group}",
            Array.Empty<uint>(), Array.Empty<UpgradeCostLine>(), Array.Empty<BoosterBranch>(),
            Array.Empty<CubeBranch>(), Array.Empty<BoosterGroup>(), cost,
            value, duration, cooldown, group, conditions,
            conditions.Contains("[guildmember]") ? "[action usable condition] [guildmember]" : string.Empty);
    }

    private static UpgradePlan RecipePlan(PvfScript script, StreamReader reader, UpgradeFamily family)
    {
        var action = script.First("[action type]");
        var isDungeonAndLife = action is not null
                               && action.Tokens().Select(PvfValue.Normalize).Any(t => t == "[dungeon and life]");
        if (!isDungeonAndLife)
        {
            throw new ConsumableFormatException("no [action type] [dungeon and life]", script.Path, action?.Line ?? 1);
        }
        var cost = reader.Pairs(script.First("[need material]"), "[need material]");
        var packet = script.Int("[use action packet]");
        return new UpgradePlan(family, $"{script.Path}:{action!.Line}",
            $"[action type] [dungeon and life], [use action packet] {packet}",
            Array.Empty<uint>(), Array.Empty<UpgradeCostLine>(), Array.Empty<BoosterBranch>(),
            Array.Empty<CubeBranch>(), Array.Empty<BoosterGroup>(), cost, 0, 0, 0, -1,
            Array.Empty<string>(),
            script.Has("[dungeon and life storable]") ? "storable in the dungeon-and-life storage" : string.Empty);
    }

    private static UpgradePlan CreaturePlan(PvfScript script, StreamReader reader)
    {
        var cost = reader.Pairs(script.First("[need material]"), "[need material]");
        var cooldown = script.Int("[cool time]") ?? 0;
        return new UpgradePlan(UpgradeFamily.CreatureExpItem, $"{script.Path}:1",
            $"[cool time] {cooldown}ms, no exp section",
            Array.Empty<uint>(), Array.Empty<UpgradeCostLine>(), Array.Empty<BoosterBranch>(),
            Array.Empty<CubeBranch>(), Array.Empty<BoosterGroup>(), cost, 0, 0, 0, -1,
            Array.Empty<string>(),
            script.Has("[open confirm window on use]") ? "client shows a confirm window on use" : string.Empty);
    }

    // ---------------------------------------------------------------- helpers

    private static ItemGrant? Roll(IReadOnlyList<BoosterBranch> branches, GrantTarget target, IRandomSource? random)
    {
        if (branches.Count == 0)
        {
            return null;
        }
        if (branches.Count == 1 || random is null)
        {
            return new ItemGrant(target, branches[0].ItemId, branches[0].Count, "[booster info]", branches[0].Line);
        }
        long total = branches.Sum(b => b.Weight);
        var roll = random.NextInt64(total);
        long cursor = 0;
        foreach (var branch in branches)
        {
            cursor += branch.Weight;
            if (roll < cursor)
            {
                return new ItemGrant(target, branch.ItemId, branch.Count, "[booster info]", branch.Line);
            }
        }
        return new ItemGrant(target, branches[^1].ItemId, branches[^1].Count, "[booster info]", branches[^1].Line);
    }

    private static List<long> Numbers(PvfSection? section)
    {
        var numbers = new List<long>();
        if (section is null)
        {
            return numbers;
        }
        foreach (var token in section.Tokens())
        {
            if (long.TryParse(PvfValue.Normalize(token), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            {
                numbers.Add(value);
            }
        }
        return numbers;
    }

    /// <summary>Reads the flat integer streams PVF uses for condition / cost / result lists.</summary>
    private sealed class StreamReader(string path)
    {
        /// <summary>item, count, item, count, ...</summary>
        public List<UpgradeCostLine> Pairs(PvfSection? section, string what)
        {
            var numbers = Numbers(section);
            var lines = new List<UpgradeCostLine>();
            if (numbers.Count == 0)
            {
                return lines;
            }
            if (numbers.Count % 2 != 0)
            {
                throw new ConsumableFormatException($"malformed {what} item/count list", path, section!.Line);
            }
            for (int i = 0; i < numbers.Count; i += 2)
            {
                if (numbers[i] is <= 0 or > uint.MaxValue || numbers[i + 1] is <= 0 or > int.MaxValue)
                {
                    throw new ConsumableFormatException($"{what} item/count out of range", path, section!.Line);
                }
                lines.Add(new UpgradeCostLine((uint)numbers[i], (int)numbers[i + 1], section!.Line));
            }
            return lines;
        }

        /// <summary>item, count, weight, ...</summary>
        public List<BoosterBranch> Weighted(PvfSection? section, string what)
        {
            var numbers = Numbers(section);
            var lines = new List<BoosterBranch>();
            if (numbers.Count == 0)
            {
                return lines;
            }
            if (numbers.Count % 3 != 0)
            {
                throw new ConsumableFormatException($"malformed {what} triple list", path, section!.Line);
            }
            for (int i = 0; i < numbers.Count; i += 3)
            {
                if (numbers[i] is <= 0 or > uint.MaxValue || numbers[i + 1] is <= 0 or > int.MaxValue || numbers[i + 2] < 0)
                {
                    throw new ConsumableFormatException($"{what} row out of range", path, section!.Line);
                }
                if (numbers[i + 2] == 0)
                {
                    continue;
                }
                lines.Add(new BoosterBranch((uint)numbers[i], numbers[i + 2], (int)numbers[i + 1], section!.Line));
            }
            return lines;
        }

        /// <summary>key item, item, count, ... — the [condition result bonus] shape.</summary>
        public List<CubeBonusLine> Bonuses(PvfSection? section)
        {
            var numbers = Numbers(section);
            var lines = new List<CubeBonusLine>();
            if (numbers.Count == 0)
            {
                return lines;
            }
            if (numbers.Count % 3 != 0)
            {
                throw new ConsumableFormatException("malformed [condition result bonus] triple list", path, section!.Line);
            }
            for (int i = 0; i < numbers.Count; i += 3)
            {
                if (numbers[i] is <= 0 or > uint.MaxValue || numbers[i + 1] is <= 0 or > uint.MaxValue
                    || numbers[i + 2] is <= 0 or > int.MaxValue)
                {
                    throw new ConsumableFormatException("[condition result bonus] out of range", path, section!.Line);
                }
                lines.Add(new CubeBonusLine((uint)numbers[i], (uint)numbers[i + 1], (int)numbers[i + 2], section!.Line));
            }
            return lines;
        }

        /// <summary>Bare item-id list ([result info]).</summary>
        public List<uint> Plain(PvfSection? section)
        {
            var ids = new List<uint>();
            foreach (var number in Numbers(section))
            {
                if (number is <= 0 or > uint.MaxValue)
                {
                    throw new ConsumableFormatException("item id out of range", path, section!.Line);
                }
                ids.Add((uint)number);
            }
            return ids;
        }
    }
}
