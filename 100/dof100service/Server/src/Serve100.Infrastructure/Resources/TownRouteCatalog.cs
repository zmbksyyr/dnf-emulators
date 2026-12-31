using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>A bounded, immutable catalog of the town36 roads declared by the supplied PVF.</summary>
internal sealed partial class TownRouteCatalog : ILocalTownRoutes
{
    private const int MaximumBytes = 1024 * 1024;
    private const int MaximumTowns = 256;
    private const int MaximumMaps = 4096;
    private static readonly AreaKey Home = new(38, 1);
    private static readonly AreaKey Outdoor = new(38, 0);
    private static readonly AreaKey TeachingRoomReturn = new(117, 1);
    private static readonly ImmutableHashSet<ushort> PhaseExemptAreaZero =
        ImmutableHashSet.Create<ushort>(19, 32, 51, 57, 59, 65, 129, 67, 81, 119, 124, 83, 126, 93, 94, 85, 47, 98);
    private readonly PvfResourceProvider? _resources;
    private readonly object _gate = new();
    private Snapshot? _snapshot;
    private readonly record struct AreaKey(ushort Town, ushort Area);
    private sealed record Permission(byte Level, ImmutableArray<ushort> All, ImmutableArray<ushort> Any,
        ImmutableArray<ushort> Except, bool Blocked)
    {
        public ImmutableArray<ushort> Started { get; init; }=[];
        public ushort BladeTown {get;init;}
        public static readonly Permission Empty = new(0, [], [], [], false);
        public bool Unconditional => !Blocked && BladeTown==0 && All.IsEmpty && Any.IsEmpty && Except.IsEmpty && Started.IsEmpty;
        public string Signature => $"{Level}:{Blocked}:{string.Join(',', All)}:{string.Join(',', Any)}:{string.Join(',', Except)}:{string.Join(',', Started)}";
        public bool Allows(byte level, LocalCharacter? character)
        {
            if (Blocked || level < Level) return false;
            if (character is null) return Unconditional;
            if(BladeTown!=0)return LocalBladeStory.AllowsTown(character,BladeTown);
            bool Cleared(ushort id) => character.Gameplay.Quests.Cleared.GetValueOrDefault(id) != 0
                || id==LocalOperationHope.Quest && LocalOperationHope.StoryEntrance(character);
            return All.All(Cleared) && (Any.IsEmpty || Any.Any(Cleared)) && !Except.Any(Cleared)
                && (Started.IsEmpty||Started.Any(id=>Cleared(id) || character.Gameplay.Quests.Active.ContainsKey(id)));
        }
    }
    private sealed record PhaseRule(string Kind, int Id, int Index);
    private sealed record Area(AreaKey Key, string Path, Permission Permission, ImmutableArray<string> Phases,
        LocalTownPoint? Gate, int? DungeonGate);
    private sealed record Map(ImmutableDictionary<AreaKey, Permission> Routes,
        ImmutableDictionary<AreaKey, LocalTownPoint> Returns, ImmutableArray<string> Issues, int DeclaredRoutes,
        ImmutableArray<TownNpcPlacements.Placement> Npcs, bool AirshipRoomMenu, bool DockMenu, LocalTownLayout Layout);
    private sealed record Snapshot(ImmutableDictionary<AreaKey, Area> Areas,
        ImmutableDictionary<string, Map> Maps, ImmutableDictionary<ushort, ImmutableArray<PhaseRule>> Phases,
        ImmutableDictionary<AreaKey, LocalTownPoint> RoomReturns, LocalTownPoint RoomPoint, LocalTownPoint Exit,
        int Towns, int DeclaredAreas, int DeclaredRoutes, ImmutableArray<ResourceProbe> Probes,
        ImmutableArray<TownRoutingGap> Gaps, ImmutableArray<SeriaWarpCatalog.Warp> Warps,
        TransportMenus Menus, ImmutableDictionary<AreaKey, LocalTownLayout> ExtraLayouts);
    private sealed class Gaps
    {
        private readonly HashSet<(ushort, ushort, string, string)> _seen = [];
        private readonly List<TownRoutingGap> _values = [];
        public void Add(AreaKey key, string path, string reason)
        {
            if (_seen.Add((key.Town, key.Area, path.ToLowerInvariant(), reason)))
                _values.Add(new(key.Town, key.Area, path, reason));
        }
        public ImmutableArray<TownRoutingGap> Freeze() => _values.ToImmutableArray();
    }

    public TownRouteCatalog(PvfResourceProvider resources) => _resources = resources ?? throw new ArgumentNullException(nameof(resources));
    private TownRouteCatalog(Snapshot snapshot) => _snapshot = snapshot;
    public int Prepare() => Current().Areas.Count;
    internal ImmutableHashSet<int> DungeonGates => Current().Areas.Values
        .Select(area=>area.DungeonGate).OfType<int>().Where(gate=>gate>=0).ToImmutableHashSet();
    public int TownCount => Current().Towns;
    public int DeclaredAreaCount => Current().DeclaredAreas;
    public int DeclaredRouteCount => Current().DeclaredRoutes;
    public ImmutableArray<ResourceProbe> ResourceProbes => Current().Probes;
    public ImmutableArray<TownRoutingGap> CatalogGaps => Current().Gaps;
    public LocalTownPoint RoomEntryPoint => Current().RoomPoint;

    public static TownRouteCatalog Parse(IReadOnlyDictionary<ushort, string> townDefinitions,
        IReadOnlyDictionary<string, string> maps, string? xui = null,
        string? dock = null, string? board = null)
    {
        ArgumentNullException.ThrowIfNull(townDefinitions);
        ArgumentNullException.ThrowIfNull(maps);
        if (maps.Count > MaximumMaps) throw new InvalidDataException("Town map catalog exceeds its entry capacity");
        var normalized = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, text) in maps)
        {
            string key = Path(path, "map", ".map");
            Bounded(text);
            if (!normalized.TryAdd(key, text) && normalized[key] != text)
                throw new InvalidDataException("Town map has conflicting case-insensitive definitions");
        }
        return new(Build(townDefinitions.Select(row => (row.Key, $"town/synthetic-{row.Key}.twn", row.Value)),
            path => normalized.TryGetValue(path, out var text) ? text : throw new FileNotFoundException("Town map is unavailable", path), [], xui,dock,board));
    }

    private Snapshot Current()
    {
        lock (_gate)
        {
            if (_snapshot is not null) return _snapshot;
            var resources = _resources!;
            var probes = new List<ResourceProbe>();
            var index = resources.ReadIndex("town", MaximumBytes);
            probes.Add(resources.Probe(index.SourcePath));
            if (index.Entries.Count > MaximumTowns) throw new InvalidDataException("Town index exceeds its entry capacity");
            var definitions = new List<(ushort Town, string Path, string Text)>();
            // 本版 town.lst 缺少 130–133。原图的 [town movable area] 和成长活动表保留了城镇号。
            foreach(var (town,path) in new (ushort,string)[]{(130,"town/namelesstown.twn"),(131,"town/chantri_blade.twn"),
                (132,"town/namelesstown_132.twn"),(133,"town/namelesstown_133.twn")})
            {
                if(index.Entries.ContainsKey(town))continue;
                string text;
                try{text=resources.ReadText(path,MaximumBytes);}catch(FileNotFoundException){continue;}
                definitions.Add((town,path,text));
                probes.Add(resources.Probe(path));
            }
            foreach (var (id, source) in index.Entries.OrderBy(row => row.Key))
            {
                if (id is < 0 or > byte.MaxValue) throw new InvalidDataException("Town index ID is outside the native byte range");
                string path = Path(source, "town", ".twn");
                definitions.Add(((ushort)id, path, resources.ReadText(path, MaximumBytes)));
                probes.Add(resources.Probe(path));
            }
            string ReadMap(string path)
            {
                string text = resources.ReadText(path, MaximumBytes);
                probes.Add(resources.Probe(path));
                return text;
            }
            string xui = resources.ReadText(SeriaWarpCatalog.ResourcePath, MaximumBytes);
            probes.Add(resources.Probe(SeriaWarpCatalog.ResourcePath));
            string? ReadMenu(string path)
            {
                try { string text=resources.ReadText(path,MaximumBytes);probes.Add(resources.Probe(path));return text; }
                catch(FileNotFoundException) { return null; }
            }
            _snapshot = Build(definitions, ReadMap, probes, xui,ReadMenu(DockResource),ReadMenu(BoardResource),
                ReadMenu("etc/seriaroom/seriaroomwarpinfo.etc"));
            return _snapshot;
        }
    }

    private static Snapshot Build(IEnumerable<(ushort Town, string Path, string Text)> townDefinitions,
        Func<string, string> readMap, List<ResourceProbe> probes, string? xui,
        string? dock,string? board,string? roomWarps=null)
    {
        var gaps = new Gaps();
        var declared = new Dictionary<AreaKey, Area>();
        var phases = new Dictionary<ushort, ImmutableArray<PhaseRule>>();
        var towns = new HashSet<ushort>();
        foreach (var (town, path, text) in townDefinitions)
        {
            Bounded(text);
            if (town > byte.MaxValue || !towns.Add(town) || towns.Count > MaximumTowns)
                throw new InvalidDataException("Town definitions have duplicate or invalid IDs");
            var phaseRules = ReadPhases(text, new(town, 0), path, gaps);
            phases.Add(town, phaseRules);
            var areaBlocks = Blocks(text, "area");
            if (areaBlocks.Count > 256) throw new InvalidDataException("Town area catalog exceeds its entry capacity");
            foreach (Match block in areaBlocks)
            {
                string body = block.Groups[1].Value;
                var header = Match(body, @"\A\s*(\d+)\s+`([^`]+\.map)`");
                if (!header.Success || Number(header.Groups[1].Value) > byte.MaxValue)
                    throw new InvalidDataException("Town area has an invalid header");
                var key = new AreaKey(town, (ushort)Number(header.Groups[1].Value));
                string source=header.Groups[2].Value;
                string mapPath = Path(source,town is 132 or 133&&source.StartsWith("Contents/2021/BladeAreaDungeon/Map/Town/",StringComparison.OrdinalIgnoreCase)
                    ?"Contents":"map",".map");
                var permissionBlocks = Blocks(body, "permission");
                if (permissionBlocks.Count > 1) throw new InvalidDataException("Town area has duplicate permissions");
                Permission permission = town is >=130 and <=133
                    ?BladePermission(town,permissionBlocks.Count==1?permissionBlocks[0].Groups[1].Value:"")
                    :ReadPermission(permissionBlocks.Count == 0 ? "" : permissionBlocks[0].Groups[1].Value,
                    false, reason => gaps.Add(key, mapPath, reason),key==new AreaKey(82,0),key.Town==97,key==new AreaKey(75,0));
                if (BareTagCount(body, "permission") != permissionBlocks.Count || BareTagCount(body, "/permission") != permissionBlocks.Count)
                {
                    permission = permission with { Blocked = true };
                    gaps.Add(key, mapPath, "Area permission has an incomplete block boundary and stays closed");
                }
                var variants = Blocks(body, "phase");
                if (variants.Count > 1) throw new InvalidDataException("Town area has duplicate phase blocks");
                if (BareTagCount(body, "phase") != variants.Count || BareTagCount(body, "/phase") != variants.Count)
                {
                    permission = permission with { Blocked = true };
                    gaps.Add(key, mapPath, "Area phase maps have an incomplete block boundary and stay closed");
                }
                var variantPaths = variants.Count == 0 ? ImmutableArray<string>.Empty
                    : Matches(variants[0].Groups[1].Value, @"`([^`]+\.map)`").Select(m => Path(m.Groups[1].Value, "map", ".map")).ToImmutableArray();
                if (variantPaths.Length > 256) throw new InvalidDataException("Town area has too many phase variants");
                LocalTownPoint? gate = null;
                var gateMarker = Match(body, @"`\[gate\]`\s*(?:(-?\d+)\s+(-?\d+))?");
                if (gateMarker.Success)
                {
                    if (gateMarker.Groups[1].Success && Coordinate(gateMarker.Groups[1].Value, out ushort x)
                        && Coordinate(gateMarker.Groups[2].Value, out ushort y)) gate = new(town, key.Area, x, y, 5);
                    else gaps.Add(key, path, "Spawn gate has no usable signed-coordinate pair; it does not establish a Seria room");
                }
                var dungeonMarker = Match(body, @"`\[dungeon gate\]`\s*(-?\d+)");
                int? dungeon = dungeonMarker.Success ? Number(dungeonMarker.Groups[1].Value) : null;
                if (dungeon is < 0)
                    gaps.Add(key, path, "Negative dungeon selector category stays unavailable");
                if (!declared.TryAdd(key, new(key, mapPath, permission, variantPaths, gate, dungeon)))
                    throw new InvalidDataException("Town area is duplicated");
                foreach (var rule in phaseRules)
                {
                    if (rule.Kind == "completed quest")
                        gaps.Add(key, mapPath, "Completed-quest phase uses a fresh-entry baseline; native cached phase state is not owned by the server");
                    else if (rule.Kind is "by event" or "depend townarea event")
                        gaps.Add(key, mapPath, "Native event phase state is unavailable; only roads shared by base and every possible event variant are accepted");
                    else gaps.Add(key, mapPath, "Unknown phase condition closes this area's routes");
                    if (!variantPaths.IsEmpty && rule.Index >= variantPaths.Length)
                        gaps.Add(key, mapPath, "Phase index has no declared map variant; that selected variant stays unavailable");
                }
            }
        }
        if (!declared.TryGetValue(Home, out var room) || !declared.TryGetValue(Outdoor, out _))
            throw new InvalidDataException("Town catalog requires town38 outdoor and Seria-room definitions");
        if (room.Gate is null) throw new InvalidDataException("Town38 Seria room requires its explicit spawn point");
        var mapPaths = declared.Values.SelectMany(area => area.Phases.Prepend(area.Path)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (mapPaths.Length > MaximumMaps) throw new InvalidDataException("Town map catalog exceeds its entry capacity");
        var maps = new Dictionary<string, Map>(StringComparer.OrdinalIgnoreCase);
        var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seriaFloor = new Lazy<ImmutableArray<LocalTownRect>>(() => ReadSeriaFloor(readMap));
        Map ParseMap(string path, string text, bool homeMap) =>
            ReadMap(text, homeMap, TownNpcPlacements.IsSeriaTownImport(path, text) ? seriaFloor.Value : []);
        string? roomText = null;
        foreach (string path in mapPaths.Order(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                string text = readMap(path);
                bool homeMap = path.Equals(room.Path, StringComparison.OrdinalIgnoreCase);
                if (homeMap) roomText = text;
                maps.Add(path, ParseMap(path, text, homeMap));
            }
            catch (FileNotFoundException) { missing.Add(path); }
        }
        foreach (var key in new[] { Outdoor, Home })
            if (missing.Contains(declared[key].Path)) throw new FileNotFoundException("Mandatory town38 map is unavailable", declared[key].Path);
        foreach (var area in declared.Values)
            foreach (string path in area.Phases.Prepend(area.Path).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (missing.Contains(path)) gaps.Add(area.Key, path, "Declared map is unavailable; the corresponding area or phase remains closed");
                else foreach (string issue in maps[path].Issues) gaps.Add(area.Key, path, issue);
            }
        var readable = declared.Where(row => maps.ContainsKey(row.Value.Path)).ToImmutableDictionary();
        // Some maps live at the PVF root or have a separate (r) member.
        // Read only display geometry here, never add routes or unlock NPCs.
        var extraLayouts = ImmutableDictionary.CreateBuilder<AreaKey, LocalTownLayout>();
        foreach (var area in declared.Values.Where(a => missing.Contains(a.Path)))
        {
            string path = area.Path;
            string alternate;
            if (path.StartsWith("map/CommonMap/", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("map/Live/Event/", StringComparison.OrdinalIgnoreCase))
                alternate = path[4..];
            else if (path.StartsWith("map/GContents/", StringComparison.OrdinalIgnoreCase))
                alternate = path.Insert(path.LastIndexOf('/') + 1, "(r)");
            else continue;
            try { extraLayouts.Add(area.Key, ParseMap(path, readMap(alternate), false).Layout); }
            catch (FileNotFoundException) { }
        }
        int declaredRoutes = 0;
        foreach (var area in declared.Values)
            foreach (string path in area.Phases.Prepend(area.Path).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!maps.TryGetValue(path, out var map)) continue;
                declaredRoutes += map.DeclaredRoutes;
                foreach (var target in map.Routes.Keys)
                {
                    if (target == area.Key) gaps.Add(area.Key, path, "A same-area destination does not authorize a town36 shortcut");
                    if (!readable.ContainsKey(target)) gaps.Add(area.Key, path, $"Road destination {target.Town}/{target.Area} is undeclared or has no readable base map; this road stays closed");
                }
            }
        var returns = maps[room.Path].Returns.Where(row => readable.ContainsKey(row.Key) && row.Key != Home).ToImmutableDictionary();
        // 夏特利动画门在 Chantri_Main.map，回程只在 seriaroomwarpinfo.etc。
        // 仅补已声明入口缺少的返回点，不能把菜单表当成新道路或覆盖旧地图坐标。
        if(roomWarps is not null)
            foreach(Match row in Matches(roomWarps,@"^\s*\[warp town\]\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s*(?=\[|\z)"))
            {
                if(!byte.TryParse(row.Groups[1].Value,out var town)||!byte.TryParse(row.Groups[2].Value,out var area)
                    ||!Coordinate(Number(row.Groups[3].Value),out var x)||!Coordinate(Number(row.Groups[4].Value),out var y))continue;
                var key=new AreaKey(town,area);
                if(key!=Home&&key!=TeachingRoomReturn&&!returns.ContainsKey(key)&&readable.TryGetValue(key,out var source)
                    &&maps[source.Path].Routes.ContainsKey(Home))
                    returns=returns.Add(key,new(town,area,x,y,5));
            }
        if (!returns.TryGetValue(Outdoor, out var exit))
            throw new InvalidDataException("Town38 room has no ordinary explicit outdoor return tuple");
        foreach (var area in declared.Values)
            foreach (string path in area.Phases.Prepend(area.Path).Distinct(StringComparer.OrdinalIgnoreCase))
                if (maps.TryGetValue(path, out var map) && map.Routes.ContainsKey(Home) && !returns.ContainsKey(area.Key)
                    && area.Key != TeachingRoomReturn)
                    gaps.Add(area.Key, path, "A Seria-room entrance lacks its matching explicit room return tuple; this entrance stays closed");
        var warps = xui is null ? ImmutableArray<SeriaWarpCatalog.Warp>.Empty : SeriaWarpCatalog.Read(xui, roomText!);
        var menus=ReadTransportMenus(dock,board,gaps);
        return new(readable, maps.ToImmutableDictionary(StringComparer.OrdinalIgnoreCase), phases.ToImmutableDictionary(),
            returns, room.Gate, exit, towns.Count, declared.Count, declaredRoutes, probes.ToImmutableArray(), gaps.Freeze(), warps,
            menus, extraLayouts.ToImmutable());
    }

    private static ImmutableArray<PhaseRule> ReadPhases(string text, AreaKey key, string path, Gaps gaps)
    {
        var rules = new Dictionary<(int Id, string Kind), PhaseRule>();
        var blocks = Blocks(text, "phase shift");
        if (BareTagCount(text, "phase shift") != blocks.Count || BareTagCount(text, "/phase shift") != blocks.Count)
        {
            gaps.Add(key, path, "Phase shift has an incomplete block boundary and closes this town's roads");
            rules[(-1, "unknown")] = new("unknown", -1, -1);
        }
        foreach (Match block in blocks)
        {
            var condition = Match(block.Groups[1].Value, @"^\s*\[condition\]\s*`\[([^`\]]+)\]`\s*(-?\d+)");
            var index = Match(block.Groups[1].Value, @"^\s*\[phase Index\]\s*(-?\d+)");
            if (!condition.Success || !index.Success)
            {
                gaps.Add(key, path, "Malformed phase condition is unsupported");
                rules[(-1, "unknown")] = new("unknown", -1, -1);
                continue;
            }
            string kind = condition.Groups[1].Value.ToLowerInvariant();
            int id = Number(condition.Groups[2].Value), value = Number(index.Groups[1].Value);
            if (value is < -1 or > 255 || id < 0)
            {
                gaps.Add(key, path, "Phase condition ID or phase index is out of range");
                kind = "unknown";
            }
            rules[(id, kind)] = new(kind, id, value);
        }
        return rules.Values.OrderBy(rule => rule.Id).ThenBy(rule => rule.Kind, StringComparer.Ordinal).ToImmutableArray();
    }

    private static Permission ReadPermission(string text, bool route, Action<string> issue,bool memoryEpisode=false,bool offQuestArea=false,bool towerEpisode=false)
    {
        var fields = Fields(text);
        byte level = 0;
        bool blocked = !PolicyBoundary(text, route);
        if (blocked) issue("Qualification has an incomplete or unexpected token boundary and stays closed");
        var all = new List<ushort>(); var any = new List<ushort>(); var except = new List<ushort>();var started=new List<ushort>();
        foreach (var (tag, values) in fields)
        {
            if (tag == "need level" && !route)
            {
                if (values.Count != 1 || !TryNumber(values[0], out int value) || value is < 0 or > 255)
                { blocked = true; issue("Area minimum level is malformed; this area stays closed"); }
                else level = (byte)value;
                continue;
            }
            if (tag == "legend area show gate rate" && !route)
            { issue("Legend gate display rate is visual metadata and does not authorize a town36 road"); continue; }
            List<ushort>? list = tag switch
            {
                "need quest" when !route => all,
                "need quest or" when !route => any,
                "except quest" when !route => except,
                // 混沌之门(97) 的 [off quest] 表示任务完成后区域关闭（12422 关闭）；
                // 其他老区域的 off/progress 语义未证实，仍按关闭处理。
                "off quest" when !route && (memoryEpisode||offQuestArea||towerEpisode) => except,
                "in progress quest" when !route && (memoryEpisode||towerEpisode) => started,
                "quest condition" when route => all,
                "quest condition or" when route => any,
                "close quest condition" when route => except,
                _ => null
            };
            if (list is null)
            { blocked = true; issue($"Unsupported {(route ? "road" : "area")} condition [{tag}] {string.Join(' ', values.Take(16))} stays closed"); continue; }
            foreach (string token in values)
            {
                if (tag == "need quest" && token == "-1") continue; // Native default need-list sentinel.
                if (!TryNumber(token, out int id) || id is <= 0 or > ushort.MaxValue)
                { blocked = true; issue($"Quest list [{tag}] contains an invalid ID and stays closed"); }
                else list.Add((ushort)id);
            }
        }
        // Only the two proven episode scripts may list an in-progress quest stage.
        // Do not infer generic off/progress semantics for other town resources.
        if(memoryEpisode && (level!=95 || !started.SequenceEqual(new ushort[]{6420})
            || !except.SequenceEqual(new ushort[]{6423}) || all.Count!=0 || any.Count!=0))
        {blocked=true;issue("Memory episode permission differs from the supported quest-stage policy and stays closed");}
        if(towerEpisode && (level!=95 || !started.SequenceEqual(new ushort[]{6061,6062,6063,6064,6065,6066})
            || !except.SequenceEqual(new ushort[]{6066}) || all.Count!=0 || any.Count!=0))
        {blocked=true;issue("Tower episode permission differs from the supported quest stages and stays closed");}
        return new(level, all.Distinct().Order().ToImmutableArray(), any.Distinct().Order().ToImmutableArray(),
            except.Distinct().Order().ToImmutableArray(), blocked){Started=started.ToImmutableArray()};
    }

    private static Map ReadMap(string text, bool room, ImmutableArray<LocalTownRect> importedFloor)
    {
        Bounded(text);
        var issues = new List<string>();
        var routes = new Dictionary<AreaKey, Permission>();
        var returns = new Dictionary<AreaKey, LocalTownPoint>();
        var entrances = new List<LocalTownRect>();
        var conflicts = new HashSet<AreaKey>();
        int declared = 0;
        void Add(int town, int area, Permission permission)
        {
            declared++;
            if (town is < 0 or > 255 || area is < 0 or > 255)
            { issues.Add($"Ordinary road destination {town}/{area} is outside the native town/area range; only that road stays closed"); return; }
            var key = new AreaKey((ushort)town, (ushort)area);
            if (conflicts.Contains(key)) return;
            if (routes.TryGetValue(key, out var previous) && previous.Signature != permission.Signature)
            {
                routes.Remove(key); conflicts.Add(key); returns.Remove(key);
                issues.Add($"Conflicting qualifications for destination {town}/{area}; this destination stays closed");
            }
            else routes[key] = permission;
        }
        var ordinary = Blocks(text, "town movable area");
        if (BareTagCount(text, "town movable area") != ordinary.Count || BareTagCount(text, "/town movable area") != ordinary.Count)
            issues.Add("Ordinary road block has an incomplete boundary; its roads stay closed");
        else if (ordinary.Count > 1) issues.Add("Duplicate ordinary road blocks are unsupported; their roads stay closed");
        else if (ordinary.Count == 1)
        {
            string body = ordinary[0].Groups[1].Value;
            if (room)
            {
                var tokens = Tokens(body);
                if (tokens.Any(token => !TryNumber(token, out _))) issues.Add("Seria-room return tuples contain unsupported tokens");
                else
                {
                    var numbers = tokens.Select(Number).ToArray();
                    if (numbers.Length < 12 || numbers[^2] != -1 || numbers[^1] != -1 || (numbers.Length - 6) % 6 != 0)
                        issues.Add("Seria-room returns lack complete six-field tuples and the -1/-1 terminator");
                    else for (int at = 4; at < numbers.Length - 2; at += 6)
                    {
                        int town = numbers[at], area = numbers[at + 1];
                        bool valid = numbers[2] >= 0 && numbers[3] >= 0 && numbers[at + 4] == 0 && numbers[at + 5] == 0
                            && Coordinate(numbers[at + 2], out _) && Coordinate(numbers[at + 3], out _);
                        if (!valid) issues.Add($"Seria-room return {town}/{area} has unknown extra fields or invalid coordinates; it stays closed");
                        Add(town, area, Permission.Empty with { Blocked = !valid });
                        if (valid && town is >= 0 and <= 255 && area is >= 0 and <= 255 && !conflicts.Contains(new((ushort)town, (ushort)area)))
                        {
                            var key = new AreaKey((ushort)town, (ushort)area);
                            var point = new LocalTownPoint(key.Town, key.Area, (ushort)numbers[at + 2], (ushort)numbers[at + 3], 5);
                            if (returns.TryGetValue(key, out var previous) && previous != point)
                            {
                                returns.Remove(key); routes.Remove(key); conflicts.Add(key);
                                issues.Add($"Seria-room return {town}/{area} has conflicting arrival coordinates and stays closed");
                            }
                            else returns[key] = point;
                        }
                    }
                }
            }
            else
            {
                var tokens = Tokens(body);
                int cursor = 0;
                while (cursor < tokens.Length)
                {
                    if (cursor + 6 > tokens.Length || tokens.Skip(cursor).Take(6).Any(token => !TryNumber(token, out _)))
                    { issues.Add("Ordinary road has an unknown or truncated token boundary; remaining roads stay closed"); break; }
                    int[] row = tokens.Skip(cursor).Take(6).Select(Number).ToArray(); cursor += 6;
                    string conditions = "";
                    bool conditionBoundary = true;
                    while (cursor < tokens.Length && tokens[cursor].StartsWith('['))
                    {
                        string tag = tokens[cursor].ToLowerInvariant();
                        if (tag.StartsWith("[/", StringComparison.Ordinal)) { conditionBoundary = false; break; }
                        string close = "[/" + tag[1..];
                        int start = cursor++;
                        while (cursor < tokens.Length && !tokens[cursor].Equals(close, StringComparison.OrdinalIgnoreCase)) cursor++;
                        if (cursor == tokens.Length) { conditionBoundary = false; break; }
                        conditions += string.Join(' ', tokens[start..++cursor]) + " ";
                    }
                    if (!conditionBoundary)
                    { issues.Add("Ordinary road condition lacks a closing boundary; remaining roads stay closed"); break; }
                    if (row[4] == -1 && row[5] == -1)
                    {
                        AddRectangle(entrances, row[0], row[1], row[2], row[3]);
                        issues.Add("Dungeon selector destination -1/-1 requires its own owner and does not authorize town36");
                        continue;
                    }
                    if (row[4] == -2 && row[5] == -2)
                    { issues.Add("Reserved destination -2/-2 has no confirmed town36 target and stays closed"); continue; }
                    var permission = ReadPermission(conditions, true, issues.Add);
                    if (row[2] < 0 || row[3] < 0)
                    { declared++; issues.Add("Road rectangle has a negative extent; only this road stays closed"); continue; }
                    Add(row[4], row[5], permission);
                }
            }
        }
        var animated = Blocks(text, "town movable area with animation");
        if (BareTagCount(text, "town movable area with animation") != animated.Count
            || BareTagCount(text, "/town movable area with animation") != animated.Count)
            issues.Add("Animated road block has an incomplete boundary; unparsed animated roads stay closed");
        foreach (Match block in animated)
        {
            if (BareTagCount(block.Groups[1].Value, "movable area") != Blocks(block.Groups[1].Value, "movable area").Count
                || BareTagCount(block.Groups[1].Value, "/movable area") != Blocks(block.Groups[1].Value, "movable area").Count)
                issues.Add("Animated movable area has an incomplete boundary; unparsed destinations stay closed");
            foreach (Match movable in Blocks(block.Groups[1].Value, "movable area"))
            {
                var fields = Fields(movable.Groups[1].Value);
                if (!fields.TryGetValue("move town", out var target))
                {
                    issues.Add(fields.ContainsKey("is seria room warp")
                        ? "Seria-room warp without move-town target belongs to bodyless1418 and is not a town36 road"
                        : "Animated area has no fixed town destination and does not authorize town36");
                    continue;
                }
                if (target.Count != 2 || !TryNumber(target[0], out int town) || !TryNumber(target[1], out int area)
                    || !fields.TryGetValue("area", out var rect) || rect.Count != 4 || rect.Any(token => !TryNumber(token, out _)))
                { issues.Add("Animated road has no unique numeric rectangle/destination and stays closed"); continue; }
                var conditionFields = fields.Where(row => row.Key is not ("move town" or "area" or "basic animation"
                    or "open animation" or "loop animation" or "close animation" or "animation change area"
                    or "draw layer" or "is seria room warp")).ToArray();
                string conditionText = string.Join(' ', conditionFields.Select(row => $"[{row.Key}] {string.Join(' ', row.Value)} [/{row.Key}]"));
                var permission = ReadPermission(conditionText, true, issues.Add);
                if (Number(rect[2]) < 0 || Number(rect[3]) < 0)
                { declared++; issues.Add("Animated road has a negative rectangle extent and stays closed"); continue; }
                if (town == -1 && area == -1)
                    AddRectangle(entrances, Number(rect[0]), Number(rect[1]), Number(rect[2]), Number(rect[3]));
                Add(town, area, permission);
            }
        }
        foreach (string tag in new[] { "popup window", "teleport area option", "switch town area in condition", "town trigger area" })
            if (Matches(text, @"^\s*\[" + Regex.Escape(tag) + @"\]").Count > 0)
                issues.Add($"[{tag}] is a separate transfer/event category and does not authorize a town36 road");
        foreach (string tag in new[] { "virtual movable area", "can teleport", "town movable area arrival offset" })
            if (BareTagCount(text, tag) > 0)
                issues.Add($"[{tag}] is separate geometry/transfer metadata; it is not used to infer road permission or server collision");
        if (BareTagCount(text, "import script") > 0)
            issues.Add("Imported map assets are not expanded by the town36 catalog; only explicit source-map road declarations are used");
        return new(routes.ToImmutableDictionary(), returns.ToImmutableDictionary(), issues.Distinct().ToImmutableArray(), declared,
            TownNpcPlacements.Read(text), HasAirshipRoomMenu(text),HasDockMenu(text), ReadLayout(text, entrances, importedFloor));
    }

    public bool IsRoom(ushort town, ushort area) => new AreaKey(town, area) == Home && Current().Areas.ContainsKey(Home);
    public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y) => Position(Current(), new(town, area), level, x, y, null);
    public bool AllowsPosition(LocalCharacter character, LocalTownPoint point) =>
        Position(Current(), new(point.Town, point.Area), character.Level, point.X, point.Y, character);
    // 同一 NPC 可能同时在主线和团本城镇。按任务可进入等级和前置任务区分基础地图。
    internal (ushort Town,ushort Area) QuestNpcArea(uint npc,LocalQuestDefinition parent)
    {
        var snapshot=Current();
        var matches=snapshot.Areas.Values.Where(area=>!area.Permission.Blocked
            &&snapshot.Maps.TryGetValue(area.Path,out var map)&&map.Npcs.Any(p=>p.Id==npc)).ToArray();
        if(matches.Length>1)
        {
            var required=parent.Required.SelectMany(group=>group).ToHashSet();
            var linked=matches.Where(area=>area.Permission.All.Any(required.Contains)||area.Permission.Any.Any(required.Contains)).ToArray();
            if(linked.Length!=0)matches=linked;
            else
            {
                var story=matches.Where(area=>area.Permission.Level<=parent.MinimumLevel
                    &&(!area.Permission.All.IsEmpty||!area.Permission.Any.IsEmpty)).ToArray();
                matches=story.Length!=0?story:matches.Where(area=>area.Permission.Level<=parent.MinimumLevel).ToArray();
            }
        }
        if(matches.Length!=1)throw new InvalidDataException($"NPC range requires a unique story placement for NPC {npc}");
        return (matches[0].Key.Town,matches[0].Key.Area);
    }

    // 对话允许同一区域的剧情阶段切图。到达指定坐标的任务仍走 HasNpc。
    public bool HasQuestNpc(LocalCharacter character,uint npc)=>HasPlacement(character.Town,character.Area,npc);
    internal bool HasPlacement(ushort town,ushort area,uint npc)
    {
        var snapshot=Current();
        return snapshot.Areas.TryGetValue(new(town,area),out var location)
            &&location.Phases.Prepend(location.Path).Any(path=>snapshot.Maps.TryGetValue(path,out var map)
                &&map.Npcs.Any(placement=>placement.Id==npc));
    }

    // 码头的卡坤随西海岸阶段在港口和地城入口之间移位。排除天帷巨兽和过场用的同名 NPC。
    internal ImmutableArray<LocalQuestNpcPhase> WestCoastDockPhases(Action<string> bindMap)
    {
        var snapshot=Current();
        var result=ImmutableArray.CreateBuilder<LocalQuestNpcPhase>();
        void Bind(ushort quest,int index)
        {
            int start=result.Count;
            foreach(ushort area in new ushort[]{1,4})
            {
                if(!snapshot.Areas.TryGetValue(new(40,area),out var location)||index>=location.Phases.Length)
                    throw new InvalidDataException("Missing West Coast dock area or phase");
                string path=index<0?location.Path:location.Phases[index];
                if(!snapshot.Maps.TryGetValue(path,out var map))throw new InvalidDataException("Missing West Coast dock map");
                bindMap(path);
                foreach(var npc in map.Npcs.Where(npc=>npc.Id==11))result.Add(new(quest,area,npc.X,npc.Y));
            }
            if(result.Count!=start+1)throw new InvalidDataException("West Coast dock requires one Kagon placement per phase");
        }
        Bind(0,-1);
        foreach(var rule in snapshot.Phases[40])
            if(rule.Kind=="completed quest"&&rule.Id is >0 and <30000&&rule.Index>=0)Bind((ushort)rule.Id,rule.Index);
            else if(rule.Kind!="depend townarea event"||rule.Id is <1 or >3)
                throw new InvalidDataException("Unsupported West Coast dock phase");
        return result.ToImmutable();
    }

    public bool NearQuestNpc(LocalCharacter character,uint npc)
    {
        // 40/3 的罗杰在初期西海岸，联盟营地阶段则在 40/0。不能沿用另一阶段的坐标。
        var snapshot=Current();
        return snapshot.Areas.TryGetValue(new(character.Town,character.Area),out var area)
            &&area.Permission.Allows(character.Level,character)
            &&EffectiveMaps(snapshot,area,character,includeEventVariants:false).Any(path=>
                snapshot.Maps.TryGetValue(path,out var map)&&map.Npcs.Any(p=>p.Id==npc
                    &&Math.Abs(character.X-p.X)<=100&&Math.Abs(character.Y-p.Y)<=80));
    }
    public bool HasNpc(LocalCharacter character, LocalQuestNpcRangeTarget target)
    {
        var snapshot = Current();
        var key = new AreaKey(character.Town, character.Area);
        // This host sends no NOTI589 activation. Native mode4 therefore has an
        // empty townarea-event tree for the 40/3 NPC13 and dock objectives. Do
        // not generalize that fact to mode3/by-event (where missing value0 can match).
        bool emptyTownareaEvents = (key == new AreaKey(40, 3) && target.NpcId == 13
                || key is {Town:40,Area:1 or 4} && target is {NpcId:11,Visibility.Phases.IsEmpty:false})
            && snapshot.Phases.TryGetValue(40, out var phaseRules)
            && phaseRules.All(rule => rule.Kind == "completed quest"
                || rule.Kind == "depend townarea event" && rule.Id is >= 1 and <= 3);
        return key == new AreaKey(target.Town, target.Area) && target.NpcId != 0 && target.X <= short.MaxValue && target.Y <= short.MaxValue
            && Position(snapshot, key, character.Level, character.X, character.Y, character)
            && (PhaseExempt(key) || snapshot.Phases[key.Town].All(rule => rule.Kind is "completed quest" or "by event" or "depend townarea event"))
            // Native event maps start empty and only NOTI589 populates them;
            // this server has no event publisher. NPCs use the selected quest phase or base scene.
            && EffectiveMaps(snapshot, snapshot.Areas[key], character, includeEventVariants: !emptyTownareaEvents).All(path => snapshot.Maps.TryGetValue(path, out var map)
                && map.Npcs.Any(npc => npc.Id == target.NpcId && npc.X == target.X && npc.Y == target.Y));
    }
    public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level) => Transition(Current(), from, to, level, null);
    public bool AllowsTransition(LocalCharacter character, LocalTownPoint from, LocalTownPoint to) => Transition(Current(), from, to, character.Level, character);
    public bool AllowsSeriaWarp(LocalCharacter character, LocalTownPoint from, LocalTownPoint to, byte kind)
    {
        var snapshot = Current();
        return Position(snapshot, new(from.Town, from.Area), character.Level, from.X, from.Y, character)
            && Position(snapshot, new(to.Town, to.Area), character.Level, to.X, to.Y, character)
            && SeriaWarpCatalog.Allows(snapshot.Warps, character, from, to, kind);
    }
    public bool RecordsRoomReturnFrom(ushort town, ushort area) => new AreaKey(town, area) != TeachingRoomReturn;
    private static bool Position(Snapshot snapshot, AreaKey key, byte level, ushort x, ushort y, LocalCharacter? character) =>
        x <= short.MaxValue && y <= short.MaxValue && snapshot.Areas.TryGetValue(key, out var area)
        && area.Permission.Allows(level, character) && EffectiveMaps(snapshot, area, character).All(path => snapshot.Maps.ContainsKey(path));
    private static bool Transition(Snapshot snapshot, LocalTownPoint from, LocalTownPoint to, byte level, LocalCharacter? character)
    {
        var source = new AreaKey(from.Town, from.Area); var target = new AreaKey(to.Town, to.Area);
        return source != target && from.Direction <= 7 && to.Direction <= 7
            && Position(snapshot, source, level, from.X, from.Y, character) && Position(snapshot, target, level, to.X, to.Y, character)
            && (Road(snapshot, source, target, level, character) || AirshipRoomReturn(snapshot, source, to, character)
                ||character is not null&&BladeTransfer(character,source,target)
                || MenuTransport(snapshot,source,to,character));
    }
    private static bool Road(Snapshot snapshot, AreaKey source, AreaKey target, byte level, LocalCharacter? character) =>
        snapshot.Areas.TryGetValue(source, out var area) && snapshot.Areas.ContainsKey(target)
        && (target != Home || RoomReturnSource(snapshot, source))
        && (PhaseExempt(source) || !snapshot.Phases[source.Town].Any(rule => rule.Kind is not ("completed quest" or "by event" or "depend townarea event")))
        && EffectiveMaps(snapshot, area, character).All(path => snapshot.Maps.TryGetValue(path, out var map)
            && map.Routes.TryGetValue(target, out var permission) && permission.Allows(level, character));
    private static IEnumerable<string> EffectiveMaps(Snapshot snapshot, Area area, LocalCharacter? character,
        bool includeEventVariants = true)
    {
        if (PhaseExempt(area.Key)) return [area.Path];
        var rules = snapshot.Phases[area.Key.Town];
        int? completed = CompletedPhase(rules,character);
        string Variant(int index) => index < 0 || area.Phases.IsEmpty ? area.Path
            : index < area.Phases.Length ? area.Phases[index] : $"unavailable-phase/{area.Key.Town}/{area.Key.Area}/{index}";
        return completed is { } selected ? [Variant(selected)]
            : !includeEventVariants ? [area.Path]
            : rules.Where(rule => rule.Kind is "by event" or "depend townarea event").Select(rule => Variant(rule.Index))
                .Prepend(area.Path).Distinct(StringComparer.OrdinalIgnoreCase);
    }
    private static int? CompletedPhase(ImmutableArray<PhaseRule> rules,LocalCharacter? character)
    {
        int? result=null;
        if(character is not null)
            foreach(var rule in rules)
                if(rule.Kind=="completed quest" && rule.Index>-1 && rule.Id<=ushort.MaxValue
                    && character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)rule.Id)!=0)result=rule.Index;
        return result;
    }
    private static bool PhaseExempt(AreaKey key) => key == Home || key.Area == 0 && PhaseExemptAreaZero.Contains(key.Town);
    private static bool RoomReturnSource(Snapshot snapshot, AreaKey source) =>
        source == TeachingRoomReturn || snapshot.RoomReturns.ContainsKey(source);
    public LocalTownPoint? RoomEntry(ushort town, byte level) => RoomEntry(town, 0, level);
    public LocalTownPoint? RoomEntry(ushort town, ushort area, byte level)
    {
        var snapshot = Current(); var source = new AreaKey(town, area);
        if (!snapshot.Areas.TryGetValue(source, out var outdoor) || level < outdoor.Permission.Level
            || !snapshot.Areas[Home].Permission.Allows(level, null)) return null;
        if (town == 38 && area is 0 or 2 or 3) return snapshot.RoomPoint;
        return RoomReturnSource(snapshot, source) && Road(snapshot, source, Home, level, null) ? snapshot.RoomPoint : null;
    }
    public LocalTownPoint? RoomEntry(LocalCharacter character)
    {
        var snapshot = Current(); var source = new AreaKey(character.Town, character.Area);
        // 活动镇自带独立的赛丽亚房间。保留有效的在途存档，公共 38/1 没有回到这些镇的出口。
        if(source.Town is >=130 and <=132&&LocalBladeStory.AllowsTown(character,source.Town)
            &&character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)12446)==0)return null;
        // Selection is a login placement policy, not a town36 road traversal.
        // The saved outdoor point supplies the regional context for the shared
        // Seria room and is committed with the room position by LocalEntry.
        // Keep road/menu and level-only resource queries independent of it.
        return character.Direction<=7
            && Position(snapshot, source, character.Level, character.X, character.Y, character)
            && Position(snapshot, Home, character.Level, snapshot.RoomPoint.X, snapshot.RoomPoint.Y, character)
                ? snapshot.RoomPoint : null;
    }
    public LocalTownPoint? RoomExit(ushort town, ushort area, byte level)
    {
        var snapshot = Current();
        return new AreaKey(town, area) == Home && Position(snapshot, Home, level, 0, 0, null)
            && Position(snapshot, Outdoor, level, snapshot.Exit.X, snapshot.Exit.Y, null) ? snapshot.Exit : null;
    }
    public LocalTownPoint? LoginRoomReturnPoint(LocalCharacter character)
    {
        var snapshot=Current();
        if(character is {Town:38,Area:0 or 1,RoomReturnPoint:{Town:76,Area:0,Direction:<=7} ship}
            &&snapshot.RoomReturns.ContainsKey(new(76,0))&&Position(snapshot,new(76,0),character.Level,ship.X,ship.Y,character))
            return ship;
        var origin=IsRoom(character.Town,character.Area)||!RecordsRoomReturnFrom(character.Town,character.Area)
            ?character.RoomReturnPoint:LocalTownRules.Point(character);
        if(origin is null)return null; // An untouched room already has its native default exit.
        if(origin.Direction>7||!Position(snapshot,new(origin.Town,origin.Area),character.Level,origin.X,origin.Y,character))
            return character.RoomReturnPoint; // Preserve invalid legacy context for the existing exit refusal.
        var candidates=snapshot.RoomReturns.Where(r=>r.Key.Town==origin.Town)
            .Select(r=>r.Value).Where(p=>p.Direction<=7&&Position(snapshot,new(p.Town,p.Area),character.Level,p.X,p.Y,character)).ToArray();
        var exact=candidates.SingleOrDefault(p=>p.Area==origin.Area);
        if(exact is not null)return exact;
        if(candidates.Length==1)return candidates[0];
        // No unambiguous qualified regional exit: use the resource default,
        // never synthesize a gate or use the logout coordinates as an exit.
        var fallback=snapshot.Exit;
        return Position(snapshot,new(fallback.Town,fallback.Area),character.Level,fallback.X,fallback.Y,character)?fallback:null;
    }
    public int? DungeonGate(ushort town, ushort area)
    {
        if(!Current().Areas.TryGetValue(new(town,area),out var value))return null;
        return value.DungeonGate is >=0 ? value.DungeonGate : null;
    }

    private static Dictionary<string, List<string>> Fields(string text)
    {
        var fields = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        string? current = null;
        foreach (string token in Tokens(text))
        {
            if (token.StartsWith('[') && token.EndsWith(']'))
            {
                if (token.StartsWith("[/", StringComparison.Ordinal)) current = null;
                else { current = token[1..^1].ToLowerInvariant(); fields.TryAdd(current, []); }
            }
            else if (current is not null) fields[current].Add(token);
        }
        return fields;
    }
    private static bool PolicyBoundary(string text, bool route)
    {
        string? current = null;
        bool Scalar(string? tag) => !route && tag is "need level" or "legend area show gate rate";
        foreach (string token in Tokens(text))
        {
            if (token.StartsWith('[') && token.EndsWith(']'))
            {
                string tag = token[1..^1].ToLowerInvariant();
                if (tag.StartsWith('/'))
                {
                    if (current != tag[1..]) return false;
                    current = null;
                }
                else
                {
                    if (current is not null && !Scalar(current)) return false;
                    current = tag;
                }
            }
            else if (current is null) return false;
        }
        return current is null || Scalar(current);
    }
    private static int BareTagCount(string text, string tag) => Matches(text, @"^\s*\[" + Regex.Escape(tag) + @"\]").Count;
    private static string[] Tokens(string text) => Matches(text, @"`[^`]*`|\[[^\]\r\n]+\]|-?\d+|[^\s]+").Select(match => match.Value).ToArray();
    private static MatchCollection Blocks(string text, string tag) => Matches(text, @"^\s*\[" + Regex.Escape(tag) + @"\]\s*(.*?)^\s*\[/" + Regex.Escape(tag) + @"\]");
    private static Match Match(string text, string pattern) => Regex.Match(text, pattern,
        RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static MatchCollection Matches(string text, string pattern) => Regex.Matches(text, pattern,
        RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static int Number(string text) => TryNumber(text, out int value) ? value : throw new InvalidDataException("Town integer exceeds its range");
    private static bool TryNumber(string text, out int value) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    private static bool Coordinate(string text, out ushort value) => Coordinate(Number(text), out value);
    private static bool Coordinate(int number, out ushort value)
    { value = number is >= 0 and <= short.MaxValue ? (ushort)number : (ushort)0; return number is >= 0 and <= short.MaxValue; }
    private static string Path(string path, string prefix, string suffix)
    {
        path = path.Replace('\\', '/');
        if (!path.StartsWith(prefix + '/', StringComparison.OrdinalIgnoreCase)) path = prefix + '/' + path;
        if (!path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) || path.Contains(':') || path.Any(char.IsControl)
            || path.Split('/').Any(part => part is "" or "." or "..")) throw new InvalidDataException("Town path leaves its resource namespace");
        return path;
    }
    private static void Bounded(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > MaximumBytes) throw new InvalidDataException("Town text exceeds its parser budget");
    }
}
