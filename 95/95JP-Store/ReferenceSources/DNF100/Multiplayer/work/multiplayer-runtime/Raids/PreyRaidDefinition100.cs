using System.Collections.Immutable;

namespace Dnf100.Multiplayer.Raids;

internal sealed record PreyRaidDungeon100(int Id, string? Kind, RaidDungeonState InitialState, int SquadLimit, int LandingWeight);
internal sealed record PreyRaidPhase100(int Seconds, int FlightSeconds, int FirstStop, int LastStop, ImmutableArray<PreyRaidDungeon100> Dungeons,
    ImmutableDictionary<int, int> FixedStops, ImmutableArray<int> ProgressDungeons, bool RequiresIsysDefeated)
{
    internal bool PermitsLanding(int stop, PreyRaidDungeon100 dungeon, bool right) =>
        stop >= FirstStop && stop <= LastStop && (FixedStops.IsEmpty || FixedStops.GetValueOrDefault(stop) == dungeon.Id) &&
        right == (dungeon.Kind is "slenikon defence" or "boss");

    // The battle owner supplies committed dungeon clears and the boss's authoritative HP.
    internal bool AllowsCompletion(IReadOnlySet<int> committedClears, int? isysHp) =>
        ProgressDungeons.All(committedClears.Contains) && (!RequiresIsysDefeated || isysHp == 0);
}

internal sealed record PreyRaidDefinition100(RaidWaitingRoom Camp, RaidCost Fee, RaidCost Retry,
    int StartMinimum, int Capacity, int StartDelaySeconds, int TotalSeconds, ImmutableArray<PreyRaidPhase100> Phases)
{
    internal const string Script = "etc/raid/prey/prey.etc";

    // The 95 server separates ordinary phases from guide phases and nested display actions.
    // Read the CN100 resource directly, including the ordinary phase's own spawn and landing rules.
    internal static PreyRaidDefinition100 Read(IReadOnlyList<RaidResourceToken> tokens)
    {
        var fields = RaidScriptParser.Fields(tokens, RaidResourceTokens.Resolver(tokens),
            (code, index, detail) => throw new InvalidDataException($"Invalid Prey resource {code} at {index} ({detail})"));
        var header = new List<RaidField>();
        var phases = new List<RaidField[]>();
        for (int i = 0; i < fields.Length; i++)
        {
            var field = fields[i];
            switch (field.Tag)
            {
                case "[slenikon]":
                case "[isys debuff]":
                case "[single raid phase]":
                    ReadBlock(fields, ref i);
                    break;
                case "[phase]":
                    phases.Add(ReadBlock(fields, ref i));
                    break;
                default:
                    header.Add(field);
                    break;
            }
        }

        int minimum = Numbers(header, "[raid start minimum member]", 1)[0];
        int capacity = Numbers(header, "[raid member max]", 1)[0];
        int[] camp = Numbers(header, "[waiting room]", 2);
        int[] fee = Numbers(header, "[entry cost]", 2);
        int[] retry = Numbers(header, "[retry item]", 2);
        int[] seconds = Numbers(header, "[phase time over]", 2);
        if (phases.Count != Numbers(header, "[phase max]", 1)[0] || phases.Count != 2 ||
            minimum > capacity || capacity % 4 != 0)
            throw new InvalidDataException("Invalid CN100 Prey team phase or member count");

        var final = ReadPhase(phases[1], seconds[1], capacity / 4, true);
        var first = ReadPhase(phases[0], seconds[0], capacity / 4, false, final.FirstStop - 1);
        return new(new(camp[0], camp[1]), new(fee[0], fee[1]), new(retry[0], retry[1]), minimum, capacity,
            Numbers(header, "[start delay time]", 1)[0], Numbers(header, "[phase total time over]", 1)[0],
            [first, final]);
    }

    private static PreyRaidPhase100 ReadPhase(RaidField[] fields, int seconds, int maxSquads, bool final, int lastStop = 0)
    {
        var dungeons = ImmutableArray.CreateBuilder<PreyRaidDungeon100>();
        for (int i = 0; i < fields.Length; i++)
        {
            if (fields[i].Tag != "[dungeon info]") continue;
            var block = ReadBlock(fields, ref i);
            int id = Numbers(block, "[index]", 1)[0];
            int limit = Numbers(block, "[party max]", 1)[0];
            string? kind = block.Where(field => field.Tag == "[type]").ToArray() switch
            {
                [] => null,
                [{ Values: [{ Type: 6, Text: "slenikon defence" or "garden" or "magic tower" or "sanctuary" or "big garden" or "boss" } value] }] => value.Text,
                _ => throw new InvalidDataException($"Unknown CN100 Prey dungeon type for {id}")
            };
            var state = block.Where(field => field.Tag == "[init state]").ToArray() switch
            {
                [{ Values: [{ Type: 6, Text: "open" }] }] => RaidDungeonState.Open,
                [{ Values: [{ Type: 6, Text: "close" }] }] => RaidDungeonState.Close,
                _ => throw new InvalidDataException($"Unknown CN100 Prey dungeon state for {id}")
            };
            if (limit > maxSquads || dungeons.Any(row => row.Id == id))
                throw new InvalidDataException($"Invalid CN100 Prey squad count or repeated dungeon {id}");
            int weight=kind=="slenikon defence"?Numbers(block,"[rate]",1)[0]:0;
            dungeons.Add(new(id, kind, state, limit, weight));
        }

        int firstStop = Numbers(fields, "[slenikon to area]", 1)[0];
        var stops = ImmutableDictionary.CreateBuilder<int, int>();
        foreach (var field in fields.Where(field => field.Tag.StartsWith("[area_", StringComparison.Ordinal)))
        {
            if (!int.TryParse(field.Tag.AsSpan(6, field.Tag.Length - 7), out int station) || station is < 1 or > 20 ||
                field.Values is not [{ Type: 0, Number: var dungeon }] || !dungeons.Any(row => row.Id == dungeon) ||
                !stops.TryAdd(300 + station, dungeon))
                throw new InvalidDataException("Invalid CN100 Prey fixed landing station");
        }

        if (final ? !stops.Keys.Order().SequenceEqual(Enumerable.Range(firstStop, 4)) || dungeons.Count != stops.Count ||
                dungeons.Count(row => row.Kind == "boss") != 1 || stops.Values.Distinct().Count() != dungeons.Count
            : firstStop > lastStop || stops.Count != 0 || dungeons.Count == 0 || dungeons.Any(row => row.Kind is null or "boss" or "big garden") ||
                !dungeons.Any(row => row.Kind == "slenikon defence"))
            throw new InvalidDataException("The CN100 Prey phase does not provide the expected landing rules");
        var resolved = dungeons.ToImmutable();
        int flightSeconds=Numbers(fields,"[slenikon speed]",1)[0];
        return new(seconds, flightSeconds, firstStop, final ? stops.Keys.Max() : lastStop, resolved, stops.ToImmutable(), ReadProgress(fields, resolved, final), final);
    }

    private static ImmutableArray<int> ReadProgress(RaidField[] fields, ImmutableArray<PreyRaidDungeon100> dungeons, bool final)
    {
        var completion = new Dictionary<int, ImmutableArray<int>>();
        bool hpClear = false;
        var bossZero = new List<int>();
        for (int i = 0; i < fields.Length; i++)
        {
            if (fields[i].Tag != "[trigger]") continue;
            var trigger = ReadBlock(fields, ref i);
            if (++i >= fields.Length || fields[i].Tag != "[behavior]")
                throw new InvalidDataException("CN100 Prey trigger has no behavior");
            var effects = ReadBlock(fields, ref i);
            if (final && trigger is [{ Tag: "[on clear dungeon]", Values: [{ Type: 0, Number: var confirmed }] }] &&
                HasAssignment(effects, "[set]", "[isys hp]", 0))
                bossZero.Add(confirmed);
            if (!effects.Any(field => field is { Tag: "[clear phase]", Values.IsEmpty: true })) continue;
            if (final)
            {
                if (hpClear || trigger is not [{ Tag: "[if]", Values.IsEmpty: true }, { Tag: "[isys hp]", Values: [{ Type: 0, Number: 0 }] }])
                    throw new InvalidDataException("Unknown CN100 Prey final clear rule");
                hpClear = true;
                continue;
            }
            if (trigger is not [{ Tag: "[on change dungeon state]", Values: [{ Type: 0, Number: var changed }] }, ..] ||
                !HasAssignment(effects, "[set]", "[1phase success]", 1))
                throw new InvalidDataException("Unknown CN100 Prey first phase clear rule");

            var required = trigger.Skip(1).Select(field => field is
                { Tag: "[check dungeon state]", Values: [{ Type: 0, Number: var id }, { Type: 6, Text: "clear" }] } ? id :
                throw new InvalidDataException("Invalid CN100 Prey clear prerequisite")).Order().ToImmutableArray();
            if (!completion.TryAdd(changed, required)) throw new InvalidDataException("Duplicate CN100 Prey clear trigger");
        }

        if (final)
        {
            int boss = dungeons.Single(row => row.Kind == "boss").Id;
            if (hpClear && bossZero is [var dungeon] && dungeon == boss) return [boss];
        }
        else
        {
            var sanctuaries = dungeons.Where(row => row.Kind == "sanctuary").Select(row => row.Id).Order().ToImmutableArray();
            if (!sanctuaries.IsEmpty && completion.Keys.Order().SequenceEqual(sanctuaries) &&
                completion.Values.All(required => required.SequenceEqual(sanctuaries))) return sanctuaries;
        }
        throw new InvalidDataException("The CN100 Prey completion rules disagree with their dungeon definitions");

        static bool HasAssignment(RaidField[] effects, string operation, string key, int value) =>
            effects.Zip(effects.Skip(1)).Any(pair => pair.First.Tag == operation && pair.Second.Tag == key &&
                pair.Second.Values is [{ Type: 0, Number: var number }] && number == value);
    }

    private static int[] Numbers(IEnumerable<RaidField> fields, string tag, int count)
    {
        var rows = fields.Where(field => field.Tag == tag).ToArray();
        if (rows is not [var row] || row.Values.Length != count || row.Values.Any(value => value.Type != 0 || value.Number <= 0))
            throw new InvalidDataException($"Invalid CN100 Prey field {tag}");
        return row.Values.Select(value => value.Number).ToArray();
    }

    private static RaidField[] ReadBlock(IReadOnlyList<RaidField> fields, ref int index)
    {
        int start = index;
        string tag = fields[start].Tag;
        string closing = "[/" + tag[1..];
        for (int depth = 1; ++index < fields.Count;)
        {
            if (fields[index].Tag == tag) depth++;
            if (fields[index].Tag == closing && --depth == 0)
                return fields.Skip(start + 1).Take(index - start - 1).ToArray();
        }
        throw new InvalidDataException($"Unclosed CN100 Prey field {tag}");
    }
}
