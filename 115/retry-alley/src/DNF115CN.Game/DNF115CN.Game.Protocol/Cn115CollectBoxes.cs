using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;


























public sealed class Cn115CollectBoxes(
	Cn115CollectBoxCatalog catalog,
	Cn115CollectBoxBuffCatalog buffs,
	Cn115CollectBoxStore store,
	TimeProvider? clock = null)
{
	public TimeProvider Clock { get; } = clock ?? TimeProvider.System;

	public Cn115CollectBoxCatalog Catalog => catalog;

	/// <summary>开箱：从 PVF 基准到期时间起算。同一角色同一箱只能有一份状态。</summary>
	public Cn115CollectBoxResult Open(long character, int box, string operationKey)
	{
		if (!catalog.TryFind(box, out Cn115CollectBoxCatalog.Box definition))
		{
			return Cn115CollectBoxResult.Refused("无效收集箱。");
		}
		if (!ValidKey(operationKey))
		{
			return Cn115CollectBoxResult.Refused("缺少请求 ID。");
		}
		DateTimeOffset now = Clock.GetUtcNow();
		if (now > definition.EffectiveMax)
		{
			return Cn115CollectBoxResult.Refused("该收集箱已过最晚有效期。");
		}
		Cn115CollectBoxState? existing = store.Find(character, box);
		if (existing != null || !store.Insert(character, box, definition.EffectiveBase, definition.EffectiveMax, now.ToUnixTimeSeconds()))
		{
			return Cn115CollectBoxResult.Refused("该收集箱已开启。");
		}
		return Cn115CollectBoxResult.Opened(definition.EffectiveBase);
	}

	/// <summary>
	/// 延期：消耗 PVF 指定的扩展道具，按 <c>extendSeconds</c> 延长，绝不越过 <c>[max expiration date]</c>。
	/// 返回实际延长后的到期时间；已经封顶则返回 null 并给出原因。
	/// </summary>
	public Cn115CollectBoxResult Extend(long character, int box, uint extendItem, int extendSeconds, out DateTimeOffset expiresAt)
	{
		expiresAt = default;
		if (!catalog.TryFind(box, out Cn115CollectBoxCatalog.Box definition))
		{
			return Cn115CollectBoxResult.Refused("无效收集箱。");
		}
		if (extendSeconds <= 0)
		{
			return Cn115CollectBoxResult.Refused("延期时长无效。");
		}
		if (!definition.ExtendItems.Contains(extendItem))
		{
			return Cn115CollectBoxResult.Refused("该道具不能用于此收集箱。");
		}
		Cn115CollectBoxState? state = store.Find(character, box);
		if (state == null)
		{
			return Cn115CollectBoxResult.Refused("该收集箱未开启。");
		}
		DateTimeOffset now = Clock.GetUtcNow();
		if (now > definition.EffectiveMax)
		{
			return Cn115CollectBoxResult.Refused("该收集箱已过最晚有效期。");
		}
		DateTimeOffset current = state.ExpiresAt;
		if (current >= definition.EffectiveMax)
		{
			expiresAt = current;
			return Cn115CollectBoxResult.Refused("该收集箱已达最晚有效期。");
		}
		DateTimeOffset target = current.AddSeconds(extendSeconds);
		if (target > definition.EffectiveMax)
		{
			target = definition.EffectiveMax;
		}
		if (!store.UpdateExpiry(character, box, target))
		{
			return Cn115CollectBoxResult.Refused("该收集箱已变化，请刷新。");
		}
		expiresAt = target;
		return Cn115CollectBoxResult.Extended(target);
	}

	/// <summary>放入一格。位置必须落在 PVF 定义的位置表里；同一格只能放一件。</summary>
	public Cn115CollectBoxResult Place(long character, int box, int position, uint item, uint quantity)
	{
		if (!catalog.TryFind(box, out Cn115CollectBoxCatalog.Box definition))
		{
			return Cn115CollectBoxResult.Refused("无效收集箱。");
		}
		if (!definition.HasPosition(position))
		{
			return Cn115CollectBoxResult.Refused("无效位置。");
		}
		if (item == 0 || item == uint.MaxValue || quantity == 0)
		{
			return Cn115CollectBoxResult.Refused("物品已变化或不属于角色。");
		}
		if (definition.PositionLayoutVerified && !definition.Positions.Any(p=>p.Slot==position && p.ItemId==item))
            return Cn115CollectBoxResult.Refused("该物品与格位不匹配。");
        if (definition.VisibleItems.Count != 0 && !definition.VisibleItems.Contains(item))
		{
			return Cn115CollectBoxResult.Refused("该物品不能放入此收集箱。");
		}
		Cn115CollectBoxState? state = store.Find(character, box);
		if (state == null)
		{
			return Cn115CollectBoxResult.Refused("该收集箱未开启。");
		}
		if (Clock.GetUtcNow() > state.ExpiresAt)
		{
			return Cn115CollectBoxResult.Refused("该收集箱已过期。");
		}
		if (store.Slot(character, box, position) != null)
		{
			return Cn115CollectBoxResult.Refused("该位置已有物品。");
		}
		if (!store.Place(character, box, position, item, quantity))
		{
			return Cn115CollectBoxResult.Refused("该位置已有物品。");
		}
		return Cn115CollectBoxResult.Placed(position, item, quantity);
	}

	/// <summary>取回一格。</summary>
	public Cn115CollectBoxResult Take(long character, int box, int position, out Cn115CollectBoxSlot? slot)
	{
		slot = null;
		Cn115CollectBoxSlot? found = store.Slot(character, box, position);
		if (found == null)
		{
			return Cn115CollectBoxResult.Refused("该位置没有物品。");
		}
		if (!store.Remove(character, box, position))
		{
			return Cn115CollectBoxResult.Refused("该位置没有物品。");
		}
		slot = found;
		return Cn115CollectBoxResult.Taken(position, found.Item, found.Quantity);
	}

	



	public IReadOnlyDictionary<string, long> Bonus(long character, int box)
	{
		Dictionary<string, long> totals = new Dictionary<string, long>(StringComparer.Ordinal);
		if (!catalog.TryFind(box, out Cn115CollectBoxCatalog.Box definition))
		{
			return totals;
		}
		Cn115CollectBoxState? state = store.Find(character, box);
		if (state == null || Clock.GetUtcNow() > state.ExpiresAt || Clock.GetUtcNow() > definition.EffectiveMax)
		{
			return totals;
		}
        return buffs.ForSlots(definition,store.Slots(character,box));
	}

	/// <summary>
	/// 过期清箱：把过期箱里的物品原样交回调用方投递（仓库/邮件由上层选择），然后删状态。
	/// 幂等：没有状态时返回空列表。
	/// </summary>
	public IReadOnlyList<Cn115CollectBoxSlot> Expire(long character, int box)
	{
		Cn115CollectBoxState? state = store.Find(character, box);
		if (state == null)
		{
			return Array.Empty<Cn115CollectBoxSlot>();
		}
		DateTimeOffset now = Clock.GetUtcNow();
		bool maxed = catalog.TryFind(box, out Cn115CollectBoxCatalog.Box definition) && now > definition.EffectiveMax;
		if (now <= state.ExpiresAt && !maxed)
		{
			return Array.Empty<Cn115CollectBoxSlot>();
		}
		IReadOnlyList<Cn115CollectBoxSlot> slots = store.Slots(character, box);
		store.Delete(character, box);
		return slots;
	}

	private static bool ValidKey(string key)
	{
		return !string.IsNullOrWhiteSpace(key) && key.Length <= 128;
	}
}

public sealed record Cn115CollectBoxState(int Box, DateTimeOffset OpenedAt, DateTimeOffset ExpiresAt, DateTimeOffset MaxExpiration);

public sealed record Cn115CollectBoxSlot(int Position, uint Item, uint Quantity);

public enum Cn115CollectBoxStatus
{
	Opened = 0,
	Extended = 1,
	Placed = 2,
	Taken = 3,
	Refused = 4
}

public sealed record Cn115CollectBoxResult(Cn115CollectBoxStatus Status, string? Reason, DateTimeOffset? ExpiresAt, int Position, uint Item, uint Quantity)
{
	public static Cn115CollectBoxResult Refused(string reason)
	{
		return new Cn115CollectBoxResult(Cn115CollectBoxStatus.Refused, reason, null, -1, 0, 0);
	}

	public static Cn115CollectBoxResult Opened(DateTimeOffset expires)
	{
		return new Cn115CollectBoxResult(Cn115CollectBoxStatus.Opened, null, expires, -1, 0, 0);
	}

	public static Cn115CollectBoxResult Extended(DateTimeOffset expires)
	{
		return new Cn115CollectBoxResult(Cn115CollectBoxStatus.Extended, null, expires, -1, 0, 0);
	}

	public static Cn115CollectBoxResult Placed(int position, uint item, uint quantity)
	{
		return new Cn115CollectBoxResult(Cn115CollectBoxStatus.Placed, null, null, position, item, quantity);
	}

	public static Cn115CollectBoxResult Taken(int position, uint item, uint quantity)
	{
		return new Cn115CollectBoxResult(Cn115CollectBoxStatus.Taken, null, null, position, item, quantity);
	}
}

/// <summary><c>localization/collectbox/collectboxinfo.etc</c> 的箱子定义表。</summary>
public sealed class Cn115CollectBoxCatalog
{
	public const string Script = "localization/collectbox/collectboxinfo.etc";

	public sealed class Box
	{
		public int Index { get; set; }

		public DateTimeOffset BaseExpiration { get; set; }

		public DateTimeOffset MaxExpiration { get; set; }

		public List<uint> ExtendItems { get; } = [];

		public List<uint> VisibleItems { get; } = [];

		/// <summary>PVF 的布局行：(row/group, flattened slot, item id)。空位以 item id 0 保留。</summary>
		public List<(int Group, int Slot, int ItemId)> Positions { get; } = [];

		public bool PositionLayoutVerified { get; internal set; }

		public string? Explain { get; internal set; }

		public bool HasPosition(int position)
		{
			if (position < 0)
			{
				return false;
			}
			if (Positions.Count != 0)
			{
				return Positions.Any(p => p.Slot == position && p.ItemId > 0);
			}
			return position < Math.Max(VisibleItems.Count, 0);
		}

		public int PositionCount => Positions.Count != 0 ? Positions.Count : VisibleItems.Count;

		/// <summary>PVF 没写 [max expiration date] 时视为无上限，避免把 0001-01-01 当成「已过期」。</summary>
		public DateTimeOffset EffectiveMax => MaxExpiration == default ? DateTimeOffset.MaxValue : MaxExpiration;

		/// <summary>PVF 没写 [base expiration date] 时按「永不过期」处理。</summary>
		public DateTimeOffset EffectiveBase => BaseExpiration == default ? DateTimeOffset.MaxValue : BaseExpiration;
	}

	private readonly Dictionary<int, Box> boxes = [];

	public IReadOnlyCollection<Box> Boxes => boxes.Values;

	public string SourceHash { get; }

	public static Cn115CollectBoxCatalog FromSource(JsonElement source)
	{
		if (source.ValueKind != JsonValueKind.Object
			|| !source.TryGetProperty("scripts", out JsonElement scripts)
			|| scripts.ValueKind != JsonValueKind.Object
			|| !scripts.TryGetProperty(Script, out JsonElement script))
		{
			throw new InvalidDataException("Missing collect box script " + Script);
		}
		return new Cn115CollectBoxCatalog(script);
	}

	public Cn115CollectBoxCatalog(JsonElement script)
	{
		SourceHash = script.ValueKind == JsonValueKind.Object && script.TryGetProperty("sha256", out JsonElement sha) ? sha.GetString() ?? "" : "";
		Box current = null;
		string section = null;
		List<int> numbers = [];
		if (script.ValueKind == JsonValueKind.Object && script.TryGetProperty("tokens", out JsonElement tokens))
		{
			foreach (JsonElement token in tokens.EnumerateArray())
			{
				if (token.ValueKind != JsonValueKind.Array || token.GetArrayLength() < 2)
				{
					continue;
				}
				JsonElement value = token[1];
				if (value.ValueKind == JsonValueKind.String && (value.GetString() ?? "").StartsWith('['))
				{
					string name = (value.GetString() ?? "")[1..^1];
					if (name == "Collect Box Info")
					{
						current = new Box();
						section = null;
						numbers = [];
						continue;
					}
					if (name == "/Collect Box Info")
					{
						if (current != null)
						{
							Close(current, numbers);
							boxes[current.Index] = current;
							current = null;
						}
						section = null;
						numbers = [];
						continue;
					}
					if (section == "positions" && numbers.Count != 0)
					{
						ApplyPositions(current!, numbers);
						numbers = [];
					}
					section = name switch
					{
						"Index" => "index",
						"base expiration date" => "base",
						"max expiration date" => "max",
						"Extend Item" => "extend",
						"Item Position Info" => "positions",
						"visible item list" => "visible",
						"Box Explain" => "explain",
						_ => null
					};
					if (name is "base expiration date" or "max expiration date")
					{
						section = name == "base expiration date" ? "base" : "max";
					}
					continue;
				}
				if (current == null)
				{
					continue;
				}
				if (section == "base" || section == "max")
				{
					if (value.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset stamp))
					{
						if (section == "base")
						{
							current.BaseExpiration = stamp;
						}
						else
						{
							current.MaxExpiration = stamp;
						}
					}
					continue;
				}
				if (section == "explain" && value.ValueKind == JsonValueKind.String)
				{
					current.Explain = value.GetString();
					continue;
				}
				if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int number))
				{
					continue;
				}
				switch (section)
				{
					case "index":
						current.Index = number;
						break;
					case "extend":
						if (number > 0 && !current.ExtendItems.Contains((uint)number))
						{
							current.ExtendItems.Add((uint)number);
						}
						break;
					case "visible":
						if (number > 0 && !current.VisibleItems.Contains((uint)number))
						{
							current.VisibleItems.Add((uint)number);
						}
						break;
					case "positions":
						numbers.Add(number);
						break;
				}
			}
		}
	}

	private static void ApplyPositions(Box box, List<int> numbers)
	{
		box.Positions.Clear();
        // Pinned CN table: width, height and exactly width*height (item, enchant) pairs.
        // A 0/0 cell consumes its flattened position but is never a storage slot.
        if (numbers.Count >= 4 && numbers[0] is >0 and <=256 && numbers[1] is >0 and <=256
            && numbers.Count == 2 + 2*numbers[0]*numbers[1])
        {
            for (int n=2; n<numbers.Count; n+=2)
            {
                int item=numbers[n], enchant=numbers[n+1];
                // Box 3/slot 11 is a non-item marker (-1,3), never an inventory id.
                if (item==-1 && box.Index==3 && n==24 && enchant==3) { box.Positions.Add((0,11,0));continue; }
                if (item<0 || enchant<0 || (item==0)!=(enchant==0)) throw new InvalidDataException("Invalid collection grid pair");
                box.Positions.Add((enchant,(n-2)/2,item));
            }
            box.PositionLayoutVerified=true;
            return;
        }
		// Keep compatibility with older/local fixtures that authored triples.
		if (numbers.Count != 0 && numbers.Count % 3 == 0)
		{
			box.PositionLayoutVerified = true;
			for (int i = 0, slot = 0; i + 2 < numbers.Count; i += 3, slot++)
			{
				box.Positions.Add((numbers[i], slot, numbers[i + 2]));
			}
			return;
		}
		// 无法识别布局：整段作废，改按可见物品顺序一格一物（仍可用，但标未核）。
		box.PositionLayoutVerified = false;
		for (int i = 0; i < box.VisibleItems.Count; i++)
		{
			box.Positions.Add((0, i, box.VisibleItems[i] > int.MaxValue ? 0 : (int)box.VisibleItems[i]));
		}
	}

	private static void Close(Box box, List<int> pending)
	{
		if (pending.Count != 0)
		{
			ApplyPositions(box, pending);
		}
	}

	public bool TryFind(int index, out Box box)
	{
		bool found = boxes.TryGetValue(index, out Box? value);
		box = value!;
		return found;
	}
}

/// <summary><c>localization/collectbox/collectboxbuffinfo.etc</c> 的逐格加成表。</summary>
public sealed class Cn115CollectBoxBuffCatalog
{
	public const string Script = "localization/collectbox/collectboxbuffinfo.etc";

	public sealed record SlotBuff(int Position, IReadOnlyDictionary<string, long> Stats);

	private readonly Dictionary<int, List<SlotBuff>> byBox = [];

	public string SourceHash { get; }

	public IReadOnlyDictionary<int, List<SlotBuff>> Boxes => byBox;

	public static Cn115CollectBoxBuffCatalog FromSource(JsonElement source)
	{
		if (source.ValueKind != JsonValueKind.Object
			|| !source.TryGetProperty("scripts", out JsonElement scripts)
			|| scripts.ValueKind != JsonValueKind.Object
			|| !scripts.TryGetProperty(Script, out JsonElement script))
		{
			throw new InvalidDataException("Missing collect box buff script " + Script);
		}
		return new Cn115CollectBoxBuffCatalog(script);
	}

	public Cn115CollectBoxBuffCatalog(JsonElement script)
	{
		SourceHash = script.ValueKind == JsonValueKind.Object && script.TryGetProperty("sha256", out JsonElement sha) ? sha.GetString() ?? "" : "";
		int boxIndex = 0;
		int position = 0;
		bool awaitingIndex = false;
		Dictionary<string, long> stats = null;
		string pending = null;
		if (script.ValueKind == JsonValueKind.Object && script.TryGetProperty("tokens", out JsonElement tokens))
		{
			foreach (JsonElement token in tokens.EnumerateArray())
			{
				if (token.ValueKind != JsonValueKind.Array || token.GetArrayLength() < 2)
				{
					continue;
				}
				JsonElement value = token[1];
				if (value.ValueKind == JsonValueKind.String)
				{
					string text = value.GetString() ?? "";
					if (!text.StartsWith('['))
					{
						// [Enchant Info] 段内的属性行是**裸名字**（physical attack / magical attack …），
						// 不是 [标签]。此前这里直接 continue，导致 pending 永远为空、Bonus 恒为 0
						// （真实 PVF 与自测数据都会命中这条）。段内出现裸串就当成属性名。
						if (stats != null && !string.IsNullOrWhiteSpace(text))
						{
							pending = text.Trim();
						}
						continue;
					}
					string name = text[1..^1];
					if (name == "Enchant Info")
                    {
                        // [Enchant Info] is followed immediately by its own id, not a box number.
                        awaitingIndex=true;
						stats = new Dictionary<string, long>(StringComparer.Ordinal);
						pending = null;
						continue;
					}
					if (name == "/Enchant Info")
					{
						if (stats != null && stats.Count != 0 && boxIndex >= 0)
						{
							if (!byBox.TryGetValue(boxIndex, out List<SlotBuff> list))
							{
								list = [];
								byBox.Add(boxIndex, list);
							}
							list.Add(new SlotBuff(position++, stats));
						}
						stats = null;
						pending = null;
						continue;
					}
					if (name == "Index")
					{
						// 箱子序号只认显式 [Index] 后紧跟的第一个整数；不靠猜。
						pending = null;
						awaitingIndex = true;
						continue;
					}
					pending = name;
					continue;
				}
				if (value.ValueKind == JsonValueKind.Number && awaitingIndex && value.TryGetInt32(out int index))
				{
					awaitingIndex = false;
					if (index >= 0)
					{
						boxIndex = index;
						position = 0;
					}
					continue;
				}
				if (value.ValueKind == JsonValueKind.Number && stats != null && pending != null && value.TryGetInt64(out long number))
				{
					// [SERVER_POLICY] Numeric pairs are dimensions, not additive bonuses. Use the first component.
                    stats.TryAdd(pending,number);pending=null;
					continue;
				}
			}
		}
	}

	public IReadOnlyDictionary<string,long> ForSlots(Cn115CollectBoxCatalog.Box box,IEnumerable<Cn115CollectBoxSlot> slots)
    {
        var totals=new Dictionary<string,long>(StringComparer.Ordinal);
        var seen=new HashSet<int>();
        foreach(var s in slots)
        {
            var p=box.Positions.SingleOrDefault(p=>p.Slot==s.Position);
            if(s.Item==0 || s.Quantity!=1 || p.ItemId!=s.Item || p.Group<=0 || !seen.Add(s.Position)) continue;
            foreach(var row in For(p.Group))foreach(var stat in row.Stats)
                totals[stat.Key]=checked(totals.GetValueOrDefault(stat.Key)+stat.Value);
        }
        return totals;
    }

    public IReadOnlyList<SlotBuff> For(int box)
	{
		return byBox.TryGetValue(box, out List<SlotBuff> list) ? list : Array.Empty<SlotBuff>();
	}
}

/// <summary>收集箱状态台账（只新增本表，不动主库既有结构）。</summary>
public sealed class Cn115CollectBoxStore(SqliteConnectionFactory factory)
{
	private const string Schema = """
		CREATE TABLE IF NOT EXISTS cn115_collect_box(
			character_id INTEGER NOT NULL,
			box_index    INTEGER NOT NULL,
			opened_at    INTEGER NOT NULL,
			expires_at   INTEGER NOT NULL,
			max_at       INTEGER NOT NULL,
			PRIMARY KEY(character_id, box_index)
		);
		CREATE TABLE IF NOT EXISTS cn115_collect_box_slot(
			character_id INTEGER NOT NULL,
			box_index    INTEGER NOT NULL,
			position     INTEGER NOT NULL,
			item_id      INTEGER NOT NULL,
			quantity     INTEGER NOT NULL,
			PRIMARY KEY(character_id, box_index, position)
		);
		""";

	private bool created;

	public void EnsureSchema()
	{
		if (created)
		{
			return;
		}
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = Schema;
		command.ExecuteNonQuery();
		created = true;
	}

	public Cn115CollectBoxState? Find(long character, int box)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT opened_at,expires_at,max_at FROM cn115_collect_box WHERE character_id=$character AND box_index=$box";
		command.Parameters.AddWithValue("$character", character);
		command.Parameters.AddWithValue("$box", box);
		using SqliteDataReader reader = command.ExecuteReader();
		if (!reader.Read())
		{
			return null;
		}
		return new Cn115CollectBoxState(
			box,
			DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(0)),
			DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(1)),
			DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(2)));
	}

	public bool Insert(long character, int box, DateTimeOffset baseExpiration, DateTimeOffset maxExpiration, long now)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			INSERT INTO cn115_collect_box(character_id,box_index,opened_at,expires_at,max_at)
			VALUES($character,$box,$now,$expires,$max)
			ON CONFLICT(character_id,box_index) DO NOTHING
			""";
		command.Parameters.AddWithValue("$character", character);
		command.Parameters.AddWithValue("$box", box);
		command.Parameters.AddWithValue("$now", now);
		command.Parameters.AddWithValue("$expires", baseExpiration.ToUnixTimeSeconds());
		command.Parameters.AddWithValue("$max", maxExpiration.ToUnixTimeSeconds());
		return command.ExecuteNonQuery() == 1;
	}

	public bool UpdateExpiry(long character, int box, DateTimeOffset expires)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "UPDATE cn115_collect_box SET expires_at=$expires WHERE character_id=$character AND box_index=$box";
		command.Parameters.AddWithValue("$character", character);
		command.Parameters.AddWithValue("$box", box);
		command.Parameters.AddWithValue("$expires", expires.ToUnixTimeSeconds());
		return command.ExecuteNonQuery() == 1;
	}

	public Cn115CollectBoxSlot? Slot(long character, int box, int position)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT item_id,quantity FROM cn115_collect_box_slot WHERE character_id=$character AND box_index=$box AND position=$position";
		command.Parameters.AddWithValue("$character", character);
		command.Parameters.AddWithValue("$box", box);
		command.Parameters.AddWithValue("$position", position);
		using SqliteDataReader reader = command.ExecuteReader();
		return reader.Read() ? new Cn115CollectBoxSlot(position, (uint)reader.GetInt64(0), (uint)reader.GetInt64(1)) : null;
	}

	public bool Place(long character, int box, int position, uint item, uint quantity)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			INSERT INTO cn115_collect_box_slot(character_id,box_index,position,item_id,quantity)
			VALUES($character,$box,$position,$item,$quantity)
			ON CONFLICT(character_id,box_index,position) DO NOTHING
			""";
		command.Parameters.AddWithValue("$character", character);
		command.Parameters.AddWithValue("$box", box);
		command.Parameters.AddWithValue("$position", position);
		command.Parameters.AddWithValue("$item", item);
		command.Parameters.AddWithValue("$quantity", quantity);
		return command.ExecuteNonQuery() == 1;
	}

	public bool Remove(long character, int box, int position)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "DELETE FROM cn115_collect_box_slot WHERE character_id=$character AND box_index=$box AND position=$position";
		command.Parameters.AddWithValue("$character", character);
		command.Parameters.AddWithValue("$box", box);
		command.Parameters.AddWithValue("$position", position);
		return command.ExecuteNonQuery() == 1;
	}

	public HashSet<int> FilledPositions(long character, int box)
	{
		EnsureSchema();
		HashSet<int> result = [];
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT position FROM cn115_collect_box_slot WHERE character_id=$character AND box_index=$box";
		command.Parameters.AddWithValue("$character", character);
		command.Parameters.AddWithValue("$box", box);
		using SqliteDataReader reader = command.ExecuteReader();
		while (reader.Read())
		{
			result.Add(reader.GetInt32(0));
		}
		return result;
	}

	public IReadOnlyList<Cn115CollectBoxSlot> Slots(long character, int box)
	{
		EnsureSchema();
		List<Cn115CollectBoxSlot> result = [];
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT position,item_id,quantity FROM cn115_collect_box_slot WHERE character_id=$character AND box_index=$box ORDER BY position";
		command.Parameters.AddWithValue("$character", character);
		command.Parameters.AddWithValue("$box", box);
		using SqliteDataReader reader = command.ExecuteReader();
		while (reader.Read())
		{
			result.Add(new Cn115CollectBoxSlot(reader.GetInt32(0), (uint)reader.GetInt64(1), (uint)reader.GetInt64(2)));
		}
		return result;
	}

	public void Delete(long character, int box)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "DELETE FROM cn115_collect_box_slot WHERE character_id=$character AND box_index=$box; DELETE FROM cn115_collect_box WHERE character_id=$character AND box_index=$box";
		command.Parameters.AddWithValue("$character", character);
		command.Parameters.AddWithValue("$box", box);
		command.ExecuteNonQuery();
		transaction.Commit();
	}
}
