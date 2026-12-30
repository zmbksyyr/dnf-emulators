using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 通用活动奖励表。
///
/// 来源：PVF 活动脚本（.evt / .ctp）解析出的奖励物品 ID，经 PVF 物品索引校验后落成 JSON：
///   { "129": { "path": "...", "valid_items": [490042061, ...] }, ... }
///
/// 用途：给没有专用脚本解析器（Attendance / HoneyTime / PeriodConnection）的活动
/// 提供一份可发放的奖励清单，让活动在服务端真正可领，而不是只显示一个开关。
/// </summary>
public sealed class Cn115GenericActivityRewards
{
	private static readonly JsonSerializerOptions Json = new()
	{
		PropertyNameCaseInsensitive = true
	};

	private readonly Dictionary<int, uint[]> _items;
	private readonly Dictionary<int, uint[]> _counts;
	private readonly Dictionary<int, string> _paths;

	private Cn115GenericActivityRewards(Dictionary<int, uint[]> items, Dictionary<int, string> paths, Dictionary<int, uint[]>? counts = null)
	{
		_items = items;
		_paths = paths;
		_counts = counts ?? new Dictionary<int, uint[]>();
	}

	// Baked-in CN-only table: clean desktops do not include the audit data directory.
    // Every item and count was matched to the corresponding 56.2.17 script and item index.
    public Cn115GenericActivityRewards WithLocalTiers()
    {
        var result = new Cn115GenericActivityRewards(new(_items), new(_paths), new(_counts));
        foreach (var row in _noReward) result._noReward[row.Key] = row.Value;
        void Add(int id, string path, uint[] items, uint[] counts)
        {
            result._items[id] = items;
            result._counts[id] = counts;
            result._paths[id] = path;
        }
        Add(754, "Live/Event/Chn/2026/0709_DanjinSummerBingo/DanjinSummerBingo.evt", [490042829u, 490042832u, 490042851u, 490042831u, 490042834u, 490042830u, 490042852u, 490042875u, 490042853u, 490042836u, 490042837u, 490042855u, 490042838u, 490042839u, 490042840u, 490042854u, 490042856u], [50u, 2u, 2u, 5u, 2u, 10u, 10u, 3u, 1u, 7u, 3u, 1u, 3u, 50u, 4u, 1u, 1u]);
        Add(760, "Live/Event/Chn/2026/0205_SecretAdvice/SecretAdvice.evt", [490041107u, 490041108u, 490041109u], [1u, 1u, 1u]);
        Add(2941, "Live/Event/Chn/2026/0423_Lucky_Number/chn_LuckyNumber.cos", [490042011u, 490042012u, 490042013u, 490042014u, 490042018u, 490042017u, 490042016u, 490042020u, 490042019u, 490042024u, 490042022u, 490042021u], [1u, 1u, 2u, 1u, 1u, 1u, 1u, 2u, 2u, 10u, 1u, 1u]);
        Add(2968, "Live/Event/Chn/2026/0514_NBALordOfFreeThrow/NBALordOfFreeThrow.cos", [490041968u, 490042060u, 490042057u, 490042056u, 490042055u], [5u, 3u, 1u, 1u, 1u]);
        Add(2969, "Live/Event/Chn/2026/0611_LongTerm_Attendance/LongTermBuffAttendance.cos", [490042675u, 490042499u, 490042746u, 490042676u, 490042677u, 490042678u, 490042679u, 490042680u, 490042681u, 490042682u], [1u, 10u, 1u, 1u, 30u, 1u, 1u, 20u, 1u, 1u]);
        return result;
    }

    public int Count => _items.Count;

	public static Cn115GenericActivityRewards Empty { get; } =
		new(new Dictionary<int, uint[]>(), new Dictionary<int, string>(), new Dictionary<int, uint[]>());

	/// <summary>从 JSON 文件加载；文件缺失或损坏时返回 Empty（不阻塞启动）。</summary>
	public static Cn115GenericActivityRewards Load(string? path)
	{
		if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
		{
			return Empty;
		}
		try
		{
			using FileStream stream = File.OpenRead(path);
			using JsonDocument doc = JsonDocument.Parse(stream, new JsonDocumentOptions
			{
				AllowTrailingCommas = true,
				CommentHandling = JsonCommentHandling.Skip
			});
			var items = new Dictionary<int, uint[]>();
			var paths = new Dictionary<int, string>();
			var allCounts = new Dictionary<int, uint[]>();
			foreach (JsonProperty entry in doc.RootElement.EnumerateObject())
			{
				if (!int.TryParse(entry.Name, out int id) || id <= 0)
				{
					continue;
				}
				if (entry.Value.ValueKind != JsonValueKind.Object)
				{
					continue;
				}
				if (entry.Value.TryGetProperty("path", out JsonElement p) && p.ValueKind == JsonValueKind.String)
				{
					paths[id] = p.GetString() ?? "";
				}
				if (!entry.Value.TryGetProperty("valid_items", out JsonElement arr) || arr.ValueKind != JsonValueKind.Array)
				{
					continue;
				}
				var counts = new List<uint>();
				if (entry.Value.TryGetProperty("items", out JsonElement itemsArr) && itemsArr.ValueKind == JsonValueKind.Array)
				{
					foreach (JsonElement it in itemsArr.EnumerateArray())
					{
						uint c = 1u;
						if (it.ValueKind == JsonValueKind.Object && it.TryGetProperty("count", out JsonElement cv) && cv.ValueKind == JsonValueKind.Number && cv.TryGetUInt32(out uint parsedCount) && parsedCount > 0)
						{
							c = parsedCount;
						}
						counts.Add(c);
					}
				}
				var list = new List<uint>();
				foreach (JsonElement v in arr.EnumerateArray())
				{
					if (v.ValueKind == JsonValueKind.Number && v.TryGetUInt32(out uint item) && item > 0)
					{
						list.Add(item);
					}
				}
				if (list.Count > 0)
				{
					items[id] = list.ToArray();
					if (counts.Count > 0)
					{
						allCounts[id] = counts.ToArray();
					}
				}
			}
			return new Cn115GenericActivityRewards(items, paths, allCounts);
		}
		catch
		{
			return Empty;
		}
	}

	public bool Has(int eventId)
	{
		return _items.ContainsKey(eventId);
	}

	public IReadOnlyList<uint> Items(int eventId)
	{
		return _items.TryGetValue(eventId, out uint[]? value) ? value : Array.Empty<uint>();
	}

	/// <summary>[2026-11-25] 每条奖励的数量（与 Items 同序；缺省全 1）。</summary>
	public IReadOnlyList<uint> Counts(int eventId)
	{
		return _counts.TryGetValue(eventId, out uint[]? value) ? value : Array.Empty<uint>();
	}

	/// <summary>按索引取「物品 + 数量」；数量缺省 1。</summary>
	public (uint Item, uint Count) ItemCountAt(int eventId, uint index)
	{
		IReadOnlyList<uint> list = Items(eventId);
		if (index >= (uint)list.Count)
		{
			return (0u, 0u);
		}
		int i = checked((int)index);
		IReadOnlyList<uint> counts = Counts(eventId);
		uint count = i < counts.Count ? counts[i] : 1u;
		return (list[i], count == 0u ? 1u : count);
	}

	public string? Path(int eventId)
	{
		return _paths.TryGetValue(eventId, out string? value) ? value : null;
	}

	/// <summary>
	/// 按索引取一件奖励：同一活动多次领取时轮转发放，取不到时返回 0。
	/// </summary>
	public uint ItemAt(int eventId, uint index)
	{
		IReadOnlyList<uint> list = Items(eventId);
		if (index >= (uint)list.Count)
		{
			return 0;
		}
		return list[checked((int)index)];
	}

	private readonly Dictionary<int, (string Kind, string Zh, string Why)> _noReward = new();

	/// <summary>
	/// 加载「本身不发物品」的活动分类（公告 / 排行榜 / buff / 商店 / 掉落率 等）。
	/// 这些活动的 PVF 脚本里没有奖励物品，领奖时返回明确的说明而不是异常。
	/// </summary>
	public void LoadNoReward(string? path)
	{
		if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
		{
			return;
		}
		try
		{
			using FileStream stream = File.OpenRead(path);
			using JsonDocument doc = JsonDocument.Parse(stream, new JsonDocumentOptions
			{
				AllowTrailingCommas = true,
				CommentHandling = JsonCommentHandling.Skip
			});
			if (!doc.RootElement.TryGetProperty("classification", out JsonElement cls) || cls.ValueKind != JsonValueKind.Object)
			{
				return;
			}
			foreach (JsonProperty e in cls.EnumerateObject())
			{
				if (!int.TryParse(e.Name, out int id))
				{
					continue;
				}
				string kind = e.Value.TryGetProperty("kind", out JsonElement k) ? (k.GetString() ?? "") : "";
				string zh = e.Value.TryGetProperty("zh", out JsonElement z) ? (z.GetString() ?? "") : "";
				string why = e.Value.TryGetProperty("why", out JsonElement w) ? (w.GetString() ?? "") : "";
				_noReward[id] = (kind, zh, why);
			}
		}
		catch
		{
			// 分类表缺失不影响发奖
		}
	}

	public bool IsNoRewardKind(int eventId)
	{
		return _noReward.ContainsKey(eventId);
	}

	public (string Kind, string Zh, string Why) NoRewardReason(int eventId)
	{
		return _noReward.TryGetValue(eventId, out (string, string, string) v) ? v : ("unknown", "未分类", "");
	}
}
