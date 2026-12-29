using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class TownRouteCatalogTests
{
    // Independent, asset-free PVF grammar fixtures. They do not assert collision
    // geometry or observed client UI, and do not load production/player data.
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        foreach(var test in TownEpisodeTests.Cases())yield return test;
        yield return ("Town Miang NPC transfer checks Huaiyin role placements source quest and observed destination",MiangTransfer);
        yield return ("Raid entrance normal camp transfers follow target area conditions",NormalRaidTransfer);
        yield return ("Town catalog synthetic high towns and areas preserve directed edges and legal signed exit rectangles", DirectedCatalog);
        yield return ("Town catalog area permissions preserve zero levels completed AND OR and forbidden quests", AreaQualifications);
        yield return ("Town catalog ordinary route AND OR close and unsupported conditions never grant unqualified roads", RouteQualifications);
        yield return ("Town catalog login uses shared room from valid areas while ordinary room roads require their declared source", SharedRoom);
        yield return ("Town login regional exit missing ambiguous and locked anchors use the qualified resource default", LoginReturns);
        yield return ("Town catalog missing maps unknown destinations and conflicting roads remain isolated gaps", CatalogIsolation);
        yield return ("Town catalog completed phase selects last sorted quest and falls back for missing slots", CompletedPhases);
        yield return ("Town catalog event phases retain only stable roads and completed phase takes priority", EventPhases);
        yield return ("Town catalog menu warp composes ordinary area AND OR and levels without route-kind fallback", CatalogMenuQualifications);
        yield return ("Town catalog airship room return menu requires its source resource destination and qualifications", AirshipRoomQualifications);
        yield return ("Town transport dock phases and board variants enforce destination level quest and source permissions", TransportQualifications);
        yield return ("Town transport malformed missing and unknown menu conditions close only the affected menu", TransportInvalidResources);
        yield return ("Town catalog dungeon selectors follow readable PVF areas while area levels and quest permissions remain enforced", DungeonSelectors);
    }

    private static LocalTownPoint Point(ushort town, ushort area, ushort x = 100, ushort y = 200, byte direction = 5) =>
        new(town, area, x, y, direction);

    internal static LocalCharacter Character(byte level, params ushort[] cleared)
    {
        var template = new LocalEntryTests.SyntheticTemplates().Get(0)!;
        return new(1, 0, "CATALOG", 0, level, 1, 0, template.Stats, 38, 0, 100, 200, 5, 0, template.SourceHash)
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                Quests = LocalQuestState.Empty with { Cleared = cleared.ToImmutableDictionary(id => id, _ => (byte)2) }
            }
        };
    }

    private static string Ordinary(params string[] rows) =>
        "[town movable area]\n" + string.Join('\n', rows) + "\n[/town movable area]\n";
    private static string Animated(ushort town, ushort area) =>
        $"[town movable area with animation]\n[movable area]\n[area]\n-10 20 0 0\n[move town]\n{town} {area}\n[basic animation]\n`synthetic/gate.ani`\n[/movable area]\n[/town movable area with animation]\n";
    private static string Quests(string tag, params ushort[] ids) =>
        $"[{tag}]\n{string.Join(' ', ids)}\n[/{tag}]\n";
    private static string Permission(string body) => "[permission]\n" + body + "[/permission]\n";
    private static string Phase(string condition, ushort id, int slot) =>
        $"[phase shift]\n[condition]\n`[{condition}]` {id}\n[phase Index]\n{slot}\n[/phase shift]\n";

    private sealed class CatalogFixture
    {
        internal readonly Dictionary<ushort, string> Towns = [];
        internal readonly Dictionary<string, string> Maps = new(StringComparer.OrdinalIgnoreCase);
        internal CatalogFixture()
        {
            Add(38, 0, "outdoor", Ordinary("0 0 0 0 38 1"));
            Add(38, 1, "seria_room", Ordinary("858 103 30 300 38 0 433 311 0 0 -1 -1"), marker: "`[gate]` 450 234");
        }
        internal static string Path(string name) => "map/synthetic/" + name + ".map";
        internal void Add(ushort town, ushort area, string name, string? map = null, string permission = "",
            string marker = "`[normal]`", params string[] phases)
        {
            string phase = phases.Length == 0 ? "" : "[phase]\n" + string.Join(' ', phases.Select(path => "`" + Path(path) + "`")) + "\n[/phase]\n";
            Towns[town] = Towns.GetValueOrDefault(town, "") + $"[area]\n{area} `{Path(name)}`\n{phase}{permission}{marker}\n[/area]\n";
            if (map is not null) Maps[Path(name)] = map;
        }
        internal void Rules(ushort town, string rules) => Towns[town] = rules + Towns[town];
        internal LocalTownRoutes Parse(string? xui = null,string? dock=null,string? board=null) => LocalTownRoutes.ParseCatalog(Towns, Maps, xui: xui,dock:dock,board:board);
    }

    private static void Gap(LocalTownRoutes routes, ushort town, ushort area, string name) =>
        Check.True(routes.CatalogGaps.Any(gap => gap.Town == town && gap.Area == area
            && gap.Path.Equals(CatalogFixture.Path(name), StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(gap.Reason)), $"Missing explicit catalog gap for {town}/{area} {name}");

    private static Task DirectedCatalog()
    {
        var f = new CatalogFixture();
        f.Add(88, 0, "hub", Ordinary("-90 -20 0 0 88 54", "0 0 50 50 120 0"));
        f.Add(88, 54, "high_area", Ordinary("0 0 10 10 135 0"));
        f.Add(120, 0, "cross", Ordinary("-300 0 0 20 88 0"));
        f.Add(135, 0, "last", Ordinary("0 0 10 0 88 54"));
        var routes = f.Parse(); var character = Character(0);
        Check.Equal(4, routes.TownCount); Check.Equal(6, routes.DeclaredAreaCount); Check.Equal(6, routes.Prepare());
        foreach (var (from, to) in new[] { (Point(88, 0), Point(88, 54)), (Point(88, 0), Point(120, 0)),
                     (Point(120, 0), Point(88, 0)), (Point(88, 54), Point(135, 0)), (Point(135, 0), Point(88, 54)) })
            Check.True(routes.AllowsTransition(character, from, to), $"Declared road {from.Town}/{from.Area}->{to.Town}/{to.Area}");
        Check.True(!routes.AllowsTransition(character, Point(88, 54), Point(88, 0)), "Reverse roads are not inferred");
        Check.True(!routes.AllowsTransition(character, Point(88, 0), Point(135, 0)), "Reachability is not a direct road");
        Check.True(routes.AllowsPosition(character, Point(88, 54, 32767, 32767)));
        Check.True(!routes.AllowsPosition(character, Point(88, 54, 32768, 0)));
        Check.True(!routes.AllowsTransition(character, Point(88, 0, direction: 8), Point(88, 54)));
        var probes = routes.ResourceProbes;
        f.Towns.Clear(); f.Maps.Clear();
        Check.Equal(6, routes.Prepare()); Check.Equal(probes, routes.ResourceProbes);
        Check.True(routes.AllowsTransition(character, Point(135, 0), Point(88, 54)), "Preparation owns an immutable snapshot");
        return Task.CompletedTask;
    }

    private static Task AreaQualifications()
    {
        var f = new CatalogFixture();
        f.Add(88, 0, "unrestricted", Ordinary(), Permission("[need level]\n0\n"));
        f.Add(88, 1, "all", Ordinary(), Permission("[need level]\n17\n" + Quests("need quest", 501, 502)));
        f.Add(88, 2, "any", Ordinary(), Permission(Quests("need quest or", 503, 504)));
        f.Add(88, 3, "except", Ordinary(), Permission(Quests("except quest", 505, 506)));
        f.Add(88, 4, "closed", Ordinary(), Permission(Quests("except quest", 507, 508)));
        f.Add(88, 5, "off", Ordinary(), Permission(Quests("off quest", 509)));
        f.Add(88, 6, "progress", Ordinary(), Permission(Quests("in progress quest", 510)));
        // 混沌之门(97)：[off quest] 与记忆篇章同语义——任务完成后区域关闭，未完成则开放。
        f.Add(97, 0, "chaos", Ordinary(), Permission(Quests("off quest", 12422)));
        var routes = f.Parse();
        Check.True(routes.AllowsPosition(Character(0), Point(38, 0)), "No permission means level-zero unrestricted");
        Check.True(routes.AllowsPosition(Character(0), Point(88, 0)), "Explicit need level zero is valid");
        Check.True(!routes.AllowsPosition(Character(16, 501, 502), Point(88, 1)));
        Check.True(!routes.AllowsPosition(Character(17, 501), Point(88, 1)));
        Check.True(routes.AllowsPosition(Character(17, 501, 502), Point(88, 1)));
        Check.True(!routes.AllowsPosition(88, 1, 100, 100, 200), "Level-only API cannot establish completed quests");
        Check.True(!routes.AllowsPosition(Character(0), Point(88, 2)));
        foreach (ushort quest in new ushort[] { 503, 504 }) Check.True(routes.AllowsPosition(Character(0, quest), Point(88, 2)));
        Check.True(routes.AllowsPosition(Character(0), Point(88, 3)) && routes.AllowsPosition(Character(0), Point(88, 4)));
        foreach (var (area, quest) in new (ushort, ushort)[] { (3, 505), (3, 506), (4, 507), (4, 508) })
        {
            Check.True(!routes.AllowsPosition(Character(0, quest), Point(88, area)));
            var zero = Character(0, quest); zero = zero with { Gameplay = zero.Gameplay with { Quests = zero.Gameplay.Quests with { Cleared = zero.Gameplay.Quests.Cleared.SetItem(quest, 0) } } };
            Check.True(routes.AllowsPosition(zero, Point(88, area)), "Zero cleared value does not close an area");
        }
        var active = Character(100, 501);
        active = active with { Gameplay = active.Gameplay with { Quests = active.Gameplay.Quests with
        { Active = ImmutableDictionary<ushort, LocalActiveQuest>.Empty.Add(502, new("synthetic", [0], ImmutableHashSet<string>.Empty)) } } };
        Check.True(!routes.AllowsPosition(active, Point(88, 1)), "Active with zero remaining is not cleared");
        Check.True(!routes.AllowsPosition(Character(100, 509, 510), Point(88, 5)) && !routes.AllowsPosition(active, Point(88, 6)));
        Gap(routes, 88, 5, "off"); Gap(routes, 88, 6, "progress");
        // 97 的 off quest 不再记为 unsupported gap：12422 未完成时区域可进，完成后关闭。
        Check.True(routes.AllowsPosition(Character(0), Point(97, 0)), "Town 97 off quest keeps the area open before completion");
        Check.True(routes.AllowsPosition(Character(100, 12423), Point(97, 0)), "An unrelated cleared quest does not close town 97");
        Check.True(!routes.AllowsPosition(Character(100, 12422), Point(97, 0)), "Completed off quest closes town 97");
        Check.True(!routes.CatalogGaps.Any(g => g.Town == 97), "Town 97 off quest must not be reported as unsupported");
        return Task.CompletedTask;
    }

    private static Task DungeonSelectors()
    {
        var f = new CatalogFixture();
        foreach (var (town, area, gate) in new (ushort, ushort, int)[] { (38, 2, 2), (40, 7, 185), (88, 54, 202), (120, 3, 322) })
            f.Add(town, area, $"selector_{gate}", Ordinary(), Permission("[need level]\n17\n" + Quests("need quest", 501)), $"`[dungeon gate]` {gate}");
        f.Add(120, 4, "selector_missing_map", marker: "`[dungeon gate]` 203");
        f.Add(120, 5, "selector_negative", Ordinary(), marker: "`[dungeon gate]` -1");
        var routes = f.Parse();
        foreach (var (town, area, gate) in new (ushort, ushort, int)[] { (38, 2, 2), (40, 7, 185), (88, 54, 202), (120, 3, 322) })
        {
            Check.Equal((int?)gate, routes.DungeonGate(town, area));
            Check.True(routes.AllowsPosition(Character(17, 501), Point(town, area)));
            Check.True(!routes.AllowsPosition(Character(16, 501), Point(town, area)));
            Check.True(!routes.AllowsPosition(Character(100), Point(town, area)));
        }
        foreach (var (town, area) in new (ushort, ushort)[] { (38, 0), (120, 4), (120, 5), (120, 6), (121, 0) })
            Check.True(routes.DungeonGate(town, area) is null);
        return Task.CompletedTask;
    }

    private static Task RouteQualifications()
    {
        var f = new CatalogFixture();
        f.Add(88, 0, "gates", Ordinary("0 0 1 1 88 1\n" + Quests("quest condition", 601, 602),
            "0 0 1 1 88 2\n" + Quests("quest condition or", 603, 604),
            "0 0 1 1 88 3\n" + Quests("close quest condition", 605, 606),
            "0 0 1 1 88 4\n[check condition]\n99\n[/check condition]", "0 0 1 1 88 5",
            "0 0 1 1 88 6\n" + Quests("quest condition", 601, 602) + Quests("quest condition or", 603, 604) + Quests("close quest condition", 605, 606),
            "0 0 1 1 88 7\n[check condition]\n1\n[/check condition]"));
        for (ushort area = 1; area <= 7; area++) f.Add(88, area, "gate_target" + area, Ordinary());
        var routes = f.Parse(); var from = Point(88, 0);
        Check.True(!routes.AllowsTransition(Character(100, 601), from, Point(88, 1)));
        Check.True(routes.AllowsTransition(Character(0, 601, 602), from, Point(88, 1)));
        foreach (ushort quest in new ushort[] { 603, 604 }) Check.True(routes.AllowsTransition(Character(0, quest), from, Point(88, 2)));
        Check.True(!routes.AllowsTransition(Character(100), from, Point(88, 2)));
        Check.True(routes.AllowsTransition(Character(0), from, Point(88, 3)));
        foreach (ushort quest in new ushort[] { 605, 606 }) Check.True(!routes.AllowsTransition(Character(100, quest), from, Point(88, 3)));
        Check.True(!routes.AllowsTransition(Character(100, 601, 602, 603, 604, 605, 606), from, Point(88, 4)));
        Check.True(routes.AllowsTransition(Character(0), from, Point(88, 5)), "Unknown predicate isolates only its road");
        Check.True(routes.AllowsTransition(Character(0, 601, 602, 603), from, Point(88, 6)));
        foreach (var character in new[] { Character(100, 601, 603), Character(100, 601, 602), Character(100, 601, 602, 604, 605) })
            Check.True(!routes.AllowsTransition(character, from, Point(88, 6)), "AND, OR and close clauses compose on one road");
        Check.True(!routes.AllowsTransition(Character(100), from, Point(88, 7)), "Known check modes still require authoritative channel/scene state");
        Gap(routes, 88, 0, "gates");
        return Task.CompletedTask;
    }

    private static Task SharedRoom()
    {
        var f = new CatalogFixture();
        f.Maps[CatalogFixture.Path("seria_room")] = Ordinary("858 103 30 300 38 0 433 311 0 0 88 0 700 400 0 0 120 0 610 420 0 0 -1 -1");
        f.Add(88, 0, "room_source", Ordinary() + Animated(38, 1), Permission(Quests("need quest", 701)));
        f.Add(88, 7, "no_return", Ordinary() + Animated(38, 1));
        f.Add(120, 0, "ordinary_gate", Ordinary(), marker: "`[gate]` 474 234");
        var routes = f.Parse(); var outside = Point(88, 0, 711, 421, 7); var character = Character(100, 701) with { Town = 88, Area = 0 };
        Check.True(routes.IsRoom(38, 1) && !routes.IsRoom(120, 0) && !routes.IsRoom(88, 7));
        Check.Equal(Point(38, 1, 450, 234), routes.RoomEntryPoint);
        Check.Equal(routes.RoomEntryPoint, routes.RoomEntry(character));
        Check.True(routes.RoomEntry(character with { Gameplay = LocalGameplayProfile.Empty }) is null);
        Check.Equal(routes.RoomEntryPoint,routes.RoomEntry(character with { Town = 88, Area = 7 }));
        Check.Equal(routes.RoomEntryPoint,routes.RoomEntry(character with { Town = 120, Area = 0 }));
        foreach(var invalid in new[]{character with {Town=255},character with {X=32768},character with {Direction=8}})
            Check.True(routes.RoomEntry(invalid) is null,"Invalid saved positions cannot establish login regional context");
        Check.True(routes.AllowsTransition(character, outside, Point(38, 1, 873, 253)));
        Check.True(routes.AllowsTransition(character, Point(38, 1), outside));
        Check.True(!routes.AllowsTransition(character, Point(88, 7), Point(38, 1)));
        Check.Equal(Point(38, 0, 433, 311), routes.RoomExit(38, 1, 100));
        Check.True(routes.RoomExit(120, 0, 100) is null);
        return Task.CompletedTask;
    }

    private static Task CatalogIsolation()
    {
        var f = new CatalogFixture();
        f.Add(88, 0, "isolated", Ordinary("0 0 1 1 88 1", "0 0 1 1 88 2", "0 0 1 1 99 0",
            "0 0 -1 2 88 3", "0 0 1 1 256 0", "0 0 1 1 88 256", "0 0 1 1 88 4"));
        f.Add(88, 1, "readable", Ordinary()); f.Add(88, 2, "missing");
        f.Add(88, 3, "negative_extent", Ordinary()); f.Add(88, 4, "survivor", Ordinary());
        f.Add(120, 0, "conflict", Ordinary("0 0 1 1 88 1\n" + Quests("quest condition", 801),
            "10 10 1 1 88 1\n" + Quests("quest condition", 802), "0 0 1 1 88 4"));
        var routes = f.Parse(); var character = Character(100, 801, 802); var from = Point(88, 0);
        Check.Equal(8, routes.DeclaredAreaCount); Check.Equal(7, routes.Prepare());
        foreach (var target in new[] { Point(88, 2), Point(88, 3), Point(99, 0), Point(256, 0), Point(88, 256) })
            Check.True(!routes.AllowsTransition(character, from, target), "Missing or invalid declarations cannot grant roads");
        Check.True(!routes.AllowsPosition(character, Point(88, 2)) && !routes.AllowsPosition(character, Point(99, 0)));
        Check.True(routes.AllowsTransition(character, from, Point(88, 1)) && routes.AllowsTransition(character, from, Point(88, 4)));
        Check.True(!routes.AllowsTransition(character, Point(120, 0), Point(88, 1)), "Conflicting qualifications are never overwritten");
        Check.True(routes.AllowsTransition(character, Point(120, 0), Point(88, 4)));
        Gap(routes, 88, 2, "missing"); Gap(routes, 88, 0, "isolated"); Gap(routes, 120, 0, "conflict");
        return Task.CompletedTask;
    }

    private static Task CompletedPhases()
    {
        var f = new CatalogFixture();
        f.Add(120, 0, "base", Ordinary("0 0 1 1 120 1"), phases: ["phase0", "phase1", "phase2"]);
        for (ushort area = 1; area <= 6; area++) f.Add(120, area, "phase_target" + area,
            area == 5 ? Ordinary("0 0 1 1 120 6") : Ordinary());
        f.Maps[CatalogFixture.Path("phase0")] = Ordinary("0 0 1 1 120 2");
        f.Maps[CatalogFixture.Path("phase1")] = Ordinary("0 0 1 1 120 3");
        f.Maps[CatalogFixture.Path("phase2")] = Ordinary("0 0 1 1 120 4");
        f.Rules(120, Phase("completed quest", 900, 0) + Phase("completed quest", 100, 1)
            + Phase("completed quest", 500, 2) + Phase("completed quest", 950, -1));
        var routes = f.Parse(); var from = Point(120, 0);
        // native04f4c9ff compares each satisfied slot against the entry baseline
        // -1, not the previous selected slot: a later Index=-1 cannot replace0.
        foreach (var (character, allowedArea) in new[] { (Character(0), (ushort)1), (Character(0, 100), (ushort)3),
                     (Character(0, 500), (ushort)4), (Character(0, 100, 500, 900), (ushort)2),
                     (Character(0, 900, 950), (ushort)2), (Character(0, 950), (ushort)1) })
        {
            for (ushort area = 1; area <= 4; area++)
                Check.Equal(area == allowedArea, routes.AllowsTransition(character, from, Point(120, area)));
            Check.True(routes.AllowsTransition(character, Point(120, 5), Point(120, 6)), "An area without the selected slot uses its base map");
        }
        var zero = Character(0, 900); zero = zero with { Gameplay = zero.Gameplay with { Quests = zero.Gameplay.Quests with { Cleared = zero.Gameplay.Quests.Cleared.SetItem(900, 0) } } };
        Check.True(routes.AllowsTransition(zero, from, Point(120, 1)) && !routes.AllowsTransition(zero, from, Point(120, 2)));
        return Task.CompletedTask;
    }

    private static Task EventPhases()
    {
        var f = new CatalogFixture();
        f.Add(120, 0, "event_base", Ordinary("0 0 1 1 120 1", "0 0 1 1 120 2"), phases: ["event0", "event1", "confirmed"]);
        for (ushort area = 1; area <= 5; area++) f.Add(120, area, "event_target" + area, Ordinary());
        f.Maps[CatalogFixture.Path("event0")] = Ordinary("0 0 1 1 120 1", "0 0 1 1 120 3");
        f.Maps[CatalogFixture.Path("event1")] = Ordinary("0 0 1 1 120 1", "0 0 1 1 120 4");
        f.Maps[CatalogFixture.Path("confirmed")] = Ordinary("0 0 1 1 120 5");
        f.Rules(120, Phase("by event", 1, 0) + Phase("depend townarea event", 2, 1) + Phase("completed quest", 901, 2));
        var routes = f.Parse(); var from = Point(120, 0);
        Check.True(routes.AllowsTransition(Character(100), from, Point(120, 1)), "Stable road is common to base and every possible event phase");
        foreach (ushort area in new ushort[] { 2, 3, 4, 5 }) Check.True(!routes.AllowsTransition(Character(100), from, Point(120, area)));
        Check.True(routes.AllowsTransition(Character(100, 901), from, Point(120, 5)), "Confirmed completed-quest phase takes event precedence");
        Check.True(!routes.AllowsTransition(Character(100, 901), from, Point(120, 1)));
        Gap(routes, 120, 0, "event_base");
        f.Maps.Remove(CatalogFixture.Path("event1"));
        var missingPhase = f.Parse();
        Check.True(!missingPhase.AllowsTransition(Character(100), from, Point(120, 1)), "Unreadable possible phase cannot prove a stable road");
        Check.True(missingPhase.AllowsTransition(Character(100, 901), from, Point(120, 5)));
        Gap(missingPhase, 120, 0, "event1");
        return Task.CompletedTask;
    }

    // Reused by loopback tests; every edge and room source is explicit, including
    // a nonzero source area. Map rectangles do not constrain player coordinates.
    internal static LocalTownRoutes CatalogRoutes()
    {
        var f = new CatalogFixture();
        f.Maps[CatalogFixture.Path("outdoor")] = Ordinary("0 0 1 1 38 1", "0 0 1 1 40 3");
        f.Maps[CatalogFixture.Path("seria_room")] = Ordinary("858 103 30 300 38 0 433 311 0 0 40 3 501 211 0 0 40 7 770 240 0 0 115 54 812 347 0 0 115 0 600 400 0 0 -1 -1");
        f.Add(40, 3, "west_d", Ordinary("0 0 1 1 40 7", "0 0 1 1 38 0"), Permission("[need level]\n17\n" + Quests("need quest", 3159)));
        f.Add(40, 7, "sky_castle", Ordinary("0 0 1 1 40 3", "0 0 1 1 115 54") + Animated(38, 1),
            Permission("[need level]\n17\n" + Quests("need quest", 3161)), "`[dungeon gate]` 185");
        f.Add(115, 0, "high_gate", Ordinary("0 0 1 1 40 3"), marker: "`[gate]` 474 234");
        f.Add(115, 54, "high_source", Ordinary("0 0 1 1 40 7") + Animated(38, 1), Permission(Quests("need quest", 3161)));
        return f.Parse();
    }
    internal static LocalTownRoutes LoginRegionRoutes(bool lockedExit=false)
    {
        var f=new CatalogFixture();
        f.Maps[CatalogFixture.Path("seria_room")]=Ordinary("858 103 30 300 38 0 433 311 0 0 11 0 433 311 0 0 39 0 434 312 0 0 40 0 435 313 0 0 115 1 436 314 0 0 -1 -1");
        foreach(var (town,area) in new (ushort,ushort)[]{(11,2),(39,5),(40,4),(115,0),(11,0),(39,0),(40,0),(115,1)})
            f.Add(town,area,$"login-{town}-{area}",Ordinary());
        if(lockedExit)
        {
            f.Towns[38]=f.Towns[38].Replace("0 `map/synthetic/outdoor.map`", "0 `map/synthetic/outdoor.map`\n"+Permission("[need level]\n101\n"));
            f.Towns[11]=f.Towns[11].Replace("0 `map/synthetic/login-11-0.map`", "0 `map/synthetic/login-11-0.map`\n"+Permission("[need level]\n101\n"));
        }
        return f.Parse();
    }

    private static Task LoginReturns()
    {
        foreach(string anchors in new[]{"", "88 1 500 200 0 0 88 2 600 200 0 0", "88 2 600 200 0 0"})
        {
            var f=new CatalogFixture();
            f.Maps[CatalogFixture.Path("seria_room")]=Ordinary($"858 103 30 300 38 0 433 311 0 0 {anchors} -1 -1");
            f.Add(88,0,"origin",Ordinary());f.Add(88,1,"anchor1",Ordinary());
            f.Add(88,2,"anchor2",Ordinary(),Permission("[need level]\n100\n"));
            var actor=Character(anchors.Contains("88 1")?(byte)100:(byte)99) with {Town=88,Area=0};
            Check.Equal(new LocalTownPoint(38,0,433,311,5),f.Parse().LoginRoomReturnPoint(actor));
        }
        var routes=LoginRegionRoutes();
        Check.Equal<LocalTownPoint?>(null,routes.LoginRoomReturnPoint(Character(100) with {Town=38,Area=1}));
        Check.Equal<LocalTownPoint?>(null,routes.LoginRoomReturnPoint(Character(100) with {Town=255}));
        Check.Equal(new LocalTownPoint(11,2,32768,200,5),routes.LoginRoomReturnPoint(Character(100) with {Town=38,Area=1,RoomReturnPoint=new(11,2,32768,200,5)}));
        return Task.CompletedTask;
    }

    private const string CatalogWarpXui = """
        <ROOT><CONTROL>
        <CNButton ID="STR:TeleportBtn0" townIndex="NUM:38" areaIndex="NUM:5" requireLevel="NUM:60" clearQuest="NUM:0" townXPos="NUM:530" townYPos="NUM:237" townAreaWidth="NUM:200" townAreaHeight="NUM:80" />
        <CNButton ID="STR:TeleportBtn1" townIndex="NUM:40" areaIndex="NUM:4" requireLevel="NUM:50" clearQuest="NUM:0" townXPos="NUM:506" townYPos="NUM:268" townAreaWidth="NUM:200" townAreaHeight="NUM:80" />
        <CNButton ID="STR:TeleportBtn5" townIndex="NUM:76" areaIndex="NUM:0" requireLevel="NUM:95" clearQuest="NUM:12121" townXPos="NUM:1040" townYPos="NUM:320" townAreaWidth="NUM:20" townAreaHeight="NUM:20" />
        <CNButton ID="STR:TeleportBtn7" townIndex="NUM:125" areaIndex="NUM:0" requireLevel="NUM:100" clearQuest="NUM:8717" townXPos="NUM:500" townYPos="NUM:330" townAreaWidth="NUM:200" townAreaHeight="NUM:80" localizeType="STR:chn" />
        <CNButton ID="STR:TeleportBtn3" townIndex="NUM:39" areaIndex="NUM:2" requireLevel="NUM:40" clearQuest="NUM:0" townXPos="NUM:355" townYPos="NUM:204" townAreaWidth="NUM:200" townAreaHeight="NUM:80" />
        <CNButton ID="STR:TeleportBtn2" townIndex="NUM:39" areaIndex="NUM:0" requireLevel="NUM:23" clearQuest="NUM:10100" townXPos="NUM:1737" townYPos="NUM:245" townAreaWidth="NUM:200" townAreaHeight="NUM:80" />
        <CNButton ID="STR:TeleportBtn4" townIndex="NUM:38" areaIndex="NUM:0" requireLevel="NUM:0" clearQuest="NUM:0" townXPos="NUM:570" townYPos="NUM:172" townAreaWidth="NUM:200" townAreaHeight="NUM:80" />
        <CNButton ID="STR:TeleportBtn6" townIndex="NUM:117" areaIndex="NUM:1" requireLevel="NUM:0" clearQuest="NUM:8927" townXPos="NUM:758" townYPos="NUM:228" townAreaWidth="NUM:200" townAreaHeight="NUM:80" localizeType="STR:chn" />
        </CONTROL></ROOT>
        """;

    internal static LocalTownRoutes CatalogWarpRoutes(bool menu = true)
    {
        var f = new CatalogFixture();
        f.Maps[CatalogFixture.Path("seria_room")] = Ordinary("858 103 30 300 38 0 433 311 0 0 39 0 1769 269 0 0 115 54 812 347 0 0 115 0 600 400 0 0 -1 -1")
            + "[town movable area with animation]\n[movable area]\n[area]\n363 327 150 40\n[is seria room warp]\n1\n[/movable area]\n[/town movable area with animation]\n";
        f.Add(39, 0, "menu_hendon", Ordinary() + Animated(38, 1),
            Permission("[need level]\n17\n" + Quests("need quest", 3156) + Quests("need quest or", 8101, 8102)));
        f.Add(39, 2, "menu_moonlight", Ordinary(), Permission("[need level]\n17\n" + Quests("need quest", 3156)));
        f.Add(115, 54, "menu_origin", Ordinary() + Animated(38, 1), Permission("[need level]\n17\n" + Quests("need quest", 3161)));
        f.Add(117, 0, "menu_teaching_gate", Ordinary(), marker: "`[gate]` 474 234");
        f.Add(117, 1, "menu_teaching", Ordinary("340 341 100 50 117 2", "1045 163 50 100 38 1"), Permission("[need level]\n17\n"));
        f.Add(117, 2, "menu_teaching_inner", Ordinary("0 0 1 1 117 1"), Permission("[need level]\n17\n"));
        f.Add(117, 3, "menu_teaching_dungeon", Ordinary(), Permission("[need level]\n95\n"), "`[dungeon gate]` 202");
        f.Add(38, 5, "menu_death_valley", Ordinary(), Permission("[need level]\n1\n"+Quests("need quest",3280)));
        f.Add(40, 4, "menu_harbor", Ordinary(), Permission("[need level]\n24\n"+Quests("need quest",3194)));
        f.Add(76, 0, "menu_airship", Ordinary(), Permission("[need level]\n95\n"+Quests("need quest",12121)));
        f.Add(125, 0, "menu_miang", Ordinary(), Permission("[need level]\n100\n"+Quests("need quest",8717)));
        return f.Parse(menu ? CatalogWarpXui : null);
    }

    private static Task CatalogMenuQualifications()
    {
        var routes = CatalogWarpRoutes(); var source = Point(38, 1, 866, 228); var hendon = Point(39, 0, 1769, 269);
        var actor = Character(23, 3156, 10100, 8927, 8101);
        Check.True(routes.AllowsSeriaWarp(actor, source, hendon, 5));
        Check.True(routes.AllowsSeriaWarp(Character(23, 3156, 10100, 8927, 8102), source, hendon, 5));
        foreach (var denied in new[] { Character(23, 10100, 8927, 8101), Character(23, 3156, 10100, 8927), Character(22, 3156, 10100, 8927, 8101) })
            Check.True(!routes.AllowsSeriaWarp(denied, source, hendon, 5), "Catalog target AND/OR and menu level all remain required");
        Check.True(routes.AllowsTransition(Character(22, 3156, 8101), source, hendon), "Ordinary room return does not require menu level or menu quest");
        Check.True(!CatalogWarpRoutes(menu: false).AllowsSeriaWarp(actor, source, hendon, 5), "An ordinary room return cannot supply missing XUI menu authority");
        var wuling = Point(117, 1, 898, 255);
        Check.True(routes.AllowsSeriaWarp(actor, source, wuling, 5));
        Check.True(!routes.AllowsTransition(actor, source, wuling) && !routes.AllowsSeriaWarp(actor, source, wuling, 0));
        Check.True(!routes.AllowsSeriaWarp(actor, source, Point(38, 0, 598, 241), 5));
        Check.True(routes.AllowsSeriaWarp(actor, source, Point(38, 0, 598, 241), 6));
        Check.True(routes.AllowsPosition(Character(17), Point(117, 2)) && routes.AllowsTransition(Character(17), wuling, Point(117, 2)), "All declared teaching areas keep their own ordinary graph");
        Check.True(routes.AllowsTransition(actor, wuling, source));
        Check.Equal(routes.RoomEntryPoint, routes.RoomEntry(actor with { Town = 117, Area = 1 }));
        Check.True(!routes.RecordsRoomReturnFrom(117, 1) && routes.RecordsRoomReturnFrom(115, 54));
        var moonlightActor = Character(40, 3156);
        var moonlight = Point(39, 2, 355, 204);
        foreach (var allowed in new[] { moonlight, Point(39, 2, 554, 283), Point(39, 2, 499, 209) })
            Check.True(routes.AllowsSeriaWarp(moonlightActor, source, allowed, 5));
        foreach (var denied in new[] { Character(39, 3156), Character(40), Character(40, 10100) })
            Check.True(!routes.AllowsSeriaWarp(denied, source, moonlight, 5), "Moonlight needs menu level40 and target quest3156");
        foreach (var outside in new[] { Point(39, 2, 354, 204), Point(39, 2, 355, 203), Point(39, 2, 555, 204), Point(39, 2, 355, 284) })
            Check.True(!routes.AllowsSeriaWarp(moonlightActor, source, outside, 5));
        Check.True(!routes.AllowsSeriaWarp(moonlightActor, source, moonlight, 6));
        Check.True(!routes.AllowsSeriaWarp(moonlightActor, Point(38, 0), moonlight, 5));
        Check.True(!routes.AllowsTransition(moonlightActor, source, moonlight), "Menu does not create an ordinary road");
        return Task.CompletedTask;
    }

    // Called by the existing full-resource case after its single owner prepares
    // the catalog; no second production PVF load is hidden inside this helper.
    internal static Task ValidateActualResources(LocalTownRoutes routes)
    {
        Check.Equal(95, routes.TownCount); Check.Equal(473, routes.DeclaredAreaCount); Check.Equal(468, routes.Prepare());
        // 518 ordinary route maps plus the shared gate floor and five display-only maps.
        Check.Equal(624, routes.ResourceProbes.Length);
        foreach(ushort quest in new ushort[]{12353,12363})
        {
            var resident=Character(100,quest) with {Town=92,Area=0,X=800,Y=169};
            Check.True(routes.AllowsTransition(resident,LocalTownRules.Point(resident),routes.RoomEntryPoint));
            Check.Equal(new LocalTownPoint(92,0,811,180,5),LocalTownRules.RoomOrigin(resident,routes));
            Check.True(!routes.AllowsTransition(resident with {Level=99},LocalTownRules.Point(resident),routes.RoomEntryPoint));
        }
        Check.True(!routes.AllowsTransition(Character(100),Point(92,0),routes.RoomEntryPoint));
        CheckMiangTransfer(routes);
        CheckNormalRaidTransfer(routes);
        var maps=routes.ResourceProbes.Where(probe=>probe.Path.EndsWith(".map",StringComparison.OrdinalIgnoreCase)).ToArray();
        static bool Display(string path)=>path.Equals("map/common/(r)gate_seria.map",StringComparison.OrdinalIgnoreCase)
            ||path.StartsWith("CommonMap/Town/210527_OzmaRaid/",StringComparison.OrdinalIgnoreCase)
            ||path.EndsWith("/(r)Gate_dnfaos.map",StringComparison.OrdinalIgnoreCase)
            ||path.EndsWith("/DecisionsUntoDestiny2.map",StringComparison.OrdinalIgnoreCase);
        Check.Equal(518,maps.Count(p=>!Display(p.Path)));
        Check.Equal(6,maps.Count(p=>Display(p.Path)));
        Check.Equal(95, routes.ResourceProbes.Count(probe => probe.Path.EndsWith(".twn", StringComparison.OrdinalIgnoreCase)));
        Check.True(routes.DeclaredRouteCount > 800, "Whole catalog retains ordinary, animated and phase declarations");
        var character = Character(100, 3156, 3159, 3161, 3223, 3248, 3280, 3616, 3194, 3332);
        foreach(var (town,area) in new (ushort,ushort)[]{(11,2),(39,5),(40,4)})
            Check.Equal(new LocalTownPoint(town,0,433,311,5),routes.LoginRoomReturnPoint(character with {Town=town,Area=area,X=734,Y=251,Direction=7}));
        int loginAreas=0;var loginTowns=new HashSet<ushort>();
        for(ushort town=0;town<256;town++)for(ushort area=0;area<256;area++)
        {
            var saved=character with {Town=town,Area=area,X=734,Y=251,Direction=7};
            if(!routes.AllowsPosition(saved,new(town,area,saved.X,saved.Y,saved.Direction)))continue;
            Check.Equal(routes.RoomEntryPoint,routes.RoomEntry(saved));loginAreas++;loginTowns.Add(town);
        }
        Check.True(loginAreas>100&&loginTowns.Count>30,"Real PVF login policy must cover the qualified town catalog beyond room-door areas");
        foreach (var (from, to) in new[] { (Point(40, 3), Point(40, 7)), (Point(40, 7), Point(40, 3)),
                     (Point(39, 0), Point(41, 3)), (Point(42, 0), Point(42, 1)), (Point(42, 1), Point(42, 0)),
                     (Point(43, 0), Point(43, 1)), (Point(43, 1), Point(43, 0)) })
            Check.True(routes.AllowsTransition(character, from, to), $"Actual declared road {from.Town}/{from.Area}->{to.Town}/{to.Area}");
        Check.True(!routes.AllowsTransition(Character(100, 3156, 3159), Point(40, 3), Point(40, 7)), "Sky Castle requires completed 3161");
        Check.True(!routes.AllowsTransition(Character(16, 3159, 3161), Point(40, 3), Point(40, 7)));
        Check.True(!routes.AllowsTransition(character, Point(42, 0), Point(43, 0)), "An absent cross-town link is not inferred");
        foreach (var (town, area) in new (ushort, ushort)[] { (98, 0), (98, 1), (98, 2), (119, 0), (135, 0) })
        {
            Check.True(!routes.AllowsPosition(character, Point(town, area)));
            Check.True(routes.CatalogGaps.Any(gap => gap.Town == town && gap.Area == area && !string.IsNullOrWhiteSpace(gap.Reason)));
        }
        Check.True(!routes.AllowsTransition(character, Point(119, 1), Point(119, 0)));
        Check.True(!routes.AllowsPosition(character, Point(255, 0)));
        foreach (var gate in new[] { Point(4, 0), Point(42, 0), Point(115, 0) }) Check.True(!routes.IsRoom(gate.Town, gate.Area));
        File.WriteAllText(System.IO.Path.Combine(Program.Work, "actual-town-catalog.json"), JsonSerializer.Serialize(new
        {
            Mode = "ActualReadonlyTownCatalog", Program.Build, routes.TownCount, routes.DeclaredAreaCount,
            PreparedBaseAreas = routes.Prepare(), routes.DeclaredRouteCount, ReadMapCount = 507,LoginAreas=loginAreas,LoginTowns=loginTowns.Count,
            routes.ResourceProbes, routes.CatalogGaps, ClientUI = "NOT_OBSERVED", Collision = "NOT_OBSERVED"
        }, new JsonSerializerOptions { WriteIndented = true }));
        return Task.CompletedTask;
    }
}
