using System.Text.RegularExpressions;

namespace DNFOrigin.Consumable;

public sealed class ConsumableFormatException : Exception
{
    public ConsumableFormatException(string message, string path, int line)
        : base($"{message} ({path}:{line})")
    {
        Path = path;
        Line = line;
    }

    public string Path { get; }
    public int Line { get; }
}

/// <summary>
/// Parser for the <c>[booster info]</c> container. Every sub-tag is a grant bucket
/// ([etc], [cera], [avatar], [special avatar], [creature], [equipment], [dungeon and life items])
/// whose body is <c>&lt;slots&gt; (&lt;itemId&gt; &lt;weight&gt; &lt;count&gt; [extra...])*</c>.
/// </summary>
public static class BoosterInfoParser
{
    public static BoosterInfo Parse(PvfScript script)
    {
        var section = script.First("[booster info]")
            ?? throw new ConsumableFormatException("[booster info] missing", script.Path, 1);
        var groups = new List<BoosterGroup>();
        foreach (var child in section.Children)
        {
            var tokens = child.Tokens();
            if (tokens.Count < 4)
            {
                // A bucket with no rows is legal in the archive; it simply grants nothing.
                continue;
            }
            var slots = ToInt(tokens[0], script.Path, child.Line);
            if (slots < 0 || slots > 32)
            {
                throw new ConsumableFormatException($"implausible slot count {slots}", script.Path, child.Line);
            }
            var (width, branches) = ReadBranches(tokens, script.Path, child.Line);
            _ = width;
            var category = child.Tag.Trim('[', ']');
            // Some boxes repeat an identical block (luckybag_swordman carries the same [avatar]
            // list four times). Identical blocks are one grant phase, not four.
            if (groups.Any(g => g.Category == category && SameBranches(g.Branches, branches)))
            {
                continue;
            }
            groups.Add(new BoosterGroup(category, TargetOf(category), slots, branches, child.Line));
        }
        return new BoosterInfo(groups, section.Line);
    }

    /// <summary>
    /// Entry width is not declared in the file. [etc]/[cera]/[creature]/[equipment] rows are triples,
    /// [avatar]/[special avatar] rows carry two extra fields (5 wide). Width is chosen by divisibility
    /// plus value sanity, smallest first, so an avatar row can never be mis-read as a triple.
    /// </summary>
    private static (int Width, IReadOnlyList<BoosterBranch> Branches) ReadBranches(IReadOnlyList<string> tokens, string path, int line)
    {
        var rest = tokens.Skip(1).ToArray();
        ConsumableFormatException? last = null;
        foreach (var width in new[] { 3, 5 })
        {
            if (rest.Length % width != 0)
            {
                continue;
            }
            var branches = new List<BoosterBranch>();
            var ok = true;
            for (var i = 0; i < rest.Length; i += width)
            {
                if (!uint.TryParse(rest[i], out var item) || item == 0)
                {
                    ok = false;
                    break;
                }
                if (!long.TryParse(rest[i + 1], out var weight) || weight <= 0)
                {
                    ok = false;
                    break;
                }
                if (!int.TryParse(rest[i + 2], out var count) || count <= 0)
                {
                    ok = false;
                    break;
                }
                branches.Add(new BoosterBranch(item, weight, count, line));
            }
            if (ok && branches.Count > 0)
            {
                return (width, branches);
            }
            last ??= new ConsumableFormatException($"unparsable booster rows (width {width})", path, line);
        }
        throw last ?? new ConsumableFormatException("empty booster bucket", path, line);
    }

    private static bool SameBranches(IReadOnlyList<BoosterBranch> a, IReadOnlyList<BoosterBranch> b) =>
        a.Count == b.Count && a.Zip(b).All(p => p.First.ItemId == p.Second.ItemId && p.First.Count == p.Second.Count && p.First.Weight == p.Second.Weight);

    public static GrantTarget TargetOf(string category) => category switch
    {
        "etc" => GrantTarget.Stackable,
        "cera" => GrantTarget.Cera,
        "avatar" => GrantTarget.Avatar,
        "special avatar" => GrantTarget.SpecialAvatar,
        "creature" => GrantTarget.Creature,
        "equipment" => GrantTarget.Equipment,
        "dungeon and life items" => GrantTarget.DungeonAndLife,
        _ => GrantTarget.Unknown,
    };

    private static int ToInt(string token, string path, int line) =>
        int.TryParse(token, out var value) ? value : throw new ConsumableFormatException($"not an integer: {token}", path, line);

    /// <summary>Rolls every bucket: <c>slots</c> weighted picks per bucket, duplicates merged.</summary>
    public static IReadOnlyList<ItemGrant> Roll(BoosterInfo info, IRandomSource random, BoosterRollMode mode = BoosterRollMode.FirstPerCategory)
    {
        var grants = new List<ItemGrant>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in info.Groups)
        {
            if (mode == BoosterRollMode.FirstPerCategory && !seen.Add(group.Category))
            {
                continue;
            }
            for (var slot = 0; slot < group.Slots; slot++)
            {
                var branch = Pick(group, random);
                if (branch is null)
                {
                    continue;
                }
                var grant = new ItemGrant(group.Target, branch.ItemId, branch.Count, group.Category, branch.Line);
                var existing = grants.FindIndex(g => g.Target == grant.Target && g.ItemId == grant.ItemId);
                if (existing >= 0)
                {
                    grants[existing] = grants[existing].Merge(grant);
                }
                else
                {
                    grants.Add(grant);
                }
            }
        }
        return grants;
    }

    private static BoosterBranch? Pick(BoosterGroup group, IRandomSource random)
    {
        if (group.Branches.Count == 0)
        {
            return null;
        }
        if (group.Branches.Count == 1)
        {
            return group.Branches[0];
        }
        var total = group.TotalWeight;
        var roll = random.NextInt64(total);
        long cursor = 0;
        foreach (var branch in group.Branches)
        {
            cursor += branch.Weight;
            if (roll < cursor)
            {
                return branch;
            }
        }
        return group.Branches[^1];
    }
}

/// <summary>Parser for <c>[booster selection]</c>: categories of candidates, no server-side pick yet.</summary>
public static class SelectionParser
{
    private static readonly Regex Label = new(@"<13::(?<key>[^>]+)>", RegexOptions.Compiled);

    public static SelectionPlan Parse(PvfScript script)
    {
        var numSection = script.First("[booster category num]")
            ?? throw new ConsumableFormatException("[booster category num] missing", script.Path, 1);
        var numTokens = numSection.Tokens();
        var slots = numTokens.Count > 0 && int.TryParse(numTokens[0], out var s) ? s : 1;
        var declared = numTokens.Count > 1 && int.TryParse(numTokens[1], out var d) ? d : 0;

        var selectionSection = script.First("[booster selection num]");
        var declaredSlots = selectionSection?.Tokens().Where(t => int.TryParse(t, out _)).Select(int.Parse).FirstOrDefault() ?? slots;

        var categories = new List<SelectionCategory>();
        foreach (var section in script.Top.Where(x => x.Tag == "[booster select category]"))
        {
            var tokens = section.Tokens();
            var index = tokens.Count > 0 && int.TryParse(tokens[0], out var i) ? i : categories.Count;
            var bucketSection = section.Children.FirstOrDefault()
                ?? throw new ConsumableFormatException("selection category without bucket", script.Path, section.Line);
            var bucket = bucketSection.Tag.Trim('[', ']');
            categories.Add(new SelectionCategory(index, bucket, BoosterInfoParser.TargetOf(bucket), ReadPairs(bucketSection, script.Path), section.Line));
        }

        var labels = new List<string>();
        foreach (var line in script.First("[booster category name]")?.Body ?? Array.Empty<PvfLine>())
        {
            foreach (Match match in Label.Matches(line.Text))
            {
                labels.Add(match.Groups["key"].Value);
            }
        }

        return new SelectionPlan(declaredSlots, declared, categories, labels, numSection.Line);
    }

    private static List<SelectionCandidate> ReadPairs(PvfSection section, string path)
    {
        var tokens = section.Tokens();
        if (tokens.Count % 2 != 0)
        {
            throw new ConsumableFormatException("unpaired selection candidate", path, section.Line);
        }
        var list = new List<SelectionCandidate>();
        for (var i = 0; i < tokens.Count; i += 2)
        {
            if (!uint.TryParse(tokens[i], out var item) || item == 0 || !int.TryParse(tokens[i + 1], out var count) || count <= 0)
            {
                throw new ConsumableFormatException("invalid selection candidate", path, section.Line);
            }
            list.Add(new SelectionCandidate(item, count, section.Line));
        }
        return list;
    }
}

/// <summary>Parser for <c>[package data]</c> (id/count pairs, all granted at once).</summary>
public static class PackageParser
{
    public static IReadOnlyList<ItemGrant> Parse(PvfScript script)
    {
        var section = script.First("[package data]")
            ?? throw new ConsumableFormatException("[package data] missing", script.Path, 1);
        var tokens = section.Tokens();
        if (tokens.Count == 0 || tokens.Count % 2 != 0)
        {
            throw new ConsumableFormatException("unpaired package item/count", script.Path, section.Line);
        }
        var grants = new List<ItemGrant>();
        for (var i = 0; i < tokens.Count; i += 2)
        {
            if (!uint.TryParse(tokens[i], out var item) || item == 0 || item == uint.MaxValue)
            {
                throw new ConsumableFormatException("invalid package item", script.Path, section.Line);
            }
            if (!int.TryParse(tokens[i + 1], out var count) || count <= 0)
            {
                throw new ConsumableFormatException("invalid package count", script.Path, section.Line);
            }
            var grant = new ItemGrant(GrantTarget.Stackable, item, count, "[package data]", section.Line);
            var existing = grants.FindIndex(g => g.ItemId == item);
            if (existing >= 0)
            {
                grants[existing] = grants[existing].Merge(grant);
            }
            else
            {
                grants.Add(grant);
            }
        }
        return grants;
    }
}

/// <summary>Parser for <c>[grouped random box info]</c> → <c>[s group]</c> rows of (id, weight, count, flag).</summary>
public static class GroupedBoxParser
{
    public static BoosterInfo Parse(PvfScript script)
    {
        var info = script.First("[grouped random box info]")
            ?? throw new ConsumableFormatException("[grouped random box info] missing", script.Path, 1);
        var group = info.Children.FirstOrDefault(c => c.Tag == "[group]") ?? info;
        var rows = group.Children.FirstOrDefault()
            ?? throw new ConsumableFormatException("grouped box without a subgroup", script.Path, info.Line);
        var tokens = rows.Tokens();
        if (tokens.Count < 5)
        {
            throw new ConsumableFormatException("empty grouped box", script.Path, rows.Line);
        }
        var slots = int.TryParse(tokens[0], out var s) && s > 0 ? s : 1;
        var rest = tokens.Skip(1).ToArray();
        var branches = new List<BoosterBranch>();
        var width = rest.Length % 4 == 0 ? 4 : rest.Length % 3 == 0 ? 3 : -1;
        if (width < 0)
        {
            throw new ConsumableFormatException("grouped box row width", script.Path, rows.Line);
        }
        for (var i = 0; i < rest.Length; i += width)
        {
            if (!uint.TryParse(rest[i], out var item) || item == 0
                || !long.TryParse(rest[i + 1], out var weight) || weight <= 0
                || !int.TryParse(rest[i + 2], out var count) || count <= 0)
            {
                throw new ConsumableFormatException("invalid grouped box row", script.Path, rows.Line);
            }
            branches.Add(new BoosterBranch(item, weight, count, rows.Line));
        }
        var target = BoosterInfoParser.TargetOf(rows.Tag.Trim('[', ']').Replace(" group", string.Empty));
        return new BoosterInfo(new[] { new BoosterGroup(rows.Tag, target == GrantTarget.Unknown ? GrantTarget.Stackable : target, slots, branches, rows.Line) }, info.Line);
    }
}

/// <summary>Parser for <c>[stackable legacy]</c> → <c>[int data]</c> triples (id, weight, count).</summary>
public static class LegacyBoxParser
{
    public static BoosterInfo Parse(PvfScript script)
    {
        var section = script.First("[int data]")
            ?? throw new ConsumableFormatException("[int data] missing", script.Path, 1);
        var tokens = section.Tokens();
        if (tokens.Count == 0 || tokens.Count % 3 != 0)
        {
            throw new ConsumableFormatException("legacy box rows are not triples", script.Path, section.Line);
        }
        var branches = new List<BoosterBranch>();
        for (var i = 0; i < tokens.Count; i += 3)
        {
            if (!uint.TryParse(tokens[i], out var item) || item == 0
                || !long.TryParse(tokens[i + 1], out var weight) || weight <= 0
                || !int.TryParse(tokens[i + 2], out var count) || count <= 0)
            {
                throw new ConsumableFormatException("invalid legacy row", script.Path, section.Line);
            }
            branches.Add(new BoosterBranch(item, weight, count, section.Line));
        }
        return new BoosterInfo(new[] { new BoosterGroup("[int data]", GrantTarget.Stackable, 1, branches, section.Line) }, section.Line);
    }
}

/// <summary>Parser for the amplification ticket tag: <c>[equipment amplify reinforcement ticket] 10 100 `fixed` -1</c>.</summary>
public static class AmplifyTicketParser
{
    public static AmplifyTicketPlan Parse(PvfScript script)
    {
        var section = script.First("[equipment amplify reinforcement ticket]")
            ?? throw new ConsumableFormatException("[equipment amplify reinforcement ticket] missing", script.Path, 1);
        var tokens = section.Tokens();
        if (tokens.Count < 3)
        {
            throw new ConsumableFormatException("short amplify ticket", script.Path, section.Line);
        }
        return new AmplifyTicketPlan(
            int.TryParse(tokens[0], out var level) ? level : 0,
            int.TryParse(tokens[1], out var rate) ? rate : 0,
            tokens[2].Trim('`'),
            tokens.Count > 3 && int.TryParse(tokens[3], out var trailing) ? trailing : 0,
            section.Line);
    }
}
