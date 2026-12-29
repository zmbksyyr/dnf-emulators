using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 旧版外传序章（<c>dungeon/tutorial/*.dgn</c>）的房间目录。
/// <para>
/// 这些 dgn 与 <c>map/cataclysm/newtutorial/</c> 那套结构不同：
/// <list type="bullet">
/// <item>房间地图不按数字编号落库，而是 <c>map/tutorial_timegate/61008(1,0)_normal.map</c> 这种“名字(x,y)_种类.map”；</item>
/// <item>有几份 dgn 的 <c>[map specification]</c> 不写起始格（<c>tutorial_timegate.dgn</c> 的 [start map] = 0,0，spec 只从 1,0 开始），
/// 起始房间只在磁盘上以 <c>61007(0,0)_start.map</c> 存在，所以 <see cref="PvfTutorialCatalog.Route"/> 会以
/// “Missing start/boss cell” 直接失败；</item>
/// <item><c>tutorial_knight.dgn</c> / <c>actionserver_tutorial*.dgn</c> 的地图名里连编号都没有（<c>tutorial(0,1)_start.map</c>），
/// 编号只能取自 dgn 的 spec；</item>
/// <item>还有几份（<c>tutorial.dgn</c> = 10000）连地图都不在归档里。</item>
/// </list>
/// 因此这里不复用 Route/门格行走，而是按 dgn 的 <c>[map specification]</c> 作者顺序取房间，
/// 起始格缺失时用同目录同坐标的 <c>*_start.map</c> 补成 0 号房间，
/// 每个房间都用地图自身的 <c>[dungeon]</c> 反过来校验（防止跨序章串图）。
/// </para>
/// <para>
/// dungeon id 有两个来源：<c>list/dungeon.lst</c>（权威，但本版 PVF 缺 10003/10004/7513/7514 四条），
/// 以及归档里的 dgn 文件本身。未登记的那几份靠“孤儿地图 dungeon id”反推：
/// <list type="number">
/// <item>先从地图文件的 <c>[dungeon]</c> 收集所有不在 dungeon.lst 里的 id（孤儿）；</item>
/// <item>再拿该 dgn 的 spec 逐格配对去试建，只有能完整配对上的孤儿才是候选；</item>
/// <item>候选里按证据打分（spec 的地图编号出现在该 dungeon 的文件名里 &gt; 地图目录名等于 dgn 名），
/// 唯一最高分才认领，平票即 excluded。</item>
/// </list>
/// 任何一步对不上只把该 dungeon 记进 <paramref name="excluded"/>，绝不让整份目录构建失败。
/// </para>
/// 实测证据见 <c>work\evidence\special_prologue_remaining.md</c>。
/// </summary>
internal static class PvfTutorialLegacyPrologues
{
	private sealed record MapFile(string Path, int Dungeon, int MapId, int X, int Y, bool Boss);

	private sealed record Cell(int X, int Y, int Map, bool BossTag);

	private const string DungeonDirectory = "dungeon/tutorial/";

	private static readonly string[] MapDirectories =
	{
		"map/tutorial/",
		"map/tutorial_timegate/",
		"map/tutorial_timegate2/",
		"map/tutorial_demonic/",
		"map/tutorial_knight/",
		"map/tutorial_atslayer/",
		"map/actionserver_tutorial/"
	};

	private static readonly Regex CellPattern = new Regex("\\((\\d+),(\\d+)\\)", RegexOptions.CultureInvariant);

	public static List<object> Build(PvfContentSource source, PvfDocuments documents, Func<string, JsonElement> fields, Func<string, PvfToken[]> read, Func<string, IReadOnlySet<uint>> keyRetirements, List<object> excluded)
	{
		List<object> dungeons = new List<object>();
		List<MapFile> files = MapFiles(source, fields, excluded);
		IReadOnlyDictionary<int, string> registry = documents.Index("dungeon");
		// list/dungeon.lst 里登记在 dungeon/tutorial/ 下的 dgn：归档路径 → dungeon id。
		Dictionary<string, int> registered = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
		foreach (KeyValuePair<int, string> item in registry)
		{
			string normalized = item.Value.Replace('\\', '/').TrimStart('/').ToLowerInvariant();
			if (normalized.StartsWith(DungeonDirectory, StringComparison.Ordinal))
			{
				registered[normalized] = item.Key;
			}
		}
		// 归档里的 dgn 文件：登记过的 + 没登记的（10003/10004/7513/7514 在本版 dungeon.lst 里没有条目）。
		List<string> paths = new List<string>(source.Paths(DungeonDirectory, ".dgn"));
		foreach (string path in registered.Keys)
		{
			if (!paths.Contains(path, StringComparer.OrdinalIgnoreCase))
			{
				paths.Add(path);
			}
		}
		paths.Sort(StringComparer.Ordinal);
		// 孤儿 dungeon id：地图文件声明的 [dungeon] 不在 dungeon.lst 里 —— 只能由 dgn 反推认领。
		List<int> orphans = (from f in files
			select f.Dungeon into d
			where !registry.ContainsKey(d)
			orderby d
			select d).Distinct().ToList();
		HashSet<int> claimed = new HashSet<int>();
		foreach (string path in paths)
		{
			int dungeon = 0;
			try
			{
				object built;
				if (registered.TryGetValue(path, out var id))
				{
					dungeon = id;
					built = Dungeon(dungeon, path, files, fields, read, keyRetirements);
				}
				else
				{
					// 未登记的 dgn：逐个孤儿试建，按证据打分挑唯一的那个（试建结果直接复用）。
					List<(int Dungeon, string Evidence, object Built)> candidates = new List<(int Dungeon, string Evidence, object Built)>();
					foreach (int orphan in orphans)
					{
						if (claimed.Contains(orphan))
						{
							continue;
						}
						try
						{
							object trial = Dungeon(orphan, path, files, fields, read, keyRetirements);
							if (trial != null)
							{
								candidates.Add((orphan, Evidence(orphan, path, fields, files), trial));
							}
						}
						catch (Exception ex) when (ex is InvalidDataException || ex is FileNotFoundException || ex is KeyNotFoundException || ex is InvalidOperationException)
						{
							// 该孤儿与本 dgn 的 spec 配不上：只丢这个候选。
						}
					}
					if (candidates.Count == 0)
					{
						excluded.Add(new
						{
							dungeon = 0,
							path,
							reason = "dgn is not registered in list/dungeon.lst and no orphan map-dungeon accepts its [map specification] (orphans: " + string.Join(",", orphans) + ")"
						});
						continue;
					}
					int best = candidates.Max(c => Score(c.Evidence));
					List<(int Dungeon, string Evidence, object Built)> winners = candidates.Where(c => Score(c.Evidence) == best).ToList();
					if (winners.Count != 1)
					{
						excluded.Add(new
						{
							dungeon = 0,
							path,
							reason = "unregistered dgn matches several map dungeons: " + string.Join(", ", winners.Select(c => c.Dungeon + " (" + c.Evidence + ")"))
						});
						continue;
					}
					dungeon = winners[0].Dungeon;
					built = winners[0].Built;
					excluded.Add(new
					{
						dungeon,
						path,
						reason = "resolved dungeon id from map files ([dungeon] absent from list/dungeon.lst): " + winners[0].Evidence
					});
				}
				if (built == null)
				{
					excluded.Add(new { dungeon, path, reason = "no room is backed by an authored map file for this dungeon id" });
				}
				else if (!claimed.Add(dungeon))
				{
					excluded.Add(new { dungeon, path, reason = "duplicate dungeon id, first claim kept" });
				}
				else
				{
					dungeons.Add(built);
				}
			}
			catch (Exception ex) when (ex is InvalidDataException || ex is FileNotFoundException || ex is KeyNotFoundException || ex is InvalidOperationException)
			{
				excluded.Add(new { dungeon, path, reason = ex.GetType().Name + ": " + ex.Message });
			}
		}
		foreach (int orphan in orphans)
		{
			if (!claimed.Contains(orphan))
			{
				excluded.Add(new { dungeon = orphan, path = "", reason = "map files declare this dungeon but no dgn claimed it" });
			}
		}
		return dungeons;
	}

	/// <summary>认领证据：spec 的地图编号是否出现在该 dungeon 的文件名里，地图目录名是否与 dgn 同名。</summary>
	private static string Evidence(int dungeon, string dgnPath, Func<string, JsonElement> fields, List<MapFile> files)
	{
		List<Cell> cells;
		try
		{
			cells = Cells(fields(dgnPath));
		}
		catch (Exception ex) when (ex is InvalidDataException || ex is FileNotFoundException)
		{
			cells = new List<Cell>();
		}
		HashSet<int> ids = new HashSet<int>(from c in cells
			where c.Map > 0
			select c.Map);
		string stem = Path.GetFileNameWithoutExtension(dgnPath);
		int numbered = files.Count(f => f.Dungeon == dungeon && ids.Contains(f.MapId));
		int named = files.Count(f => f.Dungeon == dungeon && string.Equals(Leaf(f.Path), stem, StringComparison.OrdinalIgnoreCase));
		return "numbered-rooms=" + numbered + " named-directory=" + named;
	}

	private static int Score(string evidence)
	{
		int score = 0;
		if (Number(evidence, "numbered-rooms=") > 0)
		{
			score += 3;
		}
		if (Number(evidence, "named-directory=") > 0)
		{
			score += 2;
		}
		return score;
	}

	private static int Number(string evidence, string key)
	{
		int start = evidence.IndexOf(key, StringComparison.Ordinal);
		if (start < 0)
		{
			return 0;
		}
		start += key.Length;
		int end = start;
		while (end < evidence.Length && char.IsAsciiDigit(evidence[end]))
		{
			end++;
		}
		return (end > start) ? int.Parse(evidence.AsSpan(start, end - start), NumberStyles.Integer, CultureInfo.InvariantCulture) : 0;
	}

	private static string Leaf(string path)
	{
		string directory = Path.GetDirectoryName(path).Replace('\\', '/');
		int slash = directory.LastIndexOf('/');
		return (slash < 0) ? directory : directory.Substring(slash + 1);
	}

	private static object Dungeon(int dungeon, string path, List<MapFile> files, Func<string, JsonElement> fields, Func<string, PvfToken[]> read, Func<string, IReadOnlySet<uint>> keyRetirements)
	{
		JsonElement sections = fields(path);
		List<Cell> cells = Cells(sections);
		(int, int)? start = Point(sections, "[start map]");
		(int, int)? boss = Point(sections, "[boss map]");
		List<MapFile> candidates = files.Where((MapFile f) => f.Dungeon == dungeon).ToList();
		if (candidates.Count == 0)
		{
			return null;
		}
		// 同一 dungeon 可能有多套布局并存（10000 有 map/tutorial/ 与 map/tutorial/20150713/ 两套同坐标地图）。
		// 取“能覆盖最多本 dgn 需要格（含起始格）”的那个目录前缀作为布局根，平票取路径更浅的；同一 dungeon 只取一套，避免串布局。
		List<(int X, int Y)> needed = cells.Select((Cell c) => (c.X, c.Y)).ToList();
		if (start.HasValue && !needed.Contains(start.Value))
		{
			needed.Add(start.Value);
		}
		string root = (from f in candidates
			group f by Path.GetDirectoryName(f.Path).Replace('\\', '/') into g
			orderby g.Count((MapFile f) => needed.Contains((f.X, f.Y))) descending, g.Key.Count((char ch) => ch == '/'), g.Key
			select g.Key).First();
		candidates = candidates.Where((MapFile f) => Path.GetDirectoryName(f.Path).Replace('\\', '/') == root).ToList();
		// The authored room order is the map-specification order; a start cell the dgn omits is the
		// *_start.map sibling (tutorial_timegate 61007 / tutorial_timegate2 61014 / tutorial_atslayer 61022).
		if (start.HasValue && !cells.Any((Cell c) => c.X == start.Value.Item1 && c.Y == start.Value.Item2))
		{
			MapFile begin = Pick(candidates, start.Value.Item1, start.Value.Item2, -1, bossCell: false, dungeon);
			if (begin == null || begin.MapId <= 0)
			{
				throw new InvalidDataException($"start cell ({start.Value.Item1},{start.Value.Item2}) has no authored start map");
			}
			cells.Insert(0, new Cell(begin.X, begin.Y, begin.MapId, BossTag: false));
		}
		if (cells.Count == 0)
		{
			throw new InvalidDataException("empty [map specification]");
		}
		// 配对方式：每一格都能按坐标在候选里找到 → 坐标配对（文件名带编号时优先按编号）。
		// 否则（tutorial_knight / actionserver_tutorial*：文件名带坐标但行号与 dgn 差一行、且不带编号）
		// 退化成“作者顺序 + (y,x) 顺序”，并用地图自身的 [type] 把 [boss] 图校正到 boss 格。
		bool exact = cells.All((Cell c) => candidates.Any((MapFile f) => f.X == c.X && f.Y == c.Y));
		List<MapFile> sequence = exact ? null : Sequential(cells, boss, candidates);
		List<object> rooms = new List<object>();
		for (int i = 0; i < cells.Count; i++)
		{
			Cell cell = cells[i];
			bool isBossCell = (boss.HasValue && boss.Value.Item1 == cell.X && boss.Value.Item2 == cell.Y) || cell.BossTag;
			MapFile file = (exact ? Pick(candidates, cell.X, cell.Y, cell.Map, isBossCell, dungeon) : sequence[i]) ?? throw new InvalidDataException($"room ({cell.X},{cell.Y}) map{cell.Map} has no authored map file");
			JsonElement map = fields(file.Path);
			rooms.Add(Room(rooms.Count, cell, file, isBossCell, map, read, keyRetirements));
		}
		return new
		{
			dungeon,
			script = path,
			source = "dungeon/tutorial (legacy prologue family)",
			pairing = (exact ? "coordinate" : "authored-order"),
			rooms
		};
	}

	/// <summary>
	/// 文件名不带编号的布局（map/tutorial_knight/tutorial(x,y)_*.map、map/actionserver_tutorial/.../(x,y)_*.map）：
	/// 按 (y,x) 顺序取前 N 张图当 0..N-1 号房间，再把 [boss] 图校正到 boss 格。
	/// </summary>
	private static List<MapFile> Sequential(List<Cell> cells, (int, int)? boss, List<MapFile> candidates)
	{
		List<MapFile> ordered = (from f in candidates
			orderby f.Y, f.X, f.Path
			select f).ToList();
		if (ordered.Count < cells.Count)
		{
			throw new InvalidDataException($"{cells.Count} authored cells but only {ordered.Count} map files for this dungeon");
		}
		List<MapFile> taken = ordered.Take(cells.Count).ToList();
		int bossIndex = cells.FindIndex((Cell c) => (boss.HasValue && boss.Value.Item1 == c.X && boss.Value.Item2 == c.Y) || c.BossTag);
		if (bossIndex >= 0 && !taken[bossIndex].Boss && candidates.Any((MapFile f) => f.Boss))
		{
			// 以地图自身的 [type] 为准：actionserver_tutorial 的 “_normal” 后缀其实是 [boss]，
			// “_boss” 后缀反而是 [normal]，命名不可信 —— 所以把还没用上的 [boss] 图换到 boss 格。
			int replacement = ordered.FindIndex(cells.Count, (MapFile f) => f.Boss);
			if (replacement < 0)
			{
				throw new InvalidDataException($"boss cell ({cells[bossIndex].X},{cells[bossIndex].Y}) has no [boss] map among {candidates.Count} files");
			}
			taken[bossIndex] = ordered[replacement];
		}
		return taken;
	}

	private static object Room(int index, Cell cell, MapFile file, bool boss, JsonElement map, Func<string, PvfToken[]> read, Func<string, IReadOnlySet<uint>> keyRetirements)
	{
		JsonElement[] monsters = Values(map, "[monster]");
		JsonElement[] teams = Values(map, "[monster team]");
		string basicAction = Text(map, "[basic action]");
		IReadOnlySet<uint> retire = new HashSet<uint>();
		List<uint> cinematics = new List<uint>();
		if (basicAction.Length != 0)
		{
			string actionPath = Path.GetDirectoryName(file.Path).Replace('\\', '/') + "/" + basicAction;
			try
			{
				retire = keyRetirements(actionPath);
			}
			catch (Exception ex) when (ex is FileNotFoundException || ex is InvalidDataException)
			{
				retire = new HashSet<uint>();
			}
			// [basic action] 里的 [CINEMATIC] n 才是这一房要播的过场动画 —— 序章的对话全在 .cmt 里，
			// 没有 [basic action] 的房间在 PVF 里根本没有对话数据（见 work\evidence	utorial_npc_dialogue.md）。
			// 读不到 act 时只丢过场清单，不影响房间本身（keyRetirements 走的是同样的容错）。
			try
			{
				PvfToken[] action = read(actionPath);
				for (int i = 0; i + 1 < action.Length; i++)
				{
					if (action[i].Kind == 3 && string.Equals(action[i].Label, "cinematic", StringComparison.Ordinal) && action[i + 1].IsInteger && action[i + 1].Bits > 0)
					{
						cinematics.Add((uint)action[i + 1].Bits);
					}
				}
			}
			catch (Exception ex) when (ex is FileNotFoundException || ex is InvalidDataException)
			{
				cinematics.Clear();
			}
		}
		List<object> list = new List<object>();
		int int_ = 0;
		while (int_ < monsters.Length)
		{
			if (int_ + 8 > monsters.Length || monsters.Skip(int_).Take(8).Any((JsonElement v) => v.ValueKind != JsonValueKind.Number))
			{
				throw new InvalidDataException("Malformed tutorial monster in " + file.Path);
			}
			int code = monsters[int_].GetInt32();
			int x = monsters[int_ + 3].GetInt32();
			int y = monsters[int_ + 4].GetInt32();
			int_ += 8;
			List<string> tags = new List<string>();
			while (int_ < monsters.Length && monsters[int_].ValueKind == JsonValueKind.String)
			{
				tags.Add(monsters[int_++].GetString());
			}
			int team = ((teams.Length != 0) ? teams[list.Count].GetInt32() : 100);
			list.Add(new
			{
				code,
				x,
				y,
				tags,
				team,
				blocksRoom = (team != 0 && !tags.Contains("[cinematic]")),
				retireAfterCombat = retire.Contains((uint)code)
			});
		}
		if (teams.Length != 0 && teams.Length != list.Count)
		{
			throw new InvalidDataException("Tutorial monster team count mismatch in " + file.Path);
		}
		JsonElement[] actors = Values(map, "[ai character]");
		if (actors.Length % 8 != 0)
		{
			throw new InvalidDataException("Malformed tutorial APCs in " + file.Path);
		}
		var aiCharacters = (from n in Enumerable.Range(0, actors.Length / 8)
			select new
			{
				code = actors[n * 8],
				x = actors[n * 8 + 1],
				y = actors[n * 8 + 2],
				tags = new JsonElement[2]
				{
					actors[n * 8 + 4],
					actors[n * 8 + 5]
				}
			}).ToArray();
		return new
		{
			index,
			boss,
			kind = (boss ? "boss" : "map"),
			x = cell.X,
			y = cell.Y,
			map = cell.Map,
			monsters = list,
			aiCharacters,
			npcs = Npcs(map),
			basicAction,
			cinematics,
			mapDialog = Text(map, "[map dialog]")
		};
	}

	/// <summary>
	/// 地图 <c>[NPC]</c> 段：<c>135 `[left]` 743 338 0</c> = NPC id + 朝向 + x + y + 保留 0，
	/// 与 <c>PvfGameContent.TownQuestContext</c> 解析城镇地图 [NPC] 的字段布局一致（那里还允许
	/// <c>[visible on dungeon if quest clear]</c> 标记，这里一并跳过）。
	/// 这一层是客户端自己摆放 NPC 用的数据，服务端不会据此产生实体行；目录里登记它是为了日志与断言。
	/// </summary>
	internal static List<object> Npcs(JsonElement map)
	{
		JsonElement[] tokens = Values(map, "[NPC]");
		List<object> npcs = new List<object>();
		int int_ = 0;
		while (int_ < tokens.Length)
		{
			// 形状不认识就停在这里、保留已解析出来的部分：这一层只是审计信息，
			// 绝不能因为一张地图的 [NPC] 写法不同而把整个 dungeon 丢进 excluded。
			if (tokens[int_].ValueKind != JsonValueKind.Number)
			{
				return npcs;
			}
			int id = tokens[int_++].GetInt32();
			if (int_ < tokens.Length && tokens[int_].ValueKind == JsonValueKind.String && tokens[int_].GetString() == "[visible on dungeon if quest clear]")
			{
				int_++;
			}
			if (int_ >= tokens.Length || tokens[int_].ValueKind != JsonValueKind.String)
			{
				return npcs;
			}
			string facing = tokens[int_++].GetString();
			if (int_ + 3 > tokens.Length || tokens.Skip(int_).Take(3).Any((JsonElement v) => v.ValueKind != JsonValueKind.Number))
			{
				return npcs;
			}
			npcs.Add(new
			{
				id,
				facing,
				x = tokens[int_].GetInt32(),
				y = tokens[int_ + 1].GetInt32()
			});
			int_ += 3;
		}
		return npcs;
	}

	private static MapFile Pick(List<MapFile> candidates, int x, int y, int map, bool bossCell, int dungeon)
	{
		// 优先级：坐标+编号+种类 > 坐标+无编号(名字式地图)+种类 > 坐标+编号 > 坐标任意。
		// 名字式地图（map/tutorial_demonic/tutorial(0,1)_start.map）文件名里没有编号，
		// 编号只能取自 dgn 的 [map specification]，所以这里必须允许无编号文件。
		return (from f in candidates
			where f.X == x && f.Y == y && (map <= 0 || f.MapId <= 0 || f.MapId == map)
			orderby Exact(f, map) descending, f.Boss == bossCell descending, f.Path
			select f).FirstOrDefault();
	}

	private static int Exact(MapFile file, int map)
	{
		return (file.MapId > 0 && file.MapId == map) ? 1 : 0;
	}

	private static List<MapFile> MapFiles(PvfContentSource source, Func<string, JsonElement> fields, List<object> excluded)
	{
		List<MapFile> files = new List<MapFile>();
		foreach (string directory in MapDirectories)
		{
			foreach (string path in source.Paths(directory, ".map"))
			{
				Match match = CellPattern.Match(Path.GetFileNameWithoutExtension(path));
				if (!match.Success)
				{
					excluded.Add(new { dungeon = 0, path, reason = "map file name carries no cell coordinate" });
					continue;
				}
				JsonElement map = fields(path);
				int dungeon = Number(map, "[dungeon]", -1);
				if (dungeon <= 0)
				{
					excluded.Add(new { dungeon, path, reason = "map file declares no [dungeon]" });
					continue;
				}
				files.Add(new MapFile(path, dungeon, LeadingNumber(Path.GetFileName(path)), int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture), Text(map, "[type]").Contains("[boss]", StringComparison.OrdinalIgnoreCase)));
			}
		}
		return files;
	}

	private static int LeadingNumber(string fileName)
	{
		int length = 0;
		while (length < fileName.Length && char.IsAsciiDigit(fileName[length]))
		{
			length++;
		}
		if (length == 0 || length >= fileName.Length || fileName[length] != '(')
		{
			return -1;
		}
		return int.Parse(fileName.AsSpan(0, length), NumberStyles.Integer, CultureInfo.InvariantCulture);
	}

	private static List<Cell> Cells(JsonElement sections)
	{
		List<Cell> list = new List<Cell>();
		if (!sections.TryGetProperty("[map specification]", out JsonElement value) || value.GetArrayLength() == 0)
		{
			return list;
		}
		JsonElement[] array = value[0].EnumerateArray().ToArray();
		for (int i = 0; i + 3 < array.Length; i += 4)
		{
			// 行形状 = (template, x, y, mapId)。template 通常是 "map"，boss 那一行是 "boss"
			// （tutorial_knight.dgn 的 `boss 2 0 35038`、actionserver_tutorial.dgn 的 `boss 2 0 91003`）。
			if (array[i].ValueKind != JsonValueKind.String || array[i + 1].ValueKind != JsonValueKind.Number || array[i + 2].ValueKind != JsonValueKind.Number || array[i + 3].ValueKind != JsonValueKind.Number)
			{
				throw new InvalidDataException("Unsupported tutorial [map specification] row");
			}
			string tag = array[i].GetString() ?? "";
			bool isBossTag = string.Equals(tag, "boss", StringComparison.OrdinalIgnoreCase);
			if (!isBossTag && !string.Equals(tag, "map", StringComparison.OrdinalIgnoreCase))
			{
				throw new InvalidDataException("Unsupported tutorial [map specification] template '" + tag + "'");
			}
			list.Add(new Cell(array[i + 1].GetInt32(), array[i + 2].GetInt32(), array[i + 3].GetInt32(), isBossTag));
		}
		return list;
	}

	private static (int, int)? Point(JsonElement sections, string tag)
	{
		JsonElement[] array = Values(sections, tag);
		if (array.Length < 2 || array[0].ValueKind != JsonValueKind.Number || array[1].ValueKind != JsonValueKind.Number)
		{
			return null;
		}
		return (array[0].GetInt32(), array[1].GetInt32());
	}

	private static JsonElement[] Values(JsonElement fields, string tag)
	{
		if (!fields.TryGetProperty(tag, out JsonElement value) || value.GetArrayLength() <= 0)
		{
			return Array.Empty<JsonElement>();
		}
		return value[0].EnumerateArray().ToArray();
	}

	private static int Number(JsonElement fields, string tag, int fallback)
	{
		JsonElement[] array = Values(fields, tag);
		if (array.Length == 0 || array[0].ValueKind != JsonValueKind.Number)
		{
			return fallback;
		}
		return array[0].GetInt32();
	}

	private static string Text(JsonElement fields, string tag)
	{
		JsonElement[] array = Values(fields, tag);
		if (array.Length == 0 || array[0].ValueKind != JsonValueKind.String)
		{
			return "";
		}
		return array[0].GetString() ?? "";
	}
}
