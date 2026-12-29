using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

#nullable enable

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 2026 活动波次开关台（服务端侧读取器）。
///
/// 设计约束：
///   · 只读一个 JSON，不改任何服务端配置，不发包，不带业务逻辑——纯查表。
///   · 文件读不到 / 解析失败 / 键缺失，一律视为 <b>关</b>（返回 false / 空数组）。
///   · 不认识的活动 id 一律 <b>放行</b>（Allows=true），保证新增开关不会意外关掉 388/2833 等
///     本次范围之外、已经在跑的既有活动。认识但不认识的波次名一律按关处理。
///
/// 开关文件默认路径（按顺序取第一个存在者）：
///   1) 环境变量 DFO_WAVE_SWITCHES 指向的文件
///   2) &lt;cwd&gt;/wave_switches.json
///   3) &lt;cwd&gt;/data/wave_switches.json
///   4) &lt;AppContext.BaseDirectory&gt;/wave_switches.json
///
/// JSON 形状（缺项即默认 0）：
/// {
///   "waves": { "1015_michaelanightmare": 1 },
///   "raidClearDungeons": { "1015_michaelanightmare": [100005200] }
/// }
/// raidClearDungeons 里写 ["*"] 表示“任意副本通关都计数”，仅用于本机验证。
/// </summary>
public static class Cn115WaveSwitches
{
	/// <summary>波次目录名 → 该波次在 list/event.lst 里登记的活动 id（2026 CHN，取自 PVF）。</summary>
	private static readonly (string Wave, int[] Ids)[] Catalog = new (string, int[])[]
	{
		("0108_oracleresearchdgn", new[] { 778 }),
		("0108_sd_primeval", new[] { 2906 }),
		("0108_tarotcard", new[] { 371 }),
		("0205_redhorsedefence", new[] { 877, 2788 }),
		("0205_secretadvice", new[] { 760 }),
		("0205_weupgraderewards", new[] { 374 }),
		("0312_dnffourcuts", new[] { 2967 }),
		("0312_i-d_imagegame", new[] { 3138 }),
		("0312_joongcheoncoin", new[] { 1035 }),
		("0312_lets_play_dnf", new[] { 2733 }),
		("0312_musicfest", Array.Empty<int>()),
		("0326_seasonlevelsystemexpbuff", new[] { 2789 }),
		("0409_steps_of_wise_man", new[] { 3207 }),
		("0423_currencydungeon", new[] { 2817 }),
		("0423_farmingsupportevent", new[] { 2790 }),
		("0423_lucky_number", new[] { 2941 }),
		("0423_miraclethousandseasnote", new[] { 389, 885 }),
		("0423_suitday", new[] { 2583, 2831 }),
		("0423_surprisereward", new[] { 2791 }),
		("0514_king_of_pick", new[] { 129 }),
		("0514_nbalordoffreethrow", new[] { 2968 }),
		("0611_anniversarytown", new[] { 2832 }),
		("0611_boostuplostland", new[] { 360, 2793 }),
		("0611_hometown", Array.Empty<int>()),
		("0611_longterm_attendance", new[] { 2969 }),
		("0709_apocalypseranking", new[] { 2909 }),
		("0709_avoid_heat", Array.Empty<int>()),
		("0709_danjinsummerbingo", new[] { 754 }),
		("0709_summer_event", Array.Empty<int>()),
		("0709_summer_restaurant", new[] { 4163 }),
		("0723_timeattendance", new[] { 367 }),
		("0910_boostup", new[] { 662 }),
		("0910_hometown_s2", new[] { 2721 }),
		("0910_labyrinthparadox", new[] { 2666 }),
		("0910_wanderingbandtown", new[] { 388, 2833 }),
		("0922_hellpartyevent", new[] { 2971 }),
		("0922_make_musicsheet", Array.Empty<int>()),
		("0922_nationalday_attendance", new[] { 365 }),
		("1015_michaelanightmare", new[] { 510 })
	};

	private static readonly Lazy<Dictionary<int, string>> ByActivity = new Lazy<Dictionary<int, string>>(delegate
	{
		Dictionary<int, string> dictionary = new Dictionary<int, string>();
		foreach (var (wave, ids) in Catalog)
		{
			foreach (int id in ids)
			{
				dictionary[id] = wave;
			}
		}
		return dictionary;
	});

	private static readonly object Gate = new object();

	private static Dictionary<string, bool> on = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

	private static Dictionary<string, int[]> dungeons = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);

	/// <summary>
	/// 每波次“通关计数必须命中的难度槽”（台账 <c>raidClearDifficulties</c>）。
	/// 缺省 / 空数组 = 不硬校难度，只按 [multi raid check] 把实测难度打日志。
	/// 为什么默认不硬校：见 <see cref="RaidClearDifficulties"/> 注释。
	/// </summary>
	private static Dictionary<string, int[]> difficulties = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);

	private static long stamp = -1L;

	private static string? located;

	private static bool anyDungeon;

	/// <summary>是否真的读到了台账（决定 Allows 走「收缩」还是「不收缩」）。</summary>
	private static bool known;

	/// <summary>39 个 2026 CHN 波次目录名（与 PVF live/event/chn/2026/* 一一对应）。</summary>
	public static IReadOnlyList<string> Names { get; } = Catalog.Select(delegate((string Wave, int[] Ids) c)
	{
		return c.Wave;
	}).ToArray();

	/// <summary>最近一次成功定位到的开关文件；未定位到为 null。</summary>
	public static string? LocatedPath
	{
		get
		{
			lock (Gate)
			{
				Load();
				return located;
			}
		}
	}

	/// <summary>该波次的活动 id 列表（无 id 的纯资源波次返回空数组）。</summary>
	public static IReadOnlyList<int> ActivityIds(string wave)
	{
		foreach (var (name, ids) in Catalog)
		{
			if (string.Equals(name, wave, StringComparison.OrdinalIgnoreCase))
			{
				return ids;
			}
		}
		return Array.Empty<int>();
	}

	/// <summary>波次开关是否为开。不认识的名字 = 关。</summary>
	public static bool IsOn(string wave)
	{
		if (string.IsNullOrWhiteSpace(wave))
		{
			return false;
		}
		lock (Gate)
		{
			Load();
			return on.TryGetValue(wave.Trim(), out bool value) && value;
		}
	}

	/// <summary>
	/// 某个活动 id 是否允许挂处理器。
	///
	/// 语义刻意是「只做收缩，不做扩张」：
	///   · 台账文件不存在/读不了/坏 JSON ⇒ <b>不收缩</b>（返回 true，等于本次改动之前的既有行为）。
	///     这一点与「读不到就全 0」的字面写法有差异，理由是 388/2833/662 现在就在跑，
	///     文件一丢就把它们全静默关掉是不可接受的回归；而返回 true 不可能让任何新活动跑起来
	///     （本类只拦不启），所以安全方向仍然是「关」。
	///   · 台账里有这个波次且写了 0 ⇒ 真正关掉（返回 false）。
	///   · 该活动 id 不在 2026 波次清单里（388/2833/662/2966/331… 等既有活动）⇒ 不受本开关管辖。
	/// </summary>
	public static bool Allows(int activityId)
	{
		if (!ByActivity.Value.TryGetValue(activityId, out string? wave))
		{
			return true;
		}
		lock (Gate)
		{
			Load();
			if (!known)
			{
				return true;
			}
			return !on.TryGetValue(wave, out bool value) || value;
		}
	}

	/// <summary>该活动 id 对应的波次名；不认识的返回 null。</summary>
	public static string? WaveOf(int activityId)
	{
		return ByActivity.Value.TryGetValue(activityId, out string? wave) ? wave : null;
	}

	/// <summary>某个活动 id 的通关计数副本白名单（空 = 不计数）。</summary>
	public static IReadOnlyList<int> RaidClearDungeons(int activityId)
	{
		string? wave = WaveOf(activityId);
		if (wave == null)
		{
			return Array.Empty<int>();
		}
		lock (Gate)
		{
			Load();
			return dungeons.TryGetValue(wave, out int[]? value) ? value : Array.Empty<int>();
		}
	}

	/// <summary>
	/// 该波次“通关计数必须命中的难度槽”白名单；空数组 = 不硬校难度。
	///
	/// <para>
	/// 为什么默认不硬校：510 的 PVF <c>[multi raid check] 1 15 4</c> 要求难度 4，但 area 15 的
	/// 副本 .dgn <b>没有</b> <c>[difficulty level]</c> / <c>[difficulty size]</c>（46 个 .dgn 全扫，0 命中），
	/// 于是 <c>PvfAdventureBuilder</c> 走回退 <c>ObjectRaidDifficulties = {0,1,2,3}</c>
	/// （<c>PvfAdventureBuilder.cs:44</c>、<c>:1035</c>、<c>:1281</c>），入场被
	/// <c>Cn115QuestAdventure.cs:4689</c> 按 <c>EntryDifficulties.Contains</c> 挡住 ⇒ 难度 4 今天进不去。
	/// 此时若把“必须难度 4”写成硬闸，510 会变成<b>永远不计数</b>（奖励全灭），
	/// 所以默认只把实测难度打进 ACTIVITY 日志；等审判模式入场打通（或拿到实测帧）后，
	/// 在台账里加 <c>"raidClearDifficulties": { "1015_michaelanightmare": [4] }</c> 一行即变为硬闸。
	/// </para>
	/// </summary>
	public static IReadOnlyList<int> RaidClearDifficulties(int activityId)
	{
		string? wave = WaveOf(activityId);
		if (wave == null)
		{
			return Array.Empty<int>();
		}
		lock (Gate)
		{
			Load();
			return difficulties.TryGetValue(wave, out int[]? value) ? value : Array.Empty<int>();
		}
	}

	/// <summary>某次副本通关能否计入“通关类”活动进度。白名单为空 → 不计数。</summary>
	public static bool CountsClear(int activityId, int dungeonId)
	{
		lock (Gate)
		{
			Load();
			if (anyDungeon)
			{
				return true;
			}
			string? wave = WaveOf(activityId);
			if (wave == null || !dungeons.TryGetValue(wave, out int[]? list))
			{
				return false;
			}
			return Array.IndexOf(list, dungeonId) >= 0;
		}
	}

	/// <summary>一次性诊断串，用于启动日志 / GM 面板。</summary>
	public static string Describe()
	{
		lock (Gate)
		{
			Load();
			int count = on.Count(delegate(KeyValuePair<string, bool> p)
			{
				return p.Value;
			});
			return string.Create(CultureInfo.InvariantCulture, $"wave switches: {count} on / {Names.Count} known; file={located ?? "<none>"}; loaded={known}; anyDungeon={anyDungeon}");
		}
	}

	private static void Load()
	{
		string? candidate = Locate();
		if (candidate == null)
		{
			located = null;
			on = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
			dungeons = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
			difficulties = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
			anyDungeon = false;
			known = false;
			stamp = -1L;
			return;
		}
		long ticks;
		try
		{
			ticks = File.GetLastWriteTimeUtc(candidate).Ticks;
		}
		catch (IOException)
		{
			ticks = 0L;
		}
		catch (UnauthorizedAccessException)
		{
			ticks = 0L;
		}
		if (located == candidate && ticks == stamp)
		{
			return;
		}
		Dictionary<string, bool> parsedOn = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
		Dictionary<string, int[]> parsedDungeons = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
		Dictionary<string, int[]> parsedDifficulties = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
		bool parsedAny = false;
		try
		{
			using JsonDocument document = JsonDocument.Parse(File.ReadAllText(candidate));
			JsonElement root = document.RootElement;
			if (root.TryGetProperty("waves", out JsonElement waves) && waves.ValueKind == JsonValueKind.Object)
			{
				foreach (JsonProperty item in waves.EnumerateObject())
				{
					parsedOn[item.Name.Trim()] = Truth(item.Value);
				}
			}
			if (root.TryGetProperty("raidClearDungeons", out JsonElement map) && map.ValueKind == JsonValueKind.Object)
			{
				foreach (JsonProperty item2 in map.EnumerateObject())
				{
					List<int> list = new List<int>();
					if (item2.Value.ValueKind == JsonValueKind.Array)
					{
						foreach (JsonElement entry in item2.Value.EnumerateArray())
						{
							if (entry.ValueKind == JsonValueKind.String && entry.GetString() == "*")
							{
								parsedAny = true;
							}
							else if (entry.ValueKind == JsonValueKind.Number && entry.TryGetInt32(out int id))
							{
								list.Add(id);
							}
						}
					}
					parsedDungeons[item2.Name.Trim()] = list.ToArray();
				}
			}
			if (root.TryGetProperty("raidClearDifficulties", out JsonElement difficultyMap) && difficultyMap.ValueKind == JsonValueKind.Object)
			{
				foreach (JsonProperty item3 in difficultyMap.EnumerateObject())
				{
					List<int> slots = new List<int>();
					if (item3.Value.ValueKind == JsonValueKind.Array)
					{
						foreach (JsonElement entry in item3.Value.EnumerateArray())
						{
							if (entry.ValueKind == JsonValueKind.Number && entry.TryGetInt32(out int slot) && slot >= 0 && slot <= 255)
							{
								slots.Add(slot);
							}
						}
					}
					parsedDifficulties[item3.Name.Trim()] = slots.ToArray();
				}
			}
		}
		catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException || ex is NotSupportedException)
		{
			// 文件坏了当「没台账」处理：不收缩，但也不启用任何东西。
			parsedOn.Clear();
			parsedDungeons.Clear();
			parsedDifficulties.Clear();
			parsedAny = false;
			located = null;
			stamp = ticks;
			on = parsedOn;
			dungeons = parsedDungeons;
			difficulties = parsedDifficulties;
			anyDungeon = false;
			known = false;
			return;
		}
		located = candidate;
		stamp = ticks;
		on = parsedOn;
		dungeons = parsedDungeons;
		difficulties = parsedDifficulties;
		anyDungeon = parsedAny;
		known = true;
	}

	private static bool Truth(JsonElement value)
	{
		switch (value.ValueKind)
		{
		case JsonValueKind.Number:
			return value.TryGetInt32(out int number) && number != 0;
		case JsonValueKind.True:
			return true;
		case JsonValueKind.String:
		{
			string? text = value.GetString()?.Trim();
			return text == "1" || string.Equals(text, "on", StringComparison.OrdinalIgnoreCase) || string.Equals(text, "true", StringComparison.OrdinalIgnoreCase);
		}
		default:
			return false;
		}
	}

	private static string? Locate()
	{
		string? env = Environment.GetEnvironmentVariable("DFO_WAVE_SWITCHES");
		if (!string.IsNullOrWhiteSpace(env) && File.Exists(env))
		{
			return env;
		}
		string[] candidates = new string[]
		{
			Path.Combine(Directory.GetCurrentDirectory(), "wave_switches.json"),
			Path.Combine(Directory.GetCurrentDirectory(), "data", "wave_switches.json"),
			Path.Combine(AppContext.BaseDirectory, "wave_switches.json"),
		};
		foreach (string path in candidates)
		{
			try
			{
				if (File.Exists(path))
				{
					return path;
				}
			}
			catch (Exception ex) when (ex is IOException || ex is ArgumentException || ex is UnauthorizedAccessException)
			{
			}
		}
		return null;
	}
}
