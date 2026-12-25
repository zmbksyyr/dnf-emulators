using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace FreshRoot;

// 阶段 A 适配：未接入副本的布局与房间直接从客户端 Script.pvf 生成：
// 扫描 list/dungeon.lst + dgn 的 [maze info]/[map specification]/[quest connection]/
// [start map]/[boss map]/[basis level]，并用 list/map.lst 解析 .map 的 [monster]/[ai character]。
// 仅处理没有原生/特殊注册房间的副本；PVF 不可用时自动退化为空数据，不阻塞启动。
public static class AutogenDungeons
{
    public sealed record RoomRef(uint Id, byte X, byte Y);
    public sealed record Layout(uint Dungeon, uint Quest, byte Maze, uint First, uint Boss, uint Target, int Basis, RoomRef[] Rooms);
    public sealed record RoomData(uint Id, byte X, byte Y, long[][] Monsters, int[] Enemies, Dictionary<int, int> Teams);
    private sealed record CachePayload(string Report, Layout[] Layouts, RoomData[] Rooms);

    private sealed class RoomSpec
    {
        public List<uint> Maps = new();
        public uint Map;
        public byte X, Y;
        public bool Boss;
    }

    private sealed class MazeInfo
    {
        public int Index;
        public List<int> Quests = new();
        public bool HasQuestBlock;
        public List<RoomSpec> Specs = new();
        public double[] StartMap = Array.Empty<double>();
        public double[] BossMap = Array.Empty<double>();
    }

    private sealed class MonsterRow
    {
        public uint Code;
        public int G2, G3, Wire;
        public bool Blocks;
    }

    private sealed class AiRow
    {
        public uint Code;
        public int Wire;
        public bool Enemy;
    }

    private sealed class MapData
    {
        public List<MonsterRow> Monsters = new();
        public List<AiRow> Ai = new();
        public bool HasBoss;
    }

    private sealed record ValidMaze(MazeInfo Maze, List<RoomSpec> Ordered, List<RoomData> Data, uint First, uint Boss);

    private sealed class BuiltData
    {
        public Layout[] Layouts = Array.Empty<Layout>();
        public Dictionary<uint, Layout> Generic = new();
        public Dictionary<uint, Layout> Quest = new();
        public Dictionary<uint, int> Basis = new();
        public Dictionary<uint, RoomData> Rooms = new();
        public string Report = "";
    }

    private static Lazy<BuiltData> Data = new(Build, true);
    private static string _lastBuildReport = "";
    public const int CacheSchemaVersion = 2;

    public static string BuildReport => Data.Value.Report;
    public static string Warmup() => Data.Value.Report;
    public static void ResetForTests() => Data = new Lazy<BuiltData>(Build, true);
    public static int LayoutCount => Data.Value.Layouts.Length;
    public static int RoomCount => Data.Value.Rooms.Count;

    public static bool TryGeneric(uint dungeon, out Layout layout) => Data.Value.Generic.TryGetValue(dungeon, out layout!);
    public static uint[] Rooms(uint dungeon) => Data.Value.Generic.TryGetValue(dungeon, out var l) ? l.Rooms.Select(r => r.Id).ToArray() : Array.Empty<uint>();

    public static bool TryRoomAt(uint dungeon, byte x, byte y, out uint mapId, out int index)
    {
        mapId = 0;
        index = -1;
        if (!Data.Value.Generic.TryGetValue(dungeon, out var l)) return false;
        for (int i = 0; i < l.Rooms.Length; i++)
            if (l.Rooms[i].X == x && l.Rooms[i].Y == y) { mapId = l.Rooms[i].Id; index = i; return true; }
        return false;
    }

    public static bool TryRoomCoords(uint dungeon, int roomIndex, out byte x, out byte y)
    {
        x = 0;
        y = 0;
        if (!Data.Value.Generic.TryGetValue(dungeon, out var l) || roomIndex < 0 || roomIndex >= l.Rooms.Length) return false;
        x = l.Rooms[roomIndex].X;
        y = l.Rooms[roomIndex].Y;
        return true;
    }

    // 同一地图在同一迷宫占多个格子时，切到另一个格子的房间需要重置该地图的击杀记录以重新刷怪。
    public static bool MapRepeats(uint dungeon, int fromIndex, int toIndex, uint mapId)
    {
        if (fromIndex == toIndex) return false;
        if (!Data.Value.Generic.TryGetValue(dungeon, out var l)) return false;
        int count = 0;
        foreach (var r in l.Rooms) if (r.Id == mapId) count++;
        return count > 1;
    }

    public static bool TryBossCoords(uint dungeon, out byte x, out byte y)
    {
        x = 0;
        y = 0;
        if (!Data.Value.Generic.TryGetValue(dungeon, out var l) || l.Boss == 0) return false;
        foreach (var r in l.Rooms)
            if (r.Id == l.Boss) { x = r.X; y = r.Y; return true; }
        return false;
    }

    public static bool TryBasis(uint dungeon, out int basis) => Data.Value.Basis.TryGetValue(dungeon, out basis);
    public static bool TryGetRoom(uint mapId, out RoomData room) => Data.Value.Rooms.TryGetValue(mapId, out room!);
    public static IReadOnlyList<Layout> AllLayouts => Data.Value.Layouts;
    public static IReadOnlyDictionary<uint, RoomData> AllRooms => Data.Value.Rooms;
    public static Layout[] StoryLayouts => Data.Value.Layouts.Where(l => l.Quest != 0).ToArray();

    private static BuiltData Build()
    {
        CachePayload? payload = PvfModuleCache.LoadOrBuild<CachePayload>("dungeon-autogen", CacheSchemaVersion, BuildFromPvf);
        if (payload == null)
        {
            // Only quest destinations absent from the packaged room tables.
            using var raw=typeof(AutogenDungeons).Assembly.GetManifestResourceStream("FreshRoot.quest-dungeons.json.gz")!;
            using var gz=new System.IO.Compression.GZipStream(raw,System.IO.Compression.CompressionMode.Decompress);
            payload=System.Text.Json.JsonSerializer.Deserialize<CachePayload>(gz)!;
        }
        return Rehydrate(payload);
    }

    private static BuiltData Rehydrate(CachePayload p)
    {
        var built = new BuiltData
        {
            Layouts = p.Layouts ?? Array.Empty<Layout>(),
            Report = p.Report ?? ""
        };
        foreach (var l in built.Layouts)
        {
            if (!built.Basis.ContainsKey(l.Dungeon)) built.Basis[l.Dungeon] = l.Basis;
            if (l.Quest == 0) built.Generic.TryAdd(l.Dungeon, l);
            else built.Quest.TryAdd(l.Quest, l);
        }
        if (p.Rooms != null)
            foreach (var r in p.Rooms)
                built.Rooms[r.Id] = r;
        return built;
    }

    private static CachePayload? BuildFromPvf()
    {
        var built = new BuiltData();
        try
        {
            if (!PvfResources.Available || !PvfResources.TryGetList("list/dungeon.lst", out var dungeons))
            {
                _lastBuildReport = "pvf unavailable";
                return null;
            }
            if (!PvfResources.TryGetList("list/map.lst", out var maps))
            {
                _lastBuildReport = "list/map.lst missing";
                return null;
            }
            var mapCache = new Dictionary<uint, MapData?>();
            MapData? GetMap(uint mapId)
            {
                if (mapCache.TryGetValue(mapId, out var cached)) return cached;
                MapData? md = null;
                if (maps.TryGetValue(mapId, out string? mapPath) && PvfResources.TryRead(mapPath, out string? mapText))
                    md = ParseMap(mapText);
                mapCache[mapId] = md;
                return md;
            }

            var takenQuest = new HashSet<uint>(SirocoQuestChain.ExistingQuestIds.Value);
            var existingLayoutDungeons = SirocoQuestChain.ExistingLayoutDungeons.Value;
            var roomData = new Dictionary<uint, RoomData>();
            var layouts = new List<Layout>();
            int targets = 0, dgnOk = 0, skippedQuests = 0, failures = 0;
            foreach (var kv in dungeons.OrderBy(x => x.Key))
            {
                uint id = kv.Key;
                string path = kv.Value;
                if (id == 7115u) continue; // 教程副本由 TutorialCatalog 专用数据驱动
                if (Packets.HasNativeDungeonRooms(id)) continue;
                if (existingLayoutDungeons.Contains(id)) continue;
                targets++;
                if (!PvfResources.TryRead(path, out string dgn) || string.IsNullOrWhiteSpace(dgn)) { failures++; continue; }
                dgnOk++;
                int basis = (int)Num(dgn, "basis level", 0);
                if (basis <= 0) basis = (int)Num(dgn, "minimum required level", 1);
                if (basis <= 0) basis = 1;

                var blocks = Regex.Split(dgn, "(?im)^\\[maze info\\]\\s*$").Skip(1).ToArray();
                var mazes = new List<MazeInfo>();
                for (int mi = 0; mi < blocks.Length; mi++)
                {
                    string block = blocks[mi];
                    var mz = new MazeInfo { Index = mi };
                    mz.HasQuestBlock = Regex.IsMatch(block, "(?i)\\[quest connection\\]");
                    var qc = Nums(Section(block, "quest connection"));
                    for (int i = 1; i < qc.Length; i += 2)
                        if (qc[i] > 0) mz.Quests.Add((int)qc[i]);
                    mz.StartMap = Nums(Section(block, "start map"));
                    mz.BossMap = Nums(Section(block, "boss map"));
                    string specText = Section(block, "map specification");
                    // Forgotten Land defines the witch manor in a second block of
                    // the same maze. Its rooms use separate grid positions.
                    if(id==4000)
                        specText=string.Join(" ",Regex.Matches(block,@"(?is)\[map specification\](.*?)\[/map specification\]")
                            .Select(match=>match.Groups[1].Value));
                    var tags = Regex.Matches(specText, "`(map|boss)`");
                    for (int ti = 0; ti < tags.Count; ti++)
                    {
                        int start = tags[ti].Index + tags[ti].Length;
                        int end = ti + 1 < tags.Count ? tags[ti + 1].Index : specText.Length;
                        string seg = specText.Substring(start, end - start);
                        var ns = new List<uint>();
                        foreach (Match nm in Regex.Matches(seg, "\\d+"))
                            if (uint.TryParse(nm.Value, out uint v)) ns.Add(v);
                        if (ns.Count < 3) continue;
                        int x = (int)ns[0], y = (int)ns[1];
                        if (x < 0 || y < 0 || x > 255 || y > 255) continue;
                        var sp = new RoomSpec { X = (byte)x, Y = (byte)y, Boss = tags[ti].Groups[1].Value == "boss" };
                        for (int k = 2; k < ns.Count; k++) sp.Maps.Add(ns[k]);
                        mz.Specs.Add(sp);
                    }
                    var kept = new List<RoomSpec>();
                    var seenXY = new HashSet<(int, int)>();
                    foreach (var sp in mz.Specs)
                    {
                        if (seenXY.Contains(((int)sp.X, (int)sp.Y)))
                        {
                            if (mz.BossMap.Length >= 2 && mz.BossMap[0] == sp.X && mz.BossMap[1] == sp.Y)
                            {
                                int old = kept.FindIndex(k => k.X == sp.X && k.Y == sp.Y);
                                if (old >= 0) kept[old] = sp;
                            }
                            continue;
                        }
                        seenXY.Add(((int)sp.X, (int)sp.Y));
                        kept.Add(sp);
                    }
                    mz.Specs = kept;
                    if (kept.Count > 0) mazes.Add(mz);
                }
                if (mazes.Count == 0) { failures++; continue; }

                var valid = new List<ValidMaze>();
                foreach (var mz in mazes)
                {
                    bool ok = true;
                    var staged = new List<RoomData>();
                    var localCoords = new Dictionary<uint, (byte X, byte Y)>();
                    for (int si = 0; si < mz.Specs.Count && ok; si++)
                    {
                        var sp = mz.Specs[si];
                        uint chosen = 0;
                        MapData? md = null;
                        bool found = false;
                        for (int pass = 0; pass < 2 && !found; pass++)
                        {
                            foreach (uint cand in sp.Maps)
                            {
                                var cm = GetMap(cand);
                                if (cm == null) continue;
                                // 优先同一迷宫内未出现过的地图 ID；只有一个候选时允许同地图占多个格子
                                if (pass == 0 && localCoords.ContainsKey(cand)) continue;
                                chosen = cand;
                                md = cm;
                                found = true;
                                break;
                            }
                        }
                        if (!found) { ok = false; break; }
                        sp.Map = chosen;
                        localCoords[chosen] = (sp.X, sp.Y);
                        int actor = 402;
                        var mons = new List<long[]>();
                        var enemies = new List<int>();
                        foreach (var mr in md!.Monsters)
                        {
                            int lvl = mr.G3 + (mr.G2 != 0 ? basis : 0);
                            if (lvl <= 0) lvl = Math.Max(1, basis);
                            mons.Add(new long[] { actor, mr.Code, lvl, mr.Wire, 0, 255 });
                            if (mr.Blocks) enemies.Add(actor);
                            actor++;
                        }
                        foreach (var a in md.Ai)
                        {
                            int lvl = Math.Max(1, basis);
                            mons.Add(new long[] { actor, a.Code, lvl, a.Wire, 0, 255 });
                            if (a.Enemy) enemies.Add(actor);
                            actor++;
                        }
                        staged.Add(new RoomData(chosen, sp.X, sp.Y, mons.ToArray(), enemies.ToArray(), new Dictionary<int, int>()));
                    }
                    if (!ok) continue;

                    int sti = 0, bi = -1;
                    if (mz.StartMap.Length >= 2)
                    {
                        sti = mz.Specs.FindIndex(s => s.X == mz.StartMap[0] && s.Y == mz.StartMap[1]);
                        if (sti < 0) sti = 0;
                    }
                    int bossFallback = -1;
                    if (mz.BossMap.Length >= 2)
                    {
                        bi = mz.Specs.FindIndex(s => s.X == mz.BossMap[0] && s.Y == mz.BossMap[1]);
                        bossFallback = bi;
                    }
                    if (bi >= 0)
                    {
                        var mdB = GetMap(mz.Specs[bi].Map);
                        bool usable = mdB != null && (mdB.HasBoss || mdB.Monsters.Any(m => m.Blocks) || mdB.Ai.Any(a => a.Enemy));
                        if (!usable) bi = -1;
                    }
                    if (bi < 0)
                    {
                        for (int k = mz.Specs.Count - 1; k >= 0; k--)
                        {
                            var md = GetMap(mz.Specs[k].Map);
                            if (md != null && md.HasBoss) { bi = k; break; }
                        }
                    }
                    if (bi < 0)
                    {
                        for (int k = mz.Specs.Count - 1; k >= 0; k--)
                        {
                            var md = GetMap(mz.Specs[k].Map);
                            if (md != null && (md.Monsters.Any(m => m.Blocks) || md.Ai.Any(a => a.Enemy))) { bi = k; break; }
                        }
                    }
                    if (bi < 0) bi = bossFallback >= 0 ? bossFallback : mz.Specs.Count - 1;

                    var order = Enumerable.Range(0, mz.Specs.Count).Where(k => k != sti).Prepend(sti).ToArray();
                    var ordered = order.Select(k => mz.Specs[k]).ToList();
                    var data = order.Select(k => staged[k]).ToList();
                    valid.Add(new ValidMaze(mz, ordered, data, mz.Specs[sti].Map, mz.Specs[bi].Map));
                }
                if (valid.Count == 0) { failures++; continue; }

                var chosenLayouts = new List<(MazeInfo Mz, List<RoomSpec> Ordered, List<RoomData> Data, uint First, uint Boss, uint Quest)>();
                var def = valid.FirstOrDefault(v => !v.Maze.HasQuestBlock) ?? valid[0];
                chosenLayouts.Add((def.Maze, def.Ordered, def.Data, def.First, def.Boss, 0u));
                foreach (var v in valid)
                {
                    foreach (int q in v.Maze.Quests)
                    {
                        if (q <= 0) continue;
                        if (takenQuest.Contains((uint)q)) { skippedQuests++; continue; }
                        takenQuest.Add((uint)q);
                        chosenLayouts.Add((v.Maze, v.Ordered, v.Data, v.First, v.Boss, (uint)q));
                    }
                }
                foreach (var c in chosenLayouts)
                {
                    for (int k = 0; k < c.Ordered.Count; k++)
                    {
                        uint mapId = c.Ordered[k].Map;
                        if (Packets.HasCuratedRoom(mapId)) continue;
                        roomData.TryAdd(mapId, c.Data[k]);
                    }
                }
                foreach (var c in chosenLayouts)
                {
                    var refs = c.Ordered.Select(sp => new RoomRef(sp.Map, sp.X, sp.Y)).ToArray();
                    var lay = new Layout(id, c.Quest, (byte)c.Mz.Index, c.First, c.Boss, c.Boss, basis, refs);
                    layouts.Add(lay);
                    if (c.Quest == 0) built.Generic.TryAdd(id, lay);
                    else built.Quest.TryAdd(c.Quest, lay);
                    built.Basis.TryAdd(id, basis);
                }
            }
            string report = $"targets={targets} dgnOk={dgnOk} layouts={layouts.Count} generic={layouts.Count(l => l.Quest == 0)} quest={layouts.Count(l => l.Quest != 0)} skippedQuests={skippedQuests} rooms={roomData.Count} failures={failures}";
            _lastBuildReport = report;
            return new CachePayload(report, layouts.ToArray(), roomData.Values.ToArray());
        }
        catch (Exception ex)
        {
            _lastBuildReport = "build-failed: " + ex.Message;
            return null;
        }
    }

    private static string Section(string text, string tag)
    {
        var m = Regex.Match(text, "(?im)^\\[" + Regex.Escape(tag) + "\\]\\s*$");
        if (!m.Success) return "";
        string rest = text.Substring(m.Index + m.Length);
        var end = Regex.Match(rest, "(?im)^\\[/" + Regex.Escape(tag) + "\\]\\s*$");
        if (end.Success) return rest.Substring(0, end.Index);
        var next = Regex.Match(rest, "(?im)^\\[[^/\\]][^\\]]*\\]\\s*$");
        return next.Success ? rest.Substring(0, next.Index) : rest;
    }

    private static double[] Nums(string text)
    {
        var list = new List<double>();
        foreach (Match m in Regex.Matches(text, @"-?\d+(?:\.\d+)?"))
            if (double.TryParse(m.Value, out var v)) list.Add(v);
        return list.ToArray();
    }

    private static double Num(string text, string tag, double dflt)
    {
        var n = Nums(Section(text, tag));
        return n.Length > 0 ? n[0] : dflt;
    }

    private static MapData ParseMap(string s)
    {
        var md = new MapData();
        string mon = Section(s, "monster");
        var teams = Nums(Section(s, "monster team"));
        int idx = 0;
        foreach (Match m in Regex.Matches(mon, "(\\d+)\\s+(\\d+)\\s+(-?\\d+)\\s+(-?\\d+)\\s+(-?\\d+)\\s+(-?\\d+)\\s+(\\d+)\\s+(\\d+)\\s+((?:`[^`]*`\\s*)+)"))
        {
            string attrs = m.Groups[9].Value.ToLowerInvariant();
            int wire = attrs.Contains("[boss]") ? 3 : (attrs.Contains("[super champion]") ? 2 : (attrs.Contains("[champion]") ? 1 : 0));
            bool blocks = teams.Length <= idx || teams[idx] != 0.0;
            md.Monsters.Add(new MonsterRow
            {
                Code = uint.Parse(m.Groups[1].Value),
                G2 = int.Parse(m.Groups[2].Value),
                G3 = int.Parse(m.Groups[3].Value),
                Wire = wire,
                Blocks = blocks
            });
            if (wire == 3) md.HasBoss = true;
            idx++;
        }
        string ai = Section(s, "ai character");
        foreach (Match m in Regex.Matches(ai, "(\\d+)\\s+(-?\\d+)\\s+(-?\\d+)\\s+(-?\\d+)\\s+`\\[([^\\]]+)\\]`\\s+`\\[([^\\]]+)\\]`\\s+(\\d+)\\s+(\\d+)"))
        {
            string fac = m.Groups[5].Value.Trim().ToLowerInvariant();
            string role = m.Groups[6].Value.Trim().ToLowerInvariant();
            int wire = role switch { "normal" => 0, "champion" => 1, "super champion" => 2, "superchampion" => 2, "boss" => 3, _ => -1 };
            if (wire < 0) continue;
            md.Ai.Add(new AiRow { Code = uint.Parse(m.Groups[1].Value), Wire = wire + 5, Enemy = fac == "monster" });
            if (fac == "monster" && wire == 3) md.HasBoss = true;
        }
        return md;
    }
}
