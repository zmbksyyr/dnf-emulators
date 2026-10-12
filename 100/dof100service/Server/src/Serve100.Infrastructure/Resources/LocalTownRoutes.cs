using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Resource-backed town38 room, outdoor and Gran entrance edges, without inferred collision.</summary>
public sealed class LocalTownRoutes : ILocalTownRoutes
{
    private const int MaximumBytes = 1024 * 1024;
    private const ushort LocalTown = 38;
    private readonly PvfResourceProvider? _resources;
    private readonly object _gate = new();
    private Snapshot? _snapshot;
    private sealed record Area(ushort Id, string MapPath, byte MinimumLevel, bool Room, LocalTownPoint? Gate, int? DungeonGate);
    private sealed record Snapshot(ImmutableDictionary<ushort, Area> Areas,
        ImmutableHashSet<(ushort From, ushort To)> Edges, LocalTownPoint Exit, ImmutableArray<ResourceProbe> Probes);

    public LocalTownRoutes(PvfResourceProvider resources) => _resources = resources ?? throw new ArgumentNullException(nameof(resources));
    private LocalTownRoutes(Snapshot snapshot) => _snapshot = snapshot;

    public int Prepare() => Current().Areas.Count;
    public ImmutableArray<ResourceProbe> ResourceProbes => Current().Probes;
    public LocalTownPoint RoomEntryPoint => Current().Areas[1].Gate!;
    public LocalTownPoint? RoomEntry(ushort town, byte level) => town == LocalTown
        && level >= Current().Areas[1].MinimumLevel ? RoomEntryPoint : null;
    public int? DungeonGate(ushort town, ushort area) => town == LocalTown
        && Current().Areas.TryGetValue(area, out var value) ? value.DungeonGate : null;

    public bool IsRoom(ushort town, ushort area) => town == LocalTown
        && Current().Areas.TryGetValue(area, out var value) && value.Room;

    public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y) => town == LocalTown
        && x <= short.MaxValue && y <= short.MaxValue
        && Current().Areas.TryGetValue(area, out var value) && level >= value.MinimumLevel;

    public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level) => from.Direction <= 7 && to.Direction <= 7
        && AllowsPosition(from.Town, from.Area, level, from.X, from.Y)
        && AllowsPosition(to.Town, to.Area, level, to.X, to.Y)
        && Current().Edges.Contains((from.Area, to.Area));

    public LocalTownPoint? RoomExit(ushort town, ushort area, byte level)
    {
        var snapshot = Current();
        return town == LocalTown && area == 1 && level >= snapshot.Areas[1].MinimumLevel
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
            var areas = ReadAreas(definition);
            string outdoor = resources.ReadText(areas[0].MapPath, MaximumBytes);
            string room = resources.ReadText(areas[1].MapPath, MaximumBytes);
            string? entrance = areas.TryGetValue(2, out var gateArea) ? resources.ReadText(gateArea.MapPath, MaximumBytes) : null;
            var parsed = ReadSnapshot(areas, outdoor, room, entrance);
            var probes = ImmutableArray.Create(resources.Probe(index.SourcePath), resources.Probe(path),
                resources.Probe(areas[0].MapPath), resources.Probe(areas[1].MapPath));
            if (gateArea is not null) probes = probes.Add(resources.Probe(gateArea.MapPath));
            _snapshot = parsed with { Probes = probes };
            return _snapshot;
        }
    }

    /// <summary>Focused parser entry for synthetic texts; production must use the PVF-backed constructor.</summary>
    public static LocalTownRoutes Parse(string townDefinition, string outdoorMap, string roomMap, string? entranceMap = null) =>
        new(ReadSnapshot(ReadAreas(townDefinition), outdoorMap, roomMap, entranceMap));

    private static ImmutableDictionary<ushort, Area> ReadAreas(string text)
    {
        Bounded(text);
        var areas = ImmutableDictionary.CreateBuilder<ushort, Area>();
        foreach (Match block in Matches(text, @"^\[area\]\s*(.*?)^\[/area\]"))
        {
            var header = Match(block.Groups[1].Value, @"^\s*(\d+)\s+`([^`]+\.map)`");
            if (!header.Success) throw new InvalidDataException("Invalid town area header");
            int id = Number(header.Groups[1].Value);
            if (id is not (0 or 1 or 2)) continue;
            string body = block.Groups[1].Value;
            if (Match(body, @"\[(?:need quest|need quest or|except quest)\]").Success)
                throw new InvalidDataException("Local town area has unsupported quest permissions");
            var minimum = Match(body, @"^\[need level\]\s*(\d+)(?=\s|$)");
            if (!minimum.Success || Number(minimum.Groups[1].Value) is < 1 or > byte.MaxValue)
                throw new InvalidDataException("Local town area lacks a valid minimum level");
            string map = ResourcePath(header.Groups[2].Value, "map", ".map", addPrefix: true);
            var home = Match(body, @"`\[gate\]`\s+(\d+)\s+(\d+)(?=\s|$)");
            bool room = id == 1;
            if (room != home.Success || room && !map.Contains("seria_room", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Local town room/gate definition is not confirmed");
            LocalTownPoint? gate = null;
            var dungeon = Match(body, @"`\[dungeon gate\]`\s+(\d+)(?=\s|$)");
            if (id == 2 && (!dungeon.Success || Number(dungeon.Groups[1].Value) != 2))
                throw new InvalidDataException("Local entrance must reference the Gran worldmap gate2");
            if (home.Success)
                gate = new(LocalTown, (ushort)id, Coordinate(home.Groups[1].Value), Coordinate(home.Groups[2].Value), 5);
            if (!areas.TryAdd((ushort)id, new((ushort)id, map, (byte)Number(minimum.Groups[1].Value), room, gate,
                    dungeon.Success ? Number(dungeon.Groups[1].Value) : null)))
                throw new InvalidDataException("Duplicate local town area");
        }
        if (!areas.ContainsKey(0) || !areas.ContainsKey(1)) throw new InvalidDataException("PVF requires both town38 area0 and area1");
        return areas.ToImmutable();
    }

    private static Snapshot ReadSnapshot(ImmutableDictionary<ushort, Area> areas, string outdoor, string room, string? entrance)
    {
        Bounded(outdoor); Bounded(room);
        string outdoorRoutes = Block(outdoor, "town movable area");
        // Outdoor rows are rectangle4 + town/area2. A following quest block qualifies that row.
        bool roomEdge = false;
        bool entranceEdge = false;
        int cursor = 0;
        foreach (Match row in Matches(outdoorRoutes,
                     @"(?:\G|\A)\s*(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)(\s*\[quest condition\].*?\[/quest condition\])?"))
        {
            if (row.Index != cursor) throw new InvalidDataException("Outdoor route text has an unknown boundary");
            cursor = row.Index + row.Length;
            var values = Enumerable.Range(1, 6).Select(i => Number(row.Groups[i].Value)).ToArray();
            if (values[0] < 0 || values[1] < 0 || values[2] < 0 || values[3] < 0)
                throw new InvalidDataException("Outdoor route has an invalid rectangle");
            if (values[4] == LocalTown && values[5] == 1 && !row.Groups[7].Success) roomEdge = true;
            if (values[4] == LocalTown && values[5] == 2 && !row.Groups[7].Success) entranceEdge = true;
        }
        if (outdoorRoutes[cursor..].Trim().Length != 0 || !roomEdge)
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
        var edges = ImmutableHashSet.Create(((ushort)0, (ushort)1), ((ushort)1, (ushort)0));
        if (areas.ContainsKey(2))
        {
            if (entrance is null || !entranceEdge) throw new InvalidDataException("Gran entrance lacks its outdoor route or map");
            Bounded(entrance);
            string routes = Block(entrance, "town movable area");
            if (!Match(routes, @"\A\s*-?\d+(?:\s+-?\d+)*\s*\z").Success)
                throw new InvalidDataException("Gran entrance route has unsupported conditions");
            var values = Matches(routes, @"-?\d+").Select(x => Number(x.Value)).ToArray();
            if (values.Length % 6 != 0) throw new InvalidDataException("Truncated Gran entrance route");
            bool selector = false, back = false;
            foreach (var row in values.Chunk(6))
            {
                if (row.Take(4).Any(x => x < 0)) throw new InvalidDataException("Invalid Gran entrance rectangle");
                selector |= row[4] == -1 && row[5] == -1;
                back |= row[4] == LocalTown && row[5] == 0;
            }
            if (!selector || !back) throw new InvalidDataException("Gran entrance lacks selector or outdoor return");
            edges = edges.Add(((ushort)0, (ushort)2)).Add(((ushort)2, (ushort)0));
        }
        return new(areas, edges, exit, []);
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
