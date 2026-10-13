using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Resource-backed town38 routes and its town39 connection, without inferred collision.</summary>
public sealed class LocalTownRoutes : ILocalTownRoutes
{
    private const int MaximumBytes = 1024 * 1024;
    private const ushort LocalTown = 38;
    private const ushort HendonTown = 39;
    private readonly PvfResourceProvider? _resources;
    private readonly object _gate = new();
    private Snapshot? _snapshot;
    private readonly record struct AreaKey(ushort Town, ushort Area);
    private sealed record Area(string MapPath, byte MinimumLevel, bool Room, LocalTownPoint? Gate,
        int? DungeonGate, ushort? RequiredQuest);
    private sealed record MapRoute(int Town, int Area, ushort? RequiredQuest);
    private sealed record Snapshot(ImmutableDictionary<AreaKey, Area> Areas,
        ImmutableDictionary<(AreaKey From, AreaKey To), ushort?> Edges,
        LocalTownPoint Exit, ImmutableArray<ResourceProbe> Probes);

    public LocalTownRoutes(PvfResourceProvider resources) => _resources = resources ?? throw new ArgumentNullException(nameof(resources));
    private LocalTownRoutes(Snapshot snapshot) => _snapshot = snapshot;

    public int Prepare() => Current().Areas.Count;
    public ImmutableArray<ResourceProbe> ResourceProbes => Current().Probes;
    public LocalTownPoint RoomEntryPoint => Current().Areas[new(LocalTown, 1)].Gate!;
    public LocalTownPoint? RoomEntry(ushort town, byte level) => town == LocalTown
        && AllowsPosition(LocalTown, 1, level, RoomEntryPoint.X, RoomEntryPoint.Y) ? RoomEntryPoint : null;
    public int? DungeonGate(ushort town, ushort area) => town == LocalTown && area == 2
        && Current().Areas.TryGetValue(new(town, area), out var value) ? value.DungeonGate : null;

    public bool IsRoom(ushort town, ushort area) =>
        Current().Areas.TryGetValue(new(town, area), out var value) && value.Room;

    // Level-only callers cannot establish a required quest's completed state.
    public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y) =>
        Position(Current(), town, area, level, x, y, null);
    public bool AllowsPosition(LocalCharacter character, LocalTownPoint point) =>
        Position(Current(), point.Town, point.Area, character.Level, point.X, point.Y, character);

    public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level) =>
        Transition(Current(), from, to, level, null);
    public bool AllowsTransition(LocalCharacter character, LocalTownPoint from, LocalTownPoint to) =>
        Transition(Current(), from, to, character.Level, character);

    private static bool Position(Snapshot snapshot, ushort town, ushort area, byte level,
        ushort x, ushort y, LocalCharacter? character) => x <= short.MaxValue && y <= short.MaxValue
        && snapshot.Areas.TryGetValue(new(town, area), out var value) && level >= value.MinimumLevel
        && QuestCleared(value.RequiredQuest, character);
    private static bool Transition(Snapshot snapshot, LocalTownPoint from, LocalTownPoint to,
        byte level, LocalCharacter? character) => from.Direction <= 7 && to.Direction <= 7
        && Position(snapshot, from.Town, from.Area, level, from.X, from.Y, character)
        && Position(snapshot, to.Town, to.Area, level, to.X, to.Y, character)
        && snapshot.Edges.TryGetValue((new(from.Town, from.Area), new(to.Town, to.Area)), out var quest)
        && QuestCleared(quest, character);
    private static bool QuestCleared(ushort? requiredQuest, LocalCharacter? character) =>
        requiredQuest is not { } quest || character is not null
        && character.Gameplay.Quests.Cleared.GetValueOrDefault(quest) != 0;

    public LocalTownPoint? RoomExit(ushort town, ushort area, byte level)
    {
        var snapshot = Current();
        return town == LocalTown && area == 1 && Position(snapshot, town, area, level, 0, 0, null)
            && AllowsPosition(snapshot.Exit.Town, snapshot.Exit.Area, level, snapshot.Exit.X, snapshot.Exit.Y)
            ? snapshot.Exit : null;
    }

    private Snapshot Current()
    {
        lock (_gate)
        {
            if (_snapshot is not null) return _snapshot;
            var resources = _resources!;
            var index = resources.ReadIndex("town", MaximumBytes);
            if (!index.Entries.TryGetValue(LocalTown, out var path))
                throw new InvalidDataException("PVF has no local town38 definition");
            path = ResourcePath(path, "town", ".twn");
            string definition = resources.ReadText(path, MaximumBytes);
            var areas = ReadAreas(definition, LocalTown);
            string outdoor = resources.ReadText(areas[new(LocalTown, 0)].MapPath, MaximumBytes);
            string room = resources.ReadText(areas[new(LocalTown, 1)].MapPath, MaximumBytes);
            string? entrance = areas.TryGetValue(new(LocalTown, 2), out var gateArea)
                ? resources.ReadText(gateArea.MapPath, MaximumBytes) : null;
            var probes = ImmutableArray.Create(resources.Probe(index.SourcePath), resources.Probe(path),
                resources.Probe(areas[new(LocalTown, 0)].MapPath), resources.Probe(areas[new(LocalTown, 1)].MapPath));
            if (gateArea is not null) probes = probes.Add(resources.Probe(gateArea.MapPath));
            string? bridge = null, hendon = null;
            if (areas.TryGetValue(new(LocalTown, 3), out var bridgeArea))
            {
                if (!index.Entries.TryGetValue(HendonTown, out var hendonPath))
                    throw new InvalidDataException("PVF local bridge has no town39 definition");
                hendonPath = ResourcePath(hendonPath, "town", ".twn");
                areas = areas.AddRange(ReadAreas(resources.ReadText(hendonPath, MaximumBytes), HendonTown));
                bridge = resources.ReadText(bridgeArea.MapPath, MaximumBytes);
                hendon = resources.ReadText(areas[new(HendonTown, 0)].MapPath, MaximumBytes);
                probes = probes.Add(resources.Probe(bridgeArea.MapPath)).Add(resources.Probe(hendonPath))
                    .Add(resources.Probe(areas[new(HendonTown, 0)].MapPath));
            }
            var parsed = ReadSnapshot(areas, outdoor, room, entrance, bridge, hendon);
            _snapshot = parsed with { Probes = probes };
            return _snapshot;
        }
    }

    /// <summary>Focused parser entry for synthetic texts; production must use the PVF-backed constructor.</summary>
    public static LocalTownRoutes Parse(string townDefinition, string outdoorMap, string roomMap, string? entranceMap = null,
        string? bridgeMap = null, string? hendonTownDefinition = null, string? hendonMap = null)
    {
        var areas = ReadAreas(townDefinition, LocalTown);
        if (areas.ContainsKey(new(LocalTown, 3)))
        {
            if (hendonTownDefinition is null) throw new InvalidDataException("Local bridge requires the town39 definition");
            areas = areas.AddRange(ReadAreas(hendonTownDefinition, HendonTown));
        }
        else if (bridgeMap is not null || hendonTownDefinition is not null || hendonMap is not null)
            throw new InvalidDataException("Connection resources have no local bridge area");
        return new(ReadSnapshot(areas, outdoorMap, roomMap, entranceMap, bridgeMap, hendonMap));
    }

    private static ImmutableDictionary<AreaKey, Area> ReadAreas(string text, ushort town)
    {
        Bounded(text);
        var areas = ImmutableDictionary.CreateBuilder<AreaKey, Area>();
        foreach (Match block in Matches(text, @"^\[area\]\s*(.*?)^\[/area\]"))
        {
            var header = Match(block.Groups[1].Value, @"^\s*(\d+)\s+`([^`]+\.map)`");
            if (!header.Success) throw new InvalidDataException("Invalid town area header");
            int id = Number(header.Groups[1].Value);
            if (town == LocalTown ? id is not (0 or 1 or 2 or 3) : id != 0) continue;
            string body = block.Groups[1].Value;
            if (Match(body, @"\[(?:need quest or|except quest)\]").Success)
                throw new InvalidDataException("Local town area has unsupported alternative quest permissions");
            ushort? requiredQuest = QuestCondition(body, "need quest");
            var minimum = Match(body, @"^\[need level\]\s*(\d+)(?=\s|$)");
            if (!minimum.Success || Number(minimum.Groups[1].Value) is < 1 or > byte.MaxValue)
                throw new InvalidDataException("Local town area lacks a valid minimum level");
            string map = ResourcePath(header.Groups[2].Value, "map", ".map", addPrefix: true);
            var home = Match(body, @"`\[gate\]`\s+(\d+)\s+(\d+)(?=\s|$)");
            bool room = town == LocalTown && id == 1;
            if (room != home.Success || room && !map.Contains("seria_room", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Local town room/gate definition is not confirmed");
            LocalTownPoint? gate = null;
            var dungeon = Match(body, @"`\[dungeon gate\]`\s+(\d+)(?=\s|$)");
            if (town == LocalTown && id == 2 && (!dungeon.Success || Number(dungeon.Groups[1].Value) != 2))
                throw new InvalidDataException("Local entrance must reference the Gran worldmap gate2");
            if (home.Success)
                gate = new(town, (ushort)id, Coordinate(home.Groups[1].Value), Coordinate(home.Groups[2].Value), 5);
            // Only the already-supported Gran gate is exposed to the dungeon owner.
            int? dungeonGate = town == LocalTown && id == 2 ? 2 : null;
            if (!areas.TryAdd(new(town, (ushort)id), new(map, (byte)Number(minimum.Groups[1].Value), room, gate,
                    dungeonGate, requiredQuest)))
                throw new InvalidDataException("Duplicate local town area");
        }
        if (!areas.ContainsKey(new(town, 0)) || town == LocalTown && !areas.ContainsKey(new(town, 1)))
            throw new InvalidDataException("PVF lacks a required local town area");
        return areas.ToImmutable();
    }

    private static Snapshot ReadSnapshot(ImmutableDictionary<AreaKey, Area> areas, string outdoor, string room,
        string? entrance, string? bridge, string? hendon)
    {
        Bounded(outdoor); Bounded(room);
        var outdoorRoutes = ReadMapRoutes(outdoor);
        if (!outdoorRoutes.Any(row => row.Town == LocalTown && row.Area == 1 && row.RequiredQuest is null))
            throw new InvalidDataException("PVF has no unqualified town38 outdoor-to-room edge");

        string roomRoutes = Block(room, "town movable area");
        if (!Match(roomRoutes, @"\A(?:\s+-?\d+)*\s*\z").Success && !Match(roomRoutes, @"\A-?\d+(?:\s+-?\d+)*\s*\z").Success)
            throw new InvalidDataException("Room route contains unsupported conditions or invalid token boundaries");
        var numbers = Matches(roomRoutes, @"-?\d+").Select(x => Number(x.Value)).ToArray();
        int at = 0;
        LocalTownPoint? exit = null;
        while (at < numbers.Length)
        {
            if (numbers.Length - at < 6 || numbers.Skip(at).Take(4).Any(x => x < 0))
                throw new InvalidDataException("Truncated or invalid room route rectangle");
            at += 4;
            bool terminated = false;
            while (at < numbers.Length)
            {
                if (numbers.Length - at >= 2 && numbers[at] == -1 && numbers[at + 1] == -1)
                { at += 2; terminated = true; break; }
                if (numbers.Length - at < 6) throw new InvalidDataException("Truncated room route destination");
                int town = numbers[at], area = numbers[at + 1], x = numbers[at + 2], y = numbers[at + 3];
                bool ordinary = numbers[at + 4] == 0 && numbers[at + 5] == 0;
                at += 6;
                if (town == LocalTown && area == 0 && ordinary)
                {
                    var point = new LocalTownPoint(LocalTown, 0, Coordinate(x), Coordinate(y), 5);
                    if (exit is not null && exit != point) throw new InvalidDataException("Ambiguous local room exit");
                    exit = point;
                }
            }
            if (!terminated) throw new InvalidDataException("Room route lacks its -1/-1 terminator");
        }
        if (exit is null) throw new InvalidDataException("PVF has no ordinary town38 room-to-outdoor exit");
        var edges = ImmutableDictionary.CreateBuilder<(AreaKey From, AreaKey To), ushort?>();
        var outsideKey = new AreaKey(LocalTown, 0);
        var roomKey = new AreaKey(LocalTown, 1);
        edges.Add((outsideKey, roomKey), null);
        edges.Add((roomKey, outsideKey), null);
        if (areas.ContainsKey(new(LocalTown, 2)))
        {
            bool entranceEdge = outdoorRoutes.Any(row => row.Town == LocalTown && row.Area == 2 && row.RequiredQuest is null);
            if (entrance is null || !entranceEdge) throw new InvalidDataException("Gran entrance lacks its outdoor route or map");
            var routes = ReadMapRoutes(entrance);
            bool selector = routes.Any(row => row.Town == -1 && row.Area == -1 && row.RequiredQuest is null);
            bool back = routes.Any(row => row.Town == LocalTown && row.Area == 0 && row.RequiredQuest is null);
            if (!selector || !back) throw new InvalidDataException("Gran entrance lacks selector or outdoor return");
            var entranceKey = new AreaKey(LocalTown, 2);
            edges.Add((outsideKey, entranceKey), null);
            edges.Add((entranceKey, outsideKey), null);
        }
        if (areas.ContainsKey(new(LocalTown, 3)))
        {
            if (bridge is null || hendon is null || !areas.ContainsKey(new(HendonTown, 0)))
                throw new InvalidDataException("Local bridge requires both connection maps and town39 area0");
            var bridgeRoutes = ReadMapRoutes(bridge);
            var hendonRoutes = ReadMapRoutes(hendon);
            var bridgeKey = new AreaKey(LocalTown, 3);
            var hendonKey = new AreaKey(HendonTown, 0);
            edges.Add((outsideKey, bridgeKey), RouteQuest(outdoorRoutes, bridgeKey));
            edges.Add((bridgeKey, outsideKey), RouteQuest(bridgeRoutes, outsideKey));
            edges.Add((bridgeKey, hendonKey), RouteQuest(bridgeRoutes, hendonKey));
            edges.Add((hendonKey, bridgeKey), RouteQuest(hendonRoutes, bridgeKey));
        }
        return new(areas, edges.ToImmutable(), exit, []);
    }

    private static ImmutableArray<MapRoute> ReadMapRoutes(string map)
    {
        Bounded(map);
        string text = Block(map, "town movable area");
        var routes = ImmutableArray.CreateBuilder<MapRoute>();
        int cursor = 0;
        // Ordinary rows are rectangle4 + town/area2; the next quest block qualifies that row.
        foreach (Match row in Matches(text,
                     @"(?:\G|\A)\s*(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)(\s*\[quest condition\].*?\[/quest condition\])?"))
        {
            if (row.Index != cursor) throw new InvalidDataException("Town route text has an unknown boundary");
            cursor = row.Index + row.Length;
            var values = Enumerable.Range(1, 6).Select(i => Number(row.Groups[i].Value)).ToArray();
            if (values.Take(4).Any(value => value < 0)) throw new InvalidDataException("Town route has an invalid rectangle");
            bool selector = values[4] == -1 && values[5] == -1;
            if (!selector && (values[4] is < 0 or > byte.MaxValue || values[5] is < 0 or > byte.MaxValue))
                throw new InvalidDataException("Town route has an invalid destination");
            routes.Add(new(values[4], values[5], QuestCondition(row.Groups[7].Value, "quest condition")));
        }
        if (text[cursor..].Trim().Length != 0) throw new InvalidDataException("Town route has an invalid token boundary");
        return routes.ToImmutable();
    }

    private static ushort? RouteQuest(ImmutableArray<MapRoute> routes, AreaKey destination)
    {
        var conditions = routes.Where(row => row.Town == destination.Town && row.Area == destination.Area)
            .Select(row => row.RequiredQuest).Distinct().ToArray();
        if (conditions.Length != 1) throw new InvalidDataException("Local connection route is missing or ambiguous");
        return conditions[0];
    }

    private static ushort? QuestCondition(string text, string tag)
    {
        int opening = Matches(text, @"\[" + Regex.Escape(tag) + @"\]").Count;
        int closing = Matches(text, @"\[/" + Regex.Escape(tag) + @"\]").Count;
        if (opening == 0 && closing == 0) return null;
        if (opening != 1 || closing != 1) throw new InvalidDataException("Town quest condition is missing or duplicated");
        var block = Match(text, @"^\s*\[" + Regex.Escape(tag) + @"\]\s*(.*?)^\s*\[/" + Regex.Escape(tag) + @"\]");
        if (!block.Success) throw new InvalidDataException("Town quest condition has an invalid boundary");
        var quest = Match(block.Groups[1].Value, @"\A\s*(\d+)\s*\z");
        if (!quest.Success || Number(quest.Groups[1].Value) is <= 0 or >= 30000)
            throw new InvalidDataException("Only one valid completed quest condition is supported");
        return (ushort)Number(quest.Groups[1].Value);
    }

    private static string ResourcePath(string path, string category, string suffix, bool addPrefix = false)
    {
        path = path.Replace('\\', '/');
        if (addPrefix && !path.StartsWith(category + "/", StringComparison.OrdinalIgnoreCase)) path = category + "/" + path;
        if (!path.StartsWith(category + "/", StringComparison.OrdinalIgnoreCase) || !path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            || path.Contains(':') || path.Any(char.IsControl) || path.Split('/').Any(x => x is "" or "." or ".."))
            throw new InvalidDataException("Local town path leaves its resource namespace");
        return path;
    }
    private static string Block(string text, string tag)
    {
        // Count tags independent of line boundaries: a second opening tag may
        // follow another closing tag on the same line in malformed input.
        if (Matches(text, @"\[" + Regex.Escape(tag) + @"\]").Count != 1
            || Matches(text, @"\[/" + Regex.Escape(tag) + @"\]").Count != 1)
            throw new InvalidDataException("Missing or duplicate map tag: " + tag);
        var blocks = Matches(text, @"^\[" + Regex.Escape(tag) + @"\]\s*(.*?)^\[/" + Regex.Escape(tag) + @"\]");
        if (blocks.Count != 1) throw new InvalidDataException("Missing or duplicate map block: " + tag);
        return blocks[0].Groups[1].Value;
    }
    private static int Number(string value) => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result)
        ? result : throw new InvalidDataException("Town resource integer exceeds its boundary");
    private static ushort Coordinate(string value) => Coordinate(Number(value));
    private static ushort Coordinate(int value) => value is >= 0 and <= short.MaxValue ? (ushort)value
        : throw new InvalidDataException("Town resource coordinate exceeds the native signed limit");
    private static void Bounded(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > MaximumBytes) throw new InvalidDataException("Town text exceeds its bounded parser budget");
    }
    private static Match Match(string text, string expression) => Regex.Match(text, expression,
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static MatchCollection Matches(string text, string expression) => Regex.Matches(text, expression,
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
}
