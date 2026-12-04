using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Serve100.Infrastructure.Resources;

internal sealed class LocalPvfAradConquestCatalog : ILocalAradConquestCatalog
{
	private const string IndexPath = "aradadventure/conquer/conquer.lst";

	private const string Root = "aradadventure/conquer/";

	private const string EntrancePath = "aradadventure/etc/dungeon_enterance.etc";

	// 讨伐休息阶梯所在的 PVF 文件（与 [max adventure level] / [adventure exp table] 同文件）。
	private const string AdventurePath = "etc/adventurersystem/adventurersystem2018.etc";

	// [conquest rest] 解析不到时的兜底，与参考实现（商业服自测断言）一致。
	private static readonly ImmutableArray<int> DefaultConquestWait = ImmutableArray.Create(1200, 1800, 2400, 3000, 3600);

	private readonly CommerceResourceTexts _resources;

	private readonly object _gate = new object();

	private ImmutableArray<LocalAradConquestZone> _zones;

	private ImmutableDictionary<int, int> _limits = ImmutableDictionary<int, int>.Empty;

	private ImmutableArray<int> _wait = DefaultConquestWait;

	private ImmutableDictionary<int, int> _groups = ImmutableDictionary<int, int>.Empty;

	private bool _ready;

	public ImmutableArray<LocalAradConquestZone> Zones
	{
		get
		{
			EnsureReady();
			return _zones;
		}
	}

	public ImmutableDictionary<int, int> EntranceLimits
	{
		get
		{
			EnsureReady();
			return _limits;
		}
	}

	public ImmutableArray<int> ConquestWait
	{
		get
		{
			EnsureReady();
			return _wait;
		}
	}

	public ImmutableDictionary<int, int> ConquestGroups
	{
		get
		{
			EnsureReady();
			return _groups;
		}
	}

	public LocalPvfAradConquestCatalog(CommerceResourceTexts resources)
	{
		_resources = resources;
	}

	private void EnsureReady()
	{
		if (_ready)
		{
			return;
		}
		lock (_gate)
		{
			if (_ready)
			{
				return;
			}
			ImmutableArray<LocalAradConquestZone>.Builder builder = ImmutableArray.CreateBuilder<LocalAradConquestZone>();
			List<string> list = new List<string>();
			try
			{
				string text = _resources.Text("aradadventure/conquer/conquer.lst");
				list.Add($"lst: 长度={text.Length} 行数={text.Replace("\r", "").Split('\n').Count((string line) => line.Trim().Length > 0)} 内容={text.Replace("\r", "").Replace("\n", "|")}");
			}
			catch (Exception ex)
			{
				list.Add("lst 读取失败: " + ex.GetType().Name + ": " + ex.Message);
			}
			try
			{
				string text2 = _resources.Text("aradadventure/conquer/MtRangeOfExile.con");
				list.Add($"zone2 文件可读: 长度={text2.Length}");
			}
			catch (Exception ex2)
			{
				list.Add("zone2 文件读取失败: " + ex2.GetType().Name + ": " + ex2.Message);
			}
			foreach (var (num, text3) in ParseIndex())
			{
				try
				{
					string text4 = _resources.Text("aradadventure/conquer/" + text3);
					LocalAradConquestZone localAradConquestZone = ParseZone(num, text4);
					if ((object)localAradConquestZone != null)
					{
						builder.Add(localAradConquestZone);
						continue;
					}
					list.Add($"zone {num} ({text3}): 解析出 0 个阶段，文本长度 {text4.Length}");
				}
				catch (Exception ex3) when ((ex3 is IOException || ex3 is InvalidDataException) ? true : false)
				{
					list.Add($"zone {num} ({text3}): {ex3.GetType().Name}: {ex3.Message}");
				}
			}
			_zones = builder.ToImmutable();
			// 先解析周次数（[conquest group]/[conquest limit]），再落诊断文件，便于线上确认解析结果。
			_limits = ParseEntranceLimits(list);
			_wait = ParseConquestWait();
			try
			{
				File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "runtime", "logs", "arad-conquest-files.txt"), $"zones={builder.Count}\nlimits={string.Join(",", _limits.OrderBy((KeyValuePair<int, int> pair) => pair.Key).Select((KeyValuePair<int, int> pair) => pair.Key + ":" + pair.Value))}\ngroups={_groups.Count}\nwait={string.Join(",", _wait)}\n" + string.Join("\n", list.ToArray()) + "\n");
			}
			catch (IOException)
			{
			}
			_ready = true;
		}
	}

	private IEnumerable<(int Id, string File)> ParseIndex()
	{
		string[] tokens = (from token in _resources.Text("aradadventure/conquer/conquer.lst").Split(new char[5] { '\t', '\u0001', ' ', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
			select token.Trim().Trim('`') into token
			where token.Length > 0
			select token).ToArray();
		for (int at = 0; at + 1 < tokens.Length; at += 2)
		{
			if (int.TryParse(tokens[at], NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) && result > 0)
			{
				string text = tokens[at + 1];
				if (text.Length != 0)
				{
					yield return (Id: result, File: text);
				}
			}
		}
	}

	private static LocalAradConquestZone? ParseZone(int id, string text)
	{
		string[] array = (from line in text.Replace("\r", "").Split('\n')
			select line.Trim()).ToArray();
		ImmutableArray<LocalAradConquestStage>.Builder builder = ImmutableArray.CreateBuilder<LocalAradConquestStage>();
		int maxPlayDungeon = 0;
		string text2 = null;
		string[] array2 = array;
		foreach (string text3 in array2)
		{
			if (text3.Length == 0)
			{
				continue;
			}
			if (text3[0] == '[')
			{
				int num2 = text3.IndexOf(']');
				if (num2 >= 0)
				{
					string text4 = text3.Substring(1, num2 - 1);
					text2 = (text4.StartsWith('/') ? null : text4);
				}
			}
			else
			{
				if (text2 == null)
				{
					continue;
				}
				if (text2 == "max play dungeon")
				{
					if (int.TryParse(text3, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
					{
						maxPlayDungeon = result;
					}
					text2 = null;
				}
				else if (!(text2 != "dungeon info"))
				{
					int[] array3 = (from token in text3.Split(new char[3] { '\t', '\u0001', ' ' }, StringSplitOptions.RemoveEmptyEntries)
						select (!int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result2)) ? int.MinValue : result2 into value
						where value != int.MinValue
						select value).ToArray();
					for (int num3 = 0; num3 + 9 < array3.Length; num3 += 10)
					{
						builder.Add(new LocalAradConquestStage(array3[num3], array3[num3 + 1], array3[num3 + 2], ImmutableArray.Create(array3, num3, 10)));
					}
					text2 = null;
				}
			}
		}
		if (builder.Count != 0)
		{
			return new LocalAradConquestZone(id, builder.ToImmutable(), maxPlayDungeon);
		}
		return null;
	}

	/// <summary>
	/// 周次数表：优先取 adventurersystem2018.etc 的 [conquest group]/[conquest limit]（参考实现的表），
	/// 解析不出任何一条时回退旧的 dungeon_enterance.etc，并在诊断文件里留一条 WARN。
	/// 注意：这里**不 throw**——PVF 差异不应该让服务端起不来（参考实现是硬校验，我们以可启动优先）。
	/// </summary>
	private ImmutableDictionary<int, int> ParseEntranceLimits(List<string> diagnostics)
	{
		ImmutableDictionary<int, int> conquest = ParseConquestLimits(diagnostics);
		if (conquest.Count == 4)
		{
			return conquest;
		}
		string detail = string.Join(",", conquest.OrderBy((KeyValuePair<int, int> pair) => pair.Key).Select((KeyValuePair<int, int> pair) => pair.Key + ":" + pair.Value));
		if (conquest.Count != 0)
		{
			diagnostics.Add($"WARN [conquest limit] 解析到 {conquest.Count} 条（参考为 4 条），本次直接使用：{detail}");
			return conquest;
		}
		diagnostics.Add($"WARN [conquest limit] 未解析到任何条目，回退 dungeon_enterance.etc（key 为地牢 id，语义与参考不同）：{detail}");
		return ParseLegacyEntranceLimits();
	}

	/// <summary>
	/// 解析 adventurersystem2018.etc 的 [conquest group]（分组代表 id → 成员 id）与
	/// [conquest limit]（分组代表 id → 周次数上限），布局对齐参考实现的 token 扫描：
	/// limit 的 key 取自上一段 [conquest group] 的代表 id；若 limit 段自带两个数则按 (key, limit) 理解。
	/// </summary>
	private ImmutableDictionary<int, int> ParseConquestLimits(List<string> diagnostics)
	{
		ImmutableDictionary<int, int>.Builder groups = ImmutableDictionary.CreateBuilder<int, int>();
		ImmutableDictionary<int, int>.Builder limits = ImmutableDictionary.CreateBuilder<int, int>();
		string text;
		try
		{
			text = _resources.Text(AdventurePath);
		}
		catch (Exception ex)
		{
			diagnostics.Add("WARN 读取 " + AdventurePath + " 失败: " + ex.GetType().Name + ": " + ex.Message);
			_groups = groups.ToImmutable();
			return limits.ToImmutable();
		}
		string section = string.Empty;
		int representative = 0;
		bool firstLineOfSection = true;
		string[] array = text.Replace("\r", "").Split('\n');
		foreach (string raw in array)
		{
			string line = raw.Trim();
			if (line.Length == 0)
			{
				continue;
			}
			int[] numbers;
			if (line[0] == '[')
			{
				int close = line.IndexOf(']');
				if (close < 0)
				{
					section = string.Empty;
					continue;
				}
				section = line.Substring(1, close - 1).Trim().ToLowerInvariant();
				firstLineOfSection = true;
				numbers = ToInts(line.Substring(close + 1));
			}
			else
			{
				numbers = ToInts(line);
			}
			if (section.Length == 0 || numbers.Length == 0)
			{
				continue;
			}
			if (section.Contains("conquest") && section.Contains("limit"))
			{
				int key = ((numbers.Length >= 2) ? numbers[0] : representative);
				int value = ((numbers.Length >= 2) ? numbers[1] : numbers[0]);
				if (key > 0 && value >= 0)
				{
					limits[key] = value;
				}
				if (representative == 0 && key > 0)
				{
					representative = key;
				}
				firstLineOfSection = false;
				continue;
			}
			if (section.Contains("conquest") && section.Contains("group"))
			{
				int start = 0;
				if (firstLineOfSection && representative != numbers[0])
				{
					representative = numbers[0];
					if (representative > 0 && !groups.ContainsKey(representative))
					{
						groups[representative] = representative;
					}
					start = 1;
				}
				for (int i = start; i < numbers.Length; i++)
				{
					int child = numbers[i];
					if (representative > 0 && child > 0 && child != representative)
					{
						groups[child] = representative;
					}
				}
				firstLineOfSection = false;
			}
		}
		_groups = groups.ToImmutable();
		diagnostics.Add($"groups={groups.Count} limits={limits.Count} 明细: {string.Join(",", limits.OrderBy((KeyValuePair<int, int> pair) => pair.Key).Select((KeyValuePair<int, int> pair) => pair.Key + ":" + pair.Value))}");
		return limits.ToImmutable();
	}

	private static int[] ToInts(string text)
	{
		if (string.IsNullOrEmpty(text))
		{
			return Array.Empty<int>();
		}
		string[] tokens = text.Split(new char[6] { '\t', '\u0001', ' ', '`', ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
		List<int> list = new List<int>(tokens.Length);
		foreach (string token in tokens)
		{
			if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
			{
				list.Add(result);
			}
		}
		return list.ToArray();
	}

	private ImmutableDictionary<int, int> ParseLegacyEntranceLimits()
	{
		ImmutableDictionary<int, int>.Builder builder = ImmutableDictionary.CreateBuilder<int, int>();
		string[] array = (from line in _resources.Text("aradadventure/etc/dungeon_enterance.etc").Replace("\r", "").Split('\n')
			select line.Trim() into line
			where line.Length > 0
			select line).ToArray();
		string text = null;
		int num = 0;
		string[] array2 = array;
		foreach (string text2 in array2)
		{
			if (text2[0] == '[')
			{
				int num3 = text2.IndexOf(']');
				if (num3 >= 0)
				{
					string text3 = text2.Substring(1, num3 - 1);
					text = (text3.StartsWith('/') ? null : text3);
				}
				continue;
			}
			bool flag;
			switch (text)
			{
			case "dungeon":
			{
				if (int.TryParse(text2, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result2))
				{
					num = result2;
					if (!builder.ContainsKey(result2))
					{
						builder[result2] = 0;
					}
				}
				text = null;
				continue;
			}
			case "entrance count":
			{
				if (num > 0 && int.TryParse(text2, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
				{
					builder[num] = result;
				}
				text = null;
				continue;
			}
			case "shared dungeon":
			case "dungeon info":
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (flag)
			{
				text = null;
			}
		}
		return builder.ToImmutable();
	}

	/// <summary>
	/// 休息阶梯（秒）的真实位置是 aradadventure/aradadvinfo.evt 的 `[conquer wait time]`
	/// （本 PVF 实测：1200/1800/2400/3000/3600）。先试旧期望位置 `[conquest rest]`，
	/// 都没有时回退 <see cref="DefaultConquestWait"/>，保证讨伐功能不因缺表不可用。
	/// </summary>
	private ImmutableArray<int> ParseConquestWait()
	{
		ImmutableArray<int> parsed = ParseWait(AdventurePath, "conquest rest");
		if (parsed.IsDefaultOrEmpty)
		{
			parsed = ParseWait("aradadventure/aradadvinfo.evt", "conquer wait time");
		}
		return (parsed.IsDefaultOrEmpty ? DefaultConquestWait : parsed);
	}

	private ImmutableArray<int> ParseWait(string path, string section)
	{
		try
		{
			string text = _resources.Text(path);
			double[] values = CommerceResourceTexts.Numbers(CommerceResourceTexts.Section(text, section));
			if (values.Length < 5)
			{
				return ImmutableArray<int>.Empty;
			}
			ImmutableArray<int>.Builder builder = ImmutableArray.CreateBuilder<int>(5);
			for (int i = 0; i < 5; i++)
			{
				double value = values[i];
				if (!double.IsFinite(value) || value < 0.0 || value > (double)int.MaxValue)
				{
					return ImmutableArray<int>.Empty;
				}
				builder.Add((int)value);
			}
			return builder.ToImmutable();
		}
		catch (Exception)
		{
			return ImmutableArray<int>.Empty;
		}
	}
}
